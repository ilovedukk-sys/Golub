using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Golub.MTProto;
using Golub.TL;
using Golub.TL.Api.Methods;

namespace Golub.Client
{
    /// <summary>
    /// Запросы от имени аккаунта. После выхода из него они прерываются, чтобы запоздавший ответ
    /// не попал в данные следующего аккаунта.
    /// </summary>
    internal sealed class ApiConnection
    {
        private const int MaxFileFailures = 5;

        private readonly MtpClient _client;
        private readonly ClientEvents _events;
        private readonly ClientTimings _timings;

        // Вход, перенесённый в чужие дата-центры: там лежат файлы других людей.
        private readonly Dictionary<int, Task> _logins = new Dictionary<int, Task>();
        private readonly CancellationTokenSource _closing = new CancellationTokenSource();

        public ApiConnection(MtpClient client, ClientEvents events, ClientTimings timings)
        {
            _client = client;
            _events = events;
            _timings = timings;
        }

        /// <summary>Сервер больше не признаёт вход; аргумент — ошибка.</summary>
        public event Action<string> LoginLost;

        public CancellationToken Closed
        {
            get { return _closing.Token; }
        }

        public int HomeDc
        {
            get { return _client.MainDc; }
        }

        public void Close()
        {
            _closing.Cancel();
        }

        public Task<T> CallAsync<T>(TLMethod<T> method, CancellationToken cancellation = default(CancellationToken))
        {
            return CallAsync(method, true, cancellation);
        }

        /// <summary>Не повторяет запрос после временной ошибки сервера: иначе он мог бы выполниться дважды.</summary>
        public Task<T> CallOnceAsync<T>(TLMethod<T> method, CancellationToken cancellation)
        {
            return CallAsync(method, false, cancellation);
        }

        private async Task<T> CallAsync<T>(TLMethod<T> method, bool isRepeated, CancellationToken cancellation)
        {
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, Closed))
            {
                try
                {
                    var result = await (isRepeated ? _client.CallAsync(method, linked.Token) : _client.CallOnceAsync(method, linked.Token)).ConfigureAwait(false);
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

        /// <summary>
        /// Вызывает метод загрузки файлов в нужном дата-центре. Пережидает паузы, которые назначает сервер, и временные
        /// ошибки; без связи ждёт её.
        /// </summary>
        public async Task<T> CallFileAsync<T>(int dc, TLMethod<T> method, CancellationToken cancellation)
        {
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, Closed))
            {
                var failures = 0;
                while (true)
                {
                    Task login;
                    lock (_logins)
                        _logins.TryGetValue(dc, out login);
                    TimeSpan delay;
                    try
                    {
                        return await _client.CallFileAsync(dc, method, linked.Token).ConfigureAwait(false);
                    }
                    catch (ObjectDisposedException) when (Closed.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(Closed);
                    }
                    catch (AuthKeyLostException) when (dc != HomeDc && ++failures < MaxFileFailures)
                    {
                        delay = _timings.Seconds(failures); // ключ создастся заново, но вход придётся перенести ещё раз
                    }
                    catch (RpcException e)
                    {
                        if (e.Type == "FLOOD_WAIT" || e.Type == "FLOOD_PREMIUM_WAIT")
                        {
                            delay = _timings.Seconds(e.Parameter);
                        }
                        else if (e.Code == 401 && dc != HomeDc && ++failures < MaxFileFailures)
                        {
                            await BringLoginAsync(dc, login, linked.Token).ConfigureAwait(false);
                            continue;
                        }
                        else if ((e.Code >= 500 || e.Code < 0) && ++failures < MaxFileFailures)
                        {
                            delay = _timings.Seconds(failures);
                        }
                        else
                        {
                            if (dc == HomeDc && IsLoginLost(e))
                                LoginLost?.Invoke(e.Error);
                            throw;
                        }
                    }
                    await Task.Delay(delay, linked.Token).ConfigureAwait(false);
                }
            }
        }

        /// <param name="failed">Каким был вход до неудачного запроса: если его уже перенесли заново, достаточно повторить запрос.</param>
        private async Task BringLoginAsync(int dc, Task failed, CancellationToken cancellation)
        {
            Task login;
            lock (_logins)
            {
                _logins.TryGetValue(dc, out login);
                if (login == failed)
                    _logins[dc] = login = ImportLoginAsync(dc);
            }
            await Task.WhenAny(login, Task.Delay(Timeout.Infinite, cancellation)).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            await login.ConfigureAwait(false);
        }

        private async Task ImportLoginAsync(int dc)
        {
            var exported = await CallAsync(new AuthExportAuthorization { DcId = dc }).ConfigureAwait(false);
            await _client.CallFileAsync(dc, new AuthImportAuthorization { Id = exported.Id, Bytes = exported.Bytes }, Closed).ConfigureAwait(false);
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
