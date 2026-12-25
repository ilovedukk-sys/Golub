using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Golub.Tls
{
    /// <summary>
    /// Отправляет запрос. Сам он — поток, в который содержимое запроса записывает себя: мелкие куски собираются в один, а если
    /// длина заранее не известна, данные идут кусками (chunked).
    /// </summary>
    internal sealed class RequestWriter : Stream
    {
        private const int BufferSize = 8 * 1024;

        // Длина куска, например «1ff8», и конец строки до и после него.
        private const int ChunkHead = 6;
        private const int ChunkTail = 2;

        // Эти заголовки определяет само соединение.
        private static readonly HashSet<string> Own = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Host", "Connection", "Keep-Alive", "Proxy-Connection", "Transfer-Encoding", "Content-Length", "Expect", "Upgrade",
        };

        private readonly Stream _target;
        private readonly CancellationToken _cancellation;
        private readonly byte[] _buffer = new byte[BufferSize];
        private int _count;
        private int _chunkStart = -1; // где в буфере начинается незаконченный кусок
        private bool _isChunked;
        private long _left; // сколько ещё обещано, если длина известна

        private RequestWriter(Stream target, CancellationToken cancellation)
        {
            _target = target;
            _cancellation = cancellation;
        }

        public static async Task WriteAsync(Stream target, HttpRequestMessage request, bool acceptsGzip, CancellationToken cancellation)
        {
            var content = request.Content;
            var length = content?.Headers.ContentLength;
            var isChunked = content != null && (length == null || request.Headers.TransferEncodingChunked == true);
            var writer = new RequestWriter(target, cancellation);
            await writer.WriteAllAsync(Encode(CreateHead(request, acceptsGzip, isChunked, length))).ConfigureAwait(false);
            if (content != null)
            {
                writer.StartBody(isChunked, length ?? 0);
                await content.CopyToAsync(writer).ConfigureAwait(false);
                await writer.EndBodyAsync().ConfigureAwait(false);
            }
            await writer.SendAsync().ConfigureAwait(false);
        }

        #region Заголовки

        private static string CreateHead(HttpRequestMessage request, bool acceptsGzip, bool isChunked, long? length)
        {
            var uri = request.RequestUri;
            var head = new StringBuilder();
            head.Append(request.Method.Method).Append(' ').Append(uri.GetComponents(UriComponents.PathAndQuery, UriFormat.UriEscaped)).Append(" HTTP/1.1\r\n");
            Add(head, "Host", request.Headers.Host ?? (uri.IsDefaultPort ? uri.Host : uri.Host + ":" + uri.Port));
            foreach (var header in request.Headers)
                if (!Own.Contains(header.Key))
                    Add(head, header.Key, string.Join(SeparatorOf(header.Key), header.Value));
            if (acceptsGzip && request.Headers.AcceptEncoding.Count == 0)
                Add(head, "Accept-Encoding", "gzip");
            if (request.Headers.ConnectionClose == true)
                Add(head, "Connection", "close");
            if (request.Content != null)
                foreach (var header in request.Content.Headers)
                    if (!Own.Contains(header.Key))
                        Add(head, header.Key, string.Join(", ", header.Value));
            if (isChunked)
                Add(head, "Transfer-Encoding", "chunked");
            else if (length != null)
                Add(head, "Content-Length", length.ToString());
            else if (request.Method == HttpMethod.Post || request.Method == HttpMethod.Put || request.Method.Method == "PATCH")
                Add(head, "Content-Length", "0");
            return head.Append("\r\n").ToString();
        }

        private static string SeparatorOf(string name)
        {
            return string.Equals(name, "User-Agent", StringComparison.OrdinalIgnoreCase) ? " " : string.Equals(name, "Cookie", StringComparison.OrdinalIgnoreCase) ? "; " : ", ";
        }

        private static void Add(StringBuilder head, string name, string value)
        {
            // Перевод строки внутри значения стал бы новым заголовком или целым чужим запросом.
            foreach (var letter in value)
                if ((letter < ' ' && letter != '\t') || letter > '~')
                    throw new HttpRequestException("The header " + name + " contains a line break or a non-Latin letter.");
            head.Append(name).Append(": ").Append(value).Append("\r\n");
        }

        private static byte[] Encode(string text)
        {
            return Encoding.UTF8.GetBytes(text); // здесь остались одни латинские буквы
        }

        #endregion

        #region Содержимое

        private void StartBody(bool isChunked, long length)
        {
            _isChunked = isChunked;
            _left = length;
        }

        private async Task EndBodyAsync()
        {
            if (!_isChunked)
            {
                if (_left != 0)
                    throw new HttpRequestException("The request content is shorter than its Content-Length.");
                return;
            }
            await SendAsync().ConfigureAwait(false);
            _isChunked = false;
            await WriteAllAsync(Encode("0\r\n\r\n")).ConfigureAwait(false);
        }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_isChunked)
            {
                if (count > _left)
                    throw new HttpRequestException("The request content is longer than its Content-Length.");
                _left -= count;
            }
            await BufferAsync(buffer, offset, count).ConfigureAwait(false);
        }

        private Task WriteAllAsync(byte[] data)
        {
            return BufferAsync(data, 0, data.Length);
        }

        private async Task BufferAsync(byte[] data, int offset, int count)
        {
            while (count > 0)
            {
                // Заголовки могли занять часть буфера; кускам нужно в нём и место для их собственной отметки.
                var room = (_isChunked ? BufferSize - ChunkTail : BufferSize) - _count - (_isChunked && _chunkStart < 0 ? ChunkHead : 0);
                if (room <= 0)
                {
                    await SendAsync().ConfigureAwait(false);
                    continue;
                }
                if (_isChunked && _chunkStart < 0)
                {
                    _chunkStart = _count;
                    _count += ChunkHead;
                }
                var part = Math.Min(count, room);
                Buffer.BlockCopy(data, offset, _buffer, _count, part);
                _count += part;
                offset += part;
                count -= part;
            }
        }

        private async Task SendAsync()
        {
            if (_chunkStart >= 0)
            {
                Encode((_count - _chunkStart - ChunkHead).ToString("x4") + "\r\n").CopyTo(_buffer, _chunkStart);
                _buffer[_count++] = (byte)'\r';
                _buffer[_count++] = (byte)'\n';
                _chunkStart = -1;
            }
            if (_count == 0)
                return;
            var count = _count;
            _count = 0;
            await _target.WriteAsync(_buffer, 0, count, _cancellation).ConfigureAwait(false);
        }

        #endregion

        #region Остальное от Stream

        public override bool CanRead
        {
            get { return false; }
        }

        public override bool CanSeek
        {
            get { return false; }
        }

        public override bool CanWrite
        {
            get { return true; }
        }

        public override long Length
        {
            get { throw new NotSupportedException(); }
        }

        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            WriteAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
        }

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(true); // отправится, когда наберётся целый кусок или содержимое кончится
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        #endregion
    }
}
