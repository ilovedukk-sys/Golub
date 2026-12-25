using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;

namespace Golub.Tls
{
    /// <summary>Как сервер отмечает конец тела ответа.</summary>
    internal enum BodyKind
    {
        /// <summary>Длина известна заранее.</summary>
        Fixed,

        /// <summary>Тело идёт кусками, у каждого своя длина.</summary>
        Chunked,

        /// <summary>Тело кончается вместе с соединением.</summary>
        UntilClose,
    }

    /// <summary>Поток только для чтения: общее для тела ответа и того, что из него распаковано.</summary>
    internal abstract class ReadOnlyStream : Stream
    {
        public override bool CanRead
        {
            get { return true; }
        }

        public override bool CanSeek
        {
            get { return false; }
        }

        public override bool CanWrite
        {
            get { return false; }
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

        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// Тело ответа. Читается прямо из соединения, поэтому памяти не занимает. Дочитанное до конца возвращает соединение для
    /// следующего запроса, брошенное на середине — закрывает.
    /// </summary>
    internal sealed class HttpBody : ReadOnlyStream
    {
        // Строка с длиной куска; за длиной могут идти необязательные пояснения.
        private const int MaxChunkLine = 1024;
        private const int MaxTrailers = 16 * 1024;

        // Столько ненужных данных выгоднее дочитать, чем соединяться заново.
        private const int MaxDrain = 64 * 1024;

        private readonly HttpConnection _connection;
        private readonly BodyKind _kind;
        private long _left; // сколько осталось до конца тела или куска
        private bool _isFirstChunk = true;
        private bool _isEnded;
        private bool _isDisposed;
        private CancellationToken _cancellation;
        private CancellationTokenRegistration _registration;

        public HttpBody(HttpConnection connection, BodyKind kind, long length)
        {
            _connection = connection;
            _kind = kind;
            _left = kind == BodyKind.Fixed ? length : 0;
        }

        /// <summary>Отмена запроса действует, пока тело не прочитано: HttpClient читает его сам и ждёт, что отмена сработает.</summary>
        public void Attach(CancellationToken cancellation)
        {
            _cancellation = cancellation;
            _registration = cancellation.Register(_connection.Abort);
            if (_kind == BodyKind.Fixed && _left == 0)
                End();
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (_isDisposed)
                throw new ObjectDisposedException(nameof(HttpBody));
            if (_isEnded || count == 0)
                return 0;
            try
            {
                using (cancellationToken.Register(_connection.Abort))
                    return await ReadPartAsync(buffer, offset, count).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _connection.Abort();
                if (e is OperationCanceledException)
                    throw;
                cancellationToken.ThrowIfCancellationRequested(); // отмена обрывает соединение, и ошибка выглядит как обрыв
                _cancellation.ThrowIfCancellationRequested();
                throw;
            }
        }

        private async Task<int> ReadPartAsync(byte[] buffer, int offset, int count)
        {
            if (_kind == BodyKind.UntilClose)
            {
                // Если связь просто оборвалась, поток сам сообщит об ошибке: обрезанный ответ за целый не сойдёт.
                var got = await _connection.ReadAsync(buffer, offset, count).ConfigureAwait(false);
                if (got == 0)
                    End();
                return got;
            }
            if (_kind == BodyKind.Chunked && _left == 0 && !await NextChunkAsync().ConfigureAwait(false))
            {
                End();
                return 0;
            }
            var read = await _connection.ReadAsync(buffer, offset, (int)Math.Min(count, _left)).ConfigureAwait(false);
            if (read == 0)
                throw new TlsException(TlsError.ConnectionLost, "The server closed the connection in the middle of its answer.");
            _left -= read;
            if (_kind == BodyKind.Fixed && _left == 0)
                End();
            return read;
        }

        /// <returns>false — кусков больше нет.</returns>
        private async Task<bool> NextChunkAsync()
        {
            if (!_isFirstChunk && (await _connection.ReadLineAsync(MaxChunkLine).ConfigureAwait(false)).Length != 0)
                throw HttpConnection.Wrong("The server sent a malformed chunk.");
            _isFirstChunk = false;
            _left = ParseSize(await _connection.ReadLineAsync(MaxChunkLine).ConfigureAwait(false));
            if (_left > 0)
                return true;
            // После последнего куска могут идти ещё заголовки. Они нам не нужны.
            for (var left = MaxTrailers; ;)
            {
                var line = await _connection.ReadLineAsync(left).ConfigureAwait(false);
                if (line.Length == 0)
                    return false;
                left -= line.Length;
            }
        }

        private static long ParseSize(string line)
        {
            var end = line.IndexOf(';');
            var text = (end < 0 ? line : line.Substring(0, end)).Trim(' ', '\t');
            var size = 0L;
            if (text.Length == 0 || text.Length > 15)
                throw HttpConnection.Wrong("The server sent a malformed chunk.");
            foreach (var letter in text)
            {
                var digit = letter >= '0' && letter <= '9' ? letter - '0' : letter >= 'a' && letter <= 'f' ? letter - 'a' + 10 : letter >= 'A' && letter <= 'F' ? letter - 'A' + 10 : -1;
                if (digit < 0)
                    throw HttpConnection.Wrong("The server sent a malformed chunk.");
                size = size * 16 + digit;
            }
            return size;
        }

        /// <summary>Дочитывает ненужный остаток, если он невелик: тогда соединение ещё послужит.</summary>
        public async Task DrainAsync()
        {
            var rest = new byte[4096];
            for (var left = MaxDrain; left > 0 && !_isEnded;)
            {
                var read = await ReadAsync(rest, 0, rest.Length, CancellationToken.None).ConfigureAwait(false);
                left -= read;
            }
        }

        private void End()
        {
            _isEnded = true;
            _registration.Dispose();
            _connection.Finish();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_isDisposed)
            {
                _isDisposed = true;
                if (!_isEnded)
                {
                    _registration.Dispose();
                    _connection.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Распакованное тело ответа.</summary>
    internal sealed class UnpackedBody : ReadOnlyStream
    {
        private readonly HttpBody _body;
        private readonly GZipStream _unpacked;
        private bool _isEnded;

        public UnpackedBody(HttpBody body)
        {
            _body = body;
            _unpacked = new GZipStream(body, CompressionMode.Decompress);
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (_isEnded || count == 0)
                return 0;
            int read;
            try
            {
                read = await _unpacked.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidDataException e)
            {
                throw new TlsException(TlsError.ProtocolError, "The compressed answer is corrupt.", e);
            }
            if (read > 0)
                return read;
            // Архив кончился, но у самого тела может остаться хвост, хотя бы отметка о последнем куске.
            _isEnded = true;
            await _body.DrainAsync().ConfigureAwait(false);
            return 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _unpacked.Dispose(); // закроет и само тело
            base.Dispose(disposing);
        }
    }
}
