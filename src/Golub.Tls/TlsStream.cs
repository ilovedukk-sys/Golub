using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Golub.Tls
{
    /// <summary>
    /// Защищённое соединение. Читать и писать можно одновременно, но не более чем по одной операции каждого вида. После ошибки
    /// или отмены соединением пользоваться нельзя: остаётся только закрыть его.
    /// </summary>
    public sealed class TlsStream : Stream
    {
        private const int BufferSize = 16 * 1024;

        // Прощание с сервером — вежливость, ждать его долго незачем.
        private static readonly TimeSpan FarewellTime = TimeSpan.FromSeconds(2);

        private readonly ITlsTransport _transport;
        private readonly ITlsEngine _engine;
        private readonly TimeSpan _idleTimeout;

        // К ядру обращаются по очереди; пока идёт обмен с сетью, оно свободно.
        private readonly object _lock = new object();
        private readonly SemaphoreSlim _sending = new SemaphoreSlim(1);
        private readonly SemaphoreSlim _receiving = new SemaphoreSlim(1);
        private readonly byte[] _outgoing = new byte[BufferSize];
        private readonly byte[] _incoming = new byte[BufferSize];
        private readonly byte[] _readBuffer = new byte[BufferSize];
        private readonly byte[] _writeBuffer = new byte[BufferSize];
        private int _received; // сколько раз из сети что-то приходило
        private bool _isBroken;
        private bool _isClosed;

        internal TlsStream(ITlsTransport transport, ITlsEngine engine, TimeSpan idleTimeout)
        {
            _transport = transport;
            _engine = engine;
            _idleTimeout = idleTimeout;
        }

        /// <summary>Сведения о соединении.</summary>
        public TlsConnectionInfo Info { get; private set; }

        /// <summary>Соединение исправно: его не закрывали, и ошибок не было. О том, что сервер уже ушёл, станет известно только при обмене.</summary>
        internal bool IsUsable
        {
            get
            {
                lock (_lock)
                    return !_isBroken && !_isClosed;
            }
        }

        #region Рукопожатие

        internal async Task HandshakeAsync(TimeLimit limit)
        {
            var code = await RunAsync(() => _engine.Handshake(), limit.Token).ConfigureAwait(false);
            if (code < 0)
                throw ExplainHandshake(code);
        }

        internal void SetInfo(string host, int port, TimeSpan connectTime, TimeSpan handshakeTime)
        {
            lock (_lock)
                Info = new TlsConnectionInfo(host, port, _engine, connectTime, handshakeTime);
        }

        private TlsException ExplainHandshake(int code)
        {
            int problem;
            string description;
            lock (_lock)
            {
                problem = _engine.CertificateProblem;
                description = _engine.Describe(code);
            }
            switch (problem)
            {
                case 0:
                    return code == TlsCode.Closed || code == TlsCode.Truncated
                        ? new TlsException(TlsError.ProtocolError, "The server closed the connection during the TLS handshake.")
                        : new TlsException(TlsError.ProtocolError, "The TLS handshake failed: " + description);
                case 1:
                    return new TlsException(TlsError.UntrustedCertificate, "The server certificate is not signed by a trusted authority.");
                case 2:
                    return new TlsException(TlsError.WrongHost, "The server certificate was issued for another host name.");
                case 3:
                    return new TlsException(TlsError.CertificateExpired, "The server certificate has expired, or the clock of this device is wrong.");
                case 4:
                    return new TlsException(TlsError.CertificateNotYetValid, "The server certificate is not valid yet, or the clock of this device is wrong.");
                default:
                    return new TlsException(TlsError.BadCertificate, "The server certificate is not acceptable: a weak key, an old signature or a wrong purpose.");
            }
        }

        #endregion

        #region Чтение и запись

        /// <summary>Читает сколько есть, но хотя бы один байт.</summary>
        /// <returns>0 — сервер закончил передачу, как положено. Обрыв связи — это исключение.</returns>
        /// <exception cref="TlsException">Связь оборвалась, или сервер слишком долго молчит.</exception>
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer, offset, count, _idleTimeout, cancellationToken);
        }

        /// <summary>То же, но сервер может молчать сколько угодно: так свободное соединение узнаёт, что сервер ушёл.</summary>
        internal Task<int> ReadWithoutLimitAsync(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer, offset, count, TimeSpan.Zero, CancellationToken.None);
        }

        private async Task<int> ReadAsync(byte[] buffer, int offset, int count, TimeSpan time, CancellationToken cancellationToken)
        {
            CheckRange(buffer, offset, count);
            if (count == 0)
                return 0;
            var size = Math.Min(count, BufferSize);
            var read = await LimitAsync(() => _engine.Read(_readBuffer, size), time, cancellationToken).ConfigureAwait(false);
            if (read == TlsCode.Closed)
                return 0;
            if (read < 0)
                throw Explain(read);
            Buffer.BlockCopy(_readBuffer, 0, buffer, offset, read);
            return read;
        }

        /// <summary>Отправляет данные.</summary>
        /// <exception cref="TlsException">Связь оборвалась, или сервер слишком долго не принимает данные.</exception>
        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            CheckRange(buffer, offset, count);
            while (count > 0)
            {
                var size = Math.Min(count, BufferSize);
                Buffer.BlockCopy(buffer, offset, _writeBuffer, 0, size);
                var written = await LimitAsync(() => _engine.Write(_writeBuffer, size), _idleTimeout, cancellationToken).ConfigureAwait(false);
                if (written < 0)
                    throw Explain(written);
                offset += written;
                count -= written;
            }
        }

        private static Exception Silence(TimeLimit limit, TimeSpan time, OperationCanceledException e)
        {
            return limit.Explain(e, "The server was silent for " + time + ".");
        }

        private async Task<int> LimitAsync(Func<int> action, TimeSpan time, CancellationToken cancellation)
        {
            using (var limit = new TimeLimit(time, cancellation))
                try
                {
                    return await RunAsync(action, limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException e)
                {
                    throw Silence(limit, time, e);
                }
        }

        private TlsException Explain(int code)
        {
            string description;
            lock (_lock)
                description = _isClosed ? "" : _engine.Describe(code);
            return code == TlsCode.Truncated || code == TlsCode.Closed
                ? new TlsException(TlsError.ConnectionLost, "The connection was cut off.")
                : new TlsException(TlsError.ProtocolError, "The TLS connection failed: " + description);
        }

        #endregion

        #region Обмен ядра с сетью

        /// <summary>Повторяет действие ядра, пока ему нужен обмен с сетью.</summary>
        /// <returns>Итог действия: он не бывает WantRead и WantWrite.</returns>
        private async Task<int> RunAsync(Func<int> action, CancellationToken cancellation)
        {
            try
            {
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int code, received;
                    lock (_lock)
                    {
                        CheckUsable();
                        received = _received;
                        code = action();
                    }
                    try
                    {
                        // Даже после ошибки: ядро могло оставить серверу её объяснение.
                        await SendAsync(cancellation).ConfigureAwait(false);
                    }
                    catch (TlsException) when (code < 0 && code != TlsCode.WantRead && code != TlsCode.WantWrite)
                    {
                        // Причина уже известна, и она важнее, чем то, что о ней не удалось сообщить.
                    }
                    if (code == TlsCode.WantRead)
                        await ReceiveAsync(received, cancellation).ConfigureAwait(false);
                    else if (code != TlsCode.WantWrite)
                    {
                        if (code < 0 && code != TlsCode.Closed)
                            Break();
                        return code;
                    }
                }
            }
            catch
            {
                Break();
                throw;
            }
        }

        // Забирать данные у ядра и отправлять их нужно одним куском: иначе две операции отправили бы их не по порядку.
        private async Task SendAsync(CancellationToken cancellation)
        {
            await _sending.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                while (true)
                {
                    int count;
                    lock (_lock)
                    {
                        CheckUsable();
                        count = _engine.Take(_outgoing);
                    }
                    if (count == 0)
                        return;
                    await ExchangeAsync(() => _transport.WriteAsync(_outgoing, count, cancellation), cancellation).ConfigureAwait(false);
                }
            }
            finally
            {
                _sending.Release();
            }
        }

        /// <param name="known">Сколько раз данные приходили к началу действия. Если с тех пор пришли ещё, ждать не нужно.</param>
        private async Task ReceiveAsync(int known, CancellationToken cancellation)
        {
            await _receiving.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                lock (_lock)
                    if (_received != known)
                        return;
                var count = 0;
                await ExchangeAsync(async () => count = await _transport.ReadAsync(_incoming, cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false);
                lock (_lock)
                {
                    CheckUsable();
                    _received++;
                    if (count == 0)
                        _engine.Feed(_incoming, 0, 0);
                    // Ядро просит данных, только когда прочло все прежние, поэтому места в нём хватает.
                    for (var fed = 0; fed < count;)
                    {
                        var part = _engine.Feed(_incoming, fed, count - fed);
                        if (part <= 0)
                            throw new InvalidOperationException("The TLS engine did not accept data.");
                        fed += part;
                    }
                }
            }
            finally
            {
                _receiving.Release();
            }
        }

        private async Task ExchangeAsync(Func<Task> exchange, CancellationToken cancellation)
        {
            try
            {
                await exchange().ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                cancellation.ThrowIfCancellationRequested(); // отменённый обмен платформа может назвать и просто оборванным
                lock (_lock)
                    if (_isClosed)
                        throw new ObjectDisposedException(nameof(TlsStream));
                throw new TlsException(TlsError.ConnectionLost, "The connection was lost. " + e.Message, e);
            }
        }

        private void CheckUsable()
        {
            if (_isClosed)
                throw new ObjectDisposedException(nameof(TlsStream));
            if (_isBroken)
                throw new TlsException(TlsError.ConnectionLost, "The connection has already failed.");
        }

        private void Break()
        {
            lock (_lock)
                _isBroken = true;
        }

        private static void CheckRange(byte[] buffer, int offset, int count)
        {
            if (buffer == null)
                throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || count < 0 || count > buffer.Length - offset)
                throw new ArgumentOutOfRangeException(nameof(count));
        }

        #endregion

        #region Закрытие

        /// <summary>Закрывает соединение немедленно, не прощаясь с сервером.</summary>
        internal void Abort()
        {
            lock (_lock)
            {
                if (_isClosed)
                    return;
                _isClosed = true;
                _engine.Dispose();
            }
            _transport.Dispose();
        }

        /// <summary>Закрывает соединение. С исправным сервером прощается, но ждать этого не заставляет.</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                CloseQuietlyAsync();
            base.Dispose(disposing);
        }

        private async void CloseQuietlyAsync()
        {
            try
            {
                using (var limit = new TimeLimit(FarewellTime, CancellationToken.None))
                    if (IsUsable)
                        await RunAsync(() => _engine.Close(), limit.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Проститься не вышло: соединение всё равно закрывается.
            }
            Abort();
        }

        #endregion

        #region Остальное от Stream

        /// <summary>true.</summary>
        public override bool CanRead
        {
            get { return true; }
        }

        /// <summary>false: перематывать соединение нельзя.</summary>
        public override bool CanSeek
        {
            get { return false; }
        }

        /// <summary>true.</summary>
        public override bool CanWrite
        {
            get { return true; }
        }

        /// <summary>Не поддерживается.</summary>
        public override long Length
        {
            get { throw new NotSupportedException(); }
        }

        /// <summary>Не поддерживается.</summary>
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }

        /// <summary>То же, что ReadAsync, но занимает вызвавший поток. В главном потоке приложения не пользуйтесь.</summary>
        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <summary>То же, что WriteAsync, но занимает вызвавший поток. В главном потоке приложения не пользуйтесь.</summary>
        public override void Write(byte[] buffer, int offset, int count)
        {
            WriteAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <summary>Ничего не делает: данные уходят сразу.</summary>
        public override void Flush()
        {
        }

        /// <summary>Ничего не делает: данные уходят сразу.</summary>
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(true);
        }

        /// <summary>Не поддерживается.</summary>
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        /// <summary>Не поддерживается.</summary>
        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        #endregion
    }
}
