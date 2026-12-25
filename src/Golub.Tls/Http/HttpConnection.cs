using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Golub.Tls
{
    /// <summary>Ответ и его тело. Из самого ответа тело не достать: StreamContent отдаёт не его, а обёртку.</summary>
    internal sealed class HttpAnswer
    {
        public HttpResponseMessage Response;
        public HttpBody Body;
    }

    /// <summary>
    /// Одно соединение с сервером HTTP/1.1. Запросы идут по нему по одному: следующий возможен, когда тело прошлого ответа
    /// прочитано до конца.
    /// </summary>
    internal sealed class HttpConnection : IDisposable
    {
        // Заголовки настоящих ответов в сотни раз короче, а бесконечные заняли бы всю память.
        private const int MaxHeaders = 64 * 1024;

        private readonly TlsStream _stream;
        private readonly TimeSpan _idleTimeout;
        private readonly byte[] _buffer = new byte[8 * 1024];
        private int _start;
        private int _end;
        private Task<int> _ahead; // чтение, начатое заранее: по нему видно, что сервер ушёл
        private Action<HttpConnection> _release;
        private bool _isPersistent;

        public HttpConnection(TlsStream stream, TimeSpan idleTimeout)
        {
            _stream = stream;
            _idleTimeout = idleTimeout;
        }

        public TlsConnectionInfo Info
        {
            get { return _stream.Info; }
        }

        /// <summary>Пришёл ли хоть один байт ответа на последний запрос. Если нет, сервер мог запроса и не видеть.</summary>
        public bool HasAnswer { get; private set; }

        /// <summary>Свободным соединением ещё можно пользоваться: сервер его не закрыл и ничего не прислал без запроса.</summary>
        public bool IsAlive
        {
            get { return _stream.IsUsable && _start == _end && (_ahead == null || !_ahead.IsCompleted); }
        }

        public void Dispose()
        {
            _stream.Dispose();
        }

        /// <summary>Прерывает всё, что соединение сейчас делает.</summary>
        public void Abort()
        {
            _stream.Abort();
        }

        /// <summary>Начинает прислушиваться к серверу, пока соединение свободно.</summary>
        public void Listen()
        {
            if (_ahead != null)
                return;
            _start = _end = 0;
            _ahead = _stream.ReadWithoutLimitAsync(_buffer, 0, _buffer.Length);
            // Ошибка здесь — обычный уход сервера; если её никто не спросит, она не должна всплыть сама.
            _ahead.ContinueWith(task => task.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }

        /// <summary>Отправляет запрос и читает заголовки ответа.</summary>
        /// <param name="release">Что сделать с соединением, когда тело ответа прочитано: оно готово к следующему запросу.</param>
        /// <returns>Ответ, тело которого ещё не прочитано.</returns>
        public async Task<HttpAnswer> SendAsync(HttpRequestMessage request, bool acceptsGzip, Action<HttpConnection> release, CancellationToken cancellation)
        {
            _release = release;
            HasAnswer = false;
            await RequestWriter.WriteAsync(_stream, request, acceptsGzip, cancellation).ConfigureAwait(false);

            HttpResponseMessage response;
            List<KeyValuePair<string, string>> headers;
            do
            {
                var left = MaxHeaders;
                var status = await ReadLineAsync(left).ConfigureAwait(false);
                left -= status.Length;
                response = ParseStatus(status);
                headers = new List<KeyValuePair<string, string>>();
                while (true)
                {
                    var line = await ReadLineAsync(left).ConfigureAwait(false);
                    if (line.Length == 0)
                        break;
                    left -= line.Length;
                    AddHeader(headers, line);
                }
                if (response.StatusCode == HttpStatusCode.SwitchingProtocols)
                    throw Wrong("The server switched to another protocol without being asked.");
            }
            while ((int)response.StatusCode < 200); // промежуточные ответы: настоящий придёт следом

            var body = CreateBody(request, response, headers);
            var content = new StreamContent(body);
            foreach (var header in headers)
                if (!response.Headers.TryAddWithoutValidation(header.Key, header.Value))
                    content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            response.Content = content;
            response.RequestMessage = request;
            return new HttpAnswer { Response = response, Body = body };
        }

        #region Ответ

        private static HttpResponseMessage ParseStatus(string line)
        {
            // HTTP/1.1 200 OK, причём слова в конце может и не быть.
            int code;
            if (line.Length < 12 || !line.StartsWith("HTTP/1.", StringComparison.Ordinal) || (line[7] != '0' && line[7] != '1') || line[8] != ' '
                || !TryParseNumber(line.Substring(9, 3), out code) || code < 100 || (line.Length > 12 && line[12] != ' '))
                throw Wrong("The server answered with something other than HTTP/1.1.");
            return new HttpResponseMessage((HttpStatusCode)code)
            {
                Version = new Version(1, line[7] - '0'),
                ReasonPhrase = line.Length > 13 ? line.Substring(13) : "",
            };
        }

        private static void AddHeader(List<KeyValuePair<string, string>> headers, string line)
        {
            if (line[0] == ' ' || line[0] == '\t')
            {
                // Старый способ продолжить заголовок на следующей строке.
                if (headers.Count == 0)
                    throw Wrong("The server sent malformed headers.");
                var last = headers[headers.Count - 1];
                headers[headers.Count - 1] = new KeyValuePair<string, string>(last.Key, (last.Value + " " + line.Trim()).Trim());
                return;
            }
            var colon = line.IndexOf(':');
            // Пробел перед двоеточием разные программы понимают по-разному, и этим пользуются, чтобы подсунуть чужой ответ.
            if (colon <= 0 || line[colon - 1] == ' ' || line[colon - 1] == '\t')
                throw Wrong("The server sent malformed headers.");
            headers.Add(new KeyValuePair<string, string>(line.Substring(0, colon), line.Substring(colon + 1).Trim()));
        }

        /// <summary>Где кончается тело ответа: RFC 9112, раздел 6.3.</summary>
        private HttpBody CreateBody(HttpRequestMessage request, HttpResponseMessage response, List<KeyValuePair<string, string>> headers)
        {
            var isClosing = request.Headers.ConnectionClose == true || response.Version.Minor == 0;
            string encoding = null;
            long? length = null;
            foreach (var header in headers)
            {
                if (Is(header, "Connection"))
                    foreach (var part in header.Value.Split(','))
                        isClosing |= string.Equals(part.Trim(), "close", StringComparison.OrdinalIgnoreCase);
                else if (Is(header, "Transfer-Encoding"))
                    encoding = encoding == null ? header.Value : encoding + "," + header.Value;
                else if (Is(header, "Content-Length"))
                    foreach (var part in header.Value.Split(','))
                    {
                        long value;
                        // Две разные длины — верный признак подделки или поломки.
                        if (!TryParseLength(part.Trim(), out value) || (length != null && length != value))
                            throw Wrong("The server sent a wrong Content-Length.");
                        length = value;
                    }
            }

            var kind = BodyKind.UntilClose;
            var status = (int)response.StatusCode;
            if (request.Method == HttpMethod.Head || status == 204 || status == 304)
            {
                kind = BodyKind.Fixed;
                length = 0;
            }
            else if (encoding != null)
            {
                if (!encoding.Trim().Equals("chunked", StringComparison.OrdinalIgnoreCase))
                    throw Wrong("The server used an unknown Transfer-Encoding: " + encoding + ".");
                isClosing |= length != null; // вместе они не бывают; после такого ответа соединению лучше не доверять
                kind = BodyKind.Chunked;
            }
            else if (length != null)
                kind = BodyKind.Fixed;
            else
                isClosing = true;
            _isPersistent = !isClosing;
            return new HttpBody(this, kind, length ?? 0);
        }

        private static bool Is(KeyValuePair<string, string> header, string name)
        {
            return string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryParseNumber(string text, out int number)
        {
            long value;
            var isRight = TryParseLength(text, out value) && value <= int.MaxValue;
            number = isRight ? (int)value : 0;
            return isRight;
        }

        // long.TryParse понял бы и «+5», и « 5», а это уже повод для разночтений.
        private static bool TryParseLength(string text, out long value)
        {
            value = 0;
            if (text.Length == 0 || text.Length > 18)
                return false;
            foreach (var digit in text)
            {
                if (digit < '0' || digit > '9')
                    return false;
                value = value * 10 + digit - '0';
            }
            return true;
        }

        public static TlsException Wrong(string message)
        {
            return new TlsException(TlsError.ProtocolError, message);
        }

        #endregion

        #region Чтение

        /// <summary>Тело ответа прочитано до конца.</summary>
        public void Finish()
        {
            if (_isPersistent && _stream.IsUsable && _start == _end)
                _release(this);
            else
                Dispose();
        }

        /// <summary>Читает сколько есть. 0 — сервер закончил передачу, как положено.</summary>
        public async Task<int> ReadAsync(byte[] target, int offset, int count)
        {
            if (_start == _end && _ahead == null && count >= _buffer.Length)
                return await _stream.ReadAsync(target, offset, count, CancellationToken.None).ConfigureAwait(false); // большие куски — без лишней копии
            if (_start == _end && !await FillAsync().ConfigureAwait(false))
                return 0;
            count = Math.Min(count, _end - _start);
            Buffer.BlockCopy(_buffer, _start, target, offset, count);
            _start += count;
            return count;
        }

        /// <summary>Читает строку без знаков её конца.</summary>
        /// <param name="limit">Самая длинная строка, на которую стоит соглашаться.</param>
        public async Task<string> ReadLineAsync(int limit)
        {
            var line = new StringBuilder();
            while (true)
            {
                if (_start == _end && !await FillAsync().ConfigureAwait(false))
                    throw new TlsException(TlsError.ConnectionLost, HasAnswer ? "The server closed the connection in the middle of its answer." : "The server closed the connection without an answer.");
                while (_start < _end)
                {
                    var letter = (char)_buffer[_start++];
                    if (letter == '\n')
                    {
                        if (line.Length > 0 && line[line.Length - 1] == '\r')
                            line.Length--;
                        return line.ToString();
                    }
                    if (line.Length >= limit)
                        throw Wrong("The headers of the answer are too long.");
                    line.Append(letter);
                }
            }
        }

        private async Task<bool> FillAsync()
        {
            _start = _end = 0;
            int count;
            if (_ahead == null)
                count = await _stream.ReadAsync(_buffer, 0, _buffer.Length, CancellationToken.None).ConfigureAwait(false);
            else
            {
                // Чтение начато, когда соединение освободилось, а ждать ответа начинаем только сейчас.
                var ahead = _ahead;
                using (var stop = new CancellationTokenSource())
                {
                    var limit = Task.Delay(_idleTimeout > TimeSpan.Zero ? _idleTimeout : Timeout.InfiniteTimeSpan, stop.Token);
                    if (await Task.WhenAny(ahead, limit).ConfigureAwait(false) == limit)
                    {
                        Abort();
                        throw new TlsException(TlsError.Timeout, "The server was silent for " + _idleTimeout + ".");
                    }
                    stop.Cancel();
                }
                _ahead = null;
                count = await ahead.ConfigureAwait(false);
            }
            _end = count;
            HasAnswer |= count > 0;
            return count > 0;
        }

        #endregion
    }
}
