using System;
using System.Threading;

namespace Golub.Tls
{
    /// <summary>Объединяет отмену по желанию вызвавшего и по времени и помнит, что из них случилось.</summary>
    internal sealed class TimeLimit : IDisposable
    {
        private readonly CancellationToken _wish;
        private readonly CancellationTokenSource _source;

        /// <param name="time">Ноль, меньше нуля и очень большое время — без ограничения.</param>
        public TimeLimit(TimeSpan time, CancellationToken wish)
        {
            _wish = wish;
            _source = CancellationTokenSource.CreateLinkedTokenSource(wish);
            if (time > TimeSpan.Zero && time.TotalMilliseconds < int.MaxValue)
                _source.CancelAfter(time);
        }

        public CancellationToken Token
        {
            get { return _source.Token; }
        }

        /// <summary>Что показать вместо отмены: если вызвавший ничего не отменял, вышло время.</summary>
        public Exception Explain(OperationCanceledException e, string message)
        {
            return _wish.IsCancellationRequested ? (Exception)new OperationCanceledException(e.Message, e, _wish) : new TlsException(TlsError.Timeout, message, e);
        }

        public void Dispose()
        {
            _source.Dispose();
        }
    }
}
