using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Golub.Tls
{
    /// <summary>
    /// Даёт HttpClient современный TLS: <c>new HttpClient(new TlsHttpHandler(PhoneTls.Platform))</c>. Один HttpClient нужен на
    /// всё приложение: он помнит открытые соединения. Настройки менять можно только до первого запроса.
    /// </summary>
    public sealed class TlsHttpHandler : HttpMessageHandler
    {
        private const string ConnectionKey = "Golub.Tls.Connection";

        private readonly TlsClient _client;
        private readonly TimeSpan _idleTimeout;
        private ConnectionPool _pool;
        private bool _isDisposed;

        /// <summary>Готовит обработчик. Соединений здесь ещё нет.</summary>
        /// <param name="platform">В приложении — PhoneTls.Platform.</param>
        /// <param name="options">null — настройки по умолчанию. Протокол для ALPN обработчик выбирает сам.</param>
        public TlsHttpHandler(ITlsPlatform platform, TlsOptions options = null)
        {
            options = options ?? new TlsOptions();
            _idleTimeout = options.IdleTimeout;
            _client = new TlsClient(platform, new TlsOptions
            {
                Roots = options.Roots,
                ConnectTimeout = options.ConnectTimeout,
                IdleTimeout = options.IdleTimeout,
                ApplicationProtocols = "http/1.1",
            });
        }

        /// <summary>Переходить ли туда, куда отправляет сервер. С https на http обработчик не переходит никогда.</summary>
        public bool AllowAutoRedirect { get; set; } = true;

        /// <summary>Сколько переходов подряд допустимо.</summary>
        public int MaxAutomaticRedirections { get; set; } = 10;

        /// <summary>Просить у сервера сжатые ответы (gzip) и распаковывать их.</summary>
        public bool AutomaticDecompression { get; set; } = true;

        /// <summary>Сколько держать свободное соединение открытым. Ноль — закрывать сразу после ответа.</summary>
        public TimeSpan KeepAliveTime { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>Сведения о соединении, по которому пришёл ответ: версия TLS, шифр, время.</summary>
        /// <returns>null, если ответ получен не через этот обработчик.</returns>
        public static TlsConnectionInfo ConnectionOf(HttpResponseMessage response)
        {
            object info = null;
            response?.RequestMessage?.Properties.TryGetValue(ConnectionKey, out info);
            return info as TlsConnectionInfo;
        }

        /// <summary>Отправляет запрос. Вызывает его HttpClient.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            if (_isDisposed)
                throw new ObjectDisposedException(nameof(TlsHttpHandler));
            if (request.RequestUri == null || !request.RequestUri.IsAbsoluteUri || request.RequestUri.Scheme != "https")
                throw new HttpRequestException("Only absolute https addresses are supported.");
            if (_pool == null)
                Interlocked.CompareExchange(ref _pool, new ConnectionPool(KeepAliveTime), null);

            for (var redirects = 0; ; redirects++)
            {
                HttpAnswer answer;
                try
                {
                    answer = await SendOnceAsync(request, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e) when (e is TlsException || e is ArgumentException)
                {
                    throw new HttpRequestException(e.Message, e);
                }
                var response = answer.Response;
                var target = AllowAutoRedirect ? Redirect.TargetOf(request, response) : null;
                if (target == null)
                    return AutomaticDecompression ? Unpack(response, answer.Body) : response;
                using (response)
                {
                    if (redirects >= MaxAutomaticRedirections)
                        throw new HttpRequestException("The server redirects too many times.");
                    try
                    {
                        await answer.Body.DrainAsync().ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                        // Содержимое этого ответа никому не нужно, а следующий запрос найдёт другое соединение.
                    }
                }
                Redirect.Apply(request, response, target);
            }
        }

        private async Task<HttpAnswer> SendOnceAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            var uri = request.RequestUri;
            var server = uri.Host + ":" + uri.Port;
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                var connection = _pool.Take(server);
                var isReused = connection != null;
                if (!isReused)
                    connection = new HttpConnection(await _client.ConnectAsync(uri.Host, uri.Port, cancellation).ConfigureAwait(false), _idleTimeout);
                try
                {
                    HttpAnswer answer;
                    // Ждать отмены приходится в нескольких местах сразу, поэтому она просто обрывает соединение.
                    using (cancellation.Register(connection.Abort))
                        answer = await connection.SendAsync(request, AutomaticDecompression, c => _pool.Return(server, c), cancellation).ConfigureAwait(false);
                    request.Properties[ConnectionKey] = connection.Info;
                    answer.Body.Attach(cancellation);
                    return answer;
                }
                catch (Exception e)
                {
                    connection.Abort();
                    cancellation.ThrowIfCancellationRequested();
                    // Сервер закрыл соединение как раз тогда, когда мы собрались им воспользоваться. Запрос, который можно
                    // безопасно повторить, уходит по новому.
                    if (isReused && !connection.HasAnswer && e is TlsException && ((TlsException)e).Error == TlsError.ConnectionLost && CanRepeat(request))
                        continue;
                    throw;
                }
            }
        }

        // Повтор POST мог бы, например, дважды оплатить один заказ, а содержимое запроса не всегда можно прочесть ещё раз.
        private static bool CanRepeat(HttpRequestMessage request)
        {
            return request.Content == null && (request.Method == HttpMethod.Get || request.Method == HttpMethod.Head || request.Method == HttpMethod.Options);
        }

        private static HttpResponseMessage Unpack(HttpResponseMessage response, HttpBody body)
        {
            var encodings = response.Content.Headers.ContentEncoding;
            if (encodings.Count != 1 || response.RequestMessage.Method == HttpMethod.Head)
                return response;
            foreach (var encoding in encodings)
                if (!string.Equals(encoding, "gzip", StringComparison.OrdinalIgnoreCase) && !string.Equals(encoding, "x-gzip", StringComparison.OrdinalIgnoreCase))
                    return response;
            var content = new StreamContent(new UnpackedBody(body));
            foreach (var header in response.Content.Headers)
                // Они описывают сжатое содержимое, а отдаём мы распакованное.
                if (!header.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase) && !header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            response.Content = content;
            return response;
        }

        /// <summary>Закрывает свободные соединения. Занятые закроются, когда закончатся их ответы.</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing && !_isDisposed)
            {
                _isDisposed = true;
                _pool?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
