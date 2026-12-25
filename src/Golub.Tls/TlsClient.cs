using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Golub.Tls
{
    /// <summary>
    /// Открывает защищённые соединения TLS 1.2 и 1.3. Один объект нужен на всё приложение: корневые сертификаты разбираются
    /// при первом соединении и дальше используются снова. Пользоваться им можно из любых потоков сразу.
    /// </summary>
    public sealed class TlsClient
    {
        private readonly ITlsPlatform _platform;
        private readonly TlsOptions _options;
        private readonly object _lock = new object();
        private Task<ITlsEngineFactory> _factory;

        /// <summary>Готовит клиента. Ничего долгого здесь не происходит.</summary>
        /// <param name="platform">В приложении — PhoneTls.Platform.</param>
        /// <param name="options">null — настройки по умолчанию.</param>
        public TlsClient(ITlsPlatform platform, TlsOptions options = null)
        {
            if (platform == null)
                throw new ArgumentNullException(nameof(platform));
            _platform = platform;
            _options = options ?? new TlsOptions();
        }

        /// <summary>Соединяется с сервером, проверяет его сертификат, имя и срок.</summary>
        /// <param name="host">Имя сервера. Имена не латиницей — в виде Punycode: xn--…</param>
        /// <param name="port">Порт, обычно 443.</param>
        /// <param name="cancellation">Отменяет и ожидание сети, и рукопожатие.</param>
        /// <exception cref="TlsException">Соединиться не вышло, или сертификат не годится.</exception>
        public async Task<TlsStream> ConnectAsync(string host, int port = 443, CancellationToken cancellation = default(CancellationToken))
        {
            CheckHost(host);
            using (var limit = new TimeLimit(_options.ConnectTimeout, cancellation))
            {
                ITlsTransport transport = null;
                ITlsEngine engine = null;
                var stage = "The server is not reachable";
                try
                {
                    var factory = await GetFactoryAsync().ConfigureAwait(false);
                    var watch = Stopwatch.StartNew();
                    transport = await OpenAsync(host, port, limit).ConfigureAwait(false);
                    var connectTime = watch.Elapsed;
                    stage = "The server accepted the connection but did not finish the TLS handshake";
                    engine = factory.Create(host);
                    var stream = new TlsStream(transport, engine, _options.IdleTimeout);
                    transport = null; // теперь за них отвечает поток
                    engine = null;
                    try
                    {
                        watch = Stopwatch.StartNew();
                        // Вычисления занимают десятые доли секунды, и главный поток приложения они занимать не должны.
                        await Task.Run(() => stream.HandshakeAsync(limit), limit.Token).ConfigureAwait(false);
                        stream.SetInfo(host, port, connectTime, watch.Elapsed);
                        return stream;
                    }
                    catch
                    {
                        stream.Abort();
                        throw;
                    }
                }
                catch (OperationCanceledException e)
                {
                    throw limit.Explain(e, stage + ": the limit of " + _options.ConnectTimeout + " is over.");
                }
                finally
                {
                    engine?.Dispose();
                    transport?.Dispose();
                }
            }
        }

        private async Task<ITlsTransport> OpenAsync(string host, int port, TimeLimit limit)
        {
            try
            {
                return await _platform.ConnectAsync(host, port, limit.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                limit.Token.ThrowIfCancellationRequested(); // отменённое соединение платформа может назвать и просто оборванным
                throw new TlsException(TlsError.ConnectionFailed, "Cannot connect to " + host + ":" + port + ". " + e.Message, e);
            }
        }

        // Разбор сотни с лишним сертификатов делается один раз. Если он не удался, следующее соединение попробует снова.
        private Task<ITlsEngineFactory> GetFactoryAsync()
        {
            lock (_lock)
            {
                if (_factory == null || _factory.IsFaulted || _factory.IsCanceled)
                    _factory = Task.Run(() => _platform.CreateFactory(_options.Roots ?? LoadMozillaRoots(), _options.ApplicationProtocols ?? ""));
                return _factory;
            }
        }

        internal static byte[] LoadMozillaRoots()
        {
            using (var source = typeof(TlsClient).GetTypeInfo().Assembly.GetManifestResourceStream("mozilla.pem"))
            using (var copy = new MemoryStream())
            {
                source.CopyTo(copy);
                return copy.ToArray();
            }
        }

        private static void CheckHost(string host)
        {
            if (string.IsNullOrEmpty(host))
                throw new ArgumentException("The host name is empty.", nameof(host));
            foreach (var letter in host)
                if (letter <= ' ' || letter > '~')
                    throw new ArgumentException("Use Punycode (xn--…) for host names with non-Latin letters.", nameof(host));
        }
    }
}
