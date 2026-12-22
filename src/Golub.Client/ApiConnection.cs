using System;
using System.Threading;
using System.Threading.Tasks;
using Golub.MTProto;
using Golub.TL;

namespace Golub.Client
{
    /// <summary>
    /// Запросы от имени аккаунта. После выхода из него они прерываются, чтобы запоздавший ответ
    /// не попал в данные следующего аккаунта.
    /// </summary>
    internal sealed class ApiConnection
    {
        private readonly MtpClient _client;
        private readonly ClientEvents _events;
        private readonly CancellationTokenSource _closing = new CancellationTokenSource();

        public ApiConnection(MtpClient client, ClientEvents events)
        {
            _client = client;
            _events = events;
        }

        /// <summary>Сервер больше не признаёт вход; аргумент — ошибка.</summary>
        public event Action<string> LoginLost;

        public CancellationToken Closed
        {
            get { return _closing.Token; }
        }

        public void Close()
        {
            _closing.Cancel();
        }

        public async Task<T> CallAsync<T>(TLMethod<T> method, CancellationToken cancellation = default(CancellationToken))
        {
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, Closed))
            {
                try
                {
                    var result = await _client.CallAsync(method, linked.Token).ConfigureAwait(false);
                    Closed.ThrowIfCancellationRequested();
                    return result;
                }
                catch (ObjectDisposedException) when (Closed.IsCancellationRequested)
                {
                    throw new OperationCanceledException(Closed);
                }
                catch (RpcException e) when (IsLoginLost(e))
                {
                    LoginLost?.Invoke(e.Error);
                    throw;
                }
            }
        }

        /// <summary>Работа, результата которой никто не ждёт. Её ошибки попадают в журнал.</summary>
        public async void Run(Func<Task> work)
        {
            try
            {
                await Task.Run(work, Closed).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Вышли из аккаунта или закрыли клиент.
            }
            catch (Exception e)
            {
                _events.RaiseFailed(e);
            }
        }

        private static bool IsLoginLost(RpcException e)
        {
            return e.Code == 401 && e.Type != "SESSION_PASSWORD_NEEDED" || e.Type == "AUTH_KEY_DUPLICATED";
        }
    }
}
