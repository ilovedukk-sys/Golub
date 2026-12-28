using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;
using Golub.TL.Proto.Methods;

namespace Golub.MTProto
{
    /// <summary>
    /// Вход в библиотеку: вызывает методы API в нужном дата-центре, переезжает между ними по указанию сервера
    /// и повторяет запросы, которые не удались временно.
    /// </summary>
    public sealed class MtpClient : IDisposable
    {
        private const int DefaultDc = 2;
        private const int MaxMigrations = 3;
        private const int MaxServerFailures = 3;

        private readonly object _lock = new object();
        private readonly ClientOptions _options;
        private readonly RsaKey _rsa;
        private readonly byte[] _initPrefix;
        private readonly Dictionary<int, DataCenter> _addresses;
        private readonly Dictionary<int, MtpSession> _sessions = new Dictionary<int, MtpSession>();
        private readonly Dictionary<int, FileSession> _fileSessions = new Dictionary<int, FileSession>();
        private int _mainDc;
        private bool _isPaused;
        private bool _isDisposed;

        public MtpClient(ClientOptions options)
        {
            _options = options;
            _rsa = options.ServerKey ?? RsaKey.ForServers(options.IsTest, options.Crypto);
            _initPrefix = InitPrefix(options);
            _addresses = DataCenter.Defaults(options.IsTest).ToDictionary(dc => dc.Id);
            _mainDc = _addresses.ContainsKey(options.Store.MainDc) ? options.Store.MainDc : DefaultDc;
        }

        /// <summary>Обновления основного дата-центра. Вызывается из фонового потока, по порядку.</summary>
        public event Action<UpdatesBase> Updates;

        /// <summary>Часть обновлений могла потеряться: нужен updates.getDifference.</summary>
        public event Action UpdatesLost;

        /// <summary>true — связь с основным дата-центром есть, false — её нет, идёт переподключение.</summary>
        public event Action<bool> ConnectionChanged;

        /// <summary>Причина каждого обрыва, для журнала.</summary>
        public event Action<Exception> Disconnected;

        /// <summary>Сервер забыл ключ этого дата-центра. Для основного это означает выход из аккаунта.</summary>
        public event Action<int> AuthKeyLost;

        public int MainDc
        {
            get
            {
                lock (_lock)
                    return _mainDc;
            }
        }

        /// <summary>Время по часам сервера: часы телефона могут ошибаться на часы и дни.</summary>
        public DateTime ServerTime
        {
            get
            {
                var state = _options.Store.Load(MainDc);
                return _options.UtcNow().AddSeconds(state?.TimeOffset ?? 0);
            }
        }

        /// <summary>Прокси или null. После смены соединения открываются заново.</summary>
        public Proxy Proxy
        {
            get
            {
                lock (_lock)
                    return _options.Proxy;
            }
            set
            {
                bool isPaused;
                lock (_lock)
                {
                    if (Equals(_options.Proxy, value))
                        return;
                    _options.Proxy = value;
                    isPaused = _isPaused;
                }
                if (!isPaused)
                    Reconnect();
            }
        }

        /// <summary>Соединяется через прокси и ждёт ответа Telegram.</summary>
        /// <returns>За сколько прошёл один запрос туда и обратно.</returns>
        /// <exception cref="Exception">Прокси не отвечает или не принял данные для входа.</exception>
        public async Task<TimeSpan> CheckProxyAsync(Proxy proxy, CancellationToken cancellation = default(CancellationToken))
        {
            using (var connection = await ProxyConnector.ConnectAsync(_options, proxy, AddressOf(MainDc), ServerTime, cancellation).ConfigureAwait(false))
            {
                // Прокси MTProto принимает соединение и без Telegram, поэтому спрашиваем сам Telegram: это первый шаг создания ключа.
                var time = Stopwatch.StartNew();
                var request = new ReqPqMulti { Nonce = _options.Crypto.RandomBytes(16) }.ToBytes();
                await connection.SendAsync(PlainMessage.Pack(new MessageClock(0, _options.UtcNow).Next(), request)).ConfigureAwait(false);
                var answer = connection.ReceiveAsync();
                if (await Task.WhenAny(answer, Task.Delay(_options.Timings.ConnectTimeout, cancellation)).ConfigureAwait(false) != answer)
                {
                    var ignored = answer.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    throw new TimeoutException("Сервер не отвечает");
                }
                PlainMessage.Unpack(await answer.ConfigureAwait(false));
                return time.Elapsed;
            }
        }

        /// <summary>
        /// Переводит клиента в другой дата-центр. Обычно это делается само по ошибкам *_MIGRATE,
        /// но при входе по QR-коду сервер называет новый дата-центр в обычном ответе.
        /// </summary>
        public void MoveToDc(int dc)
        {
            if (!MoveTo(dc))
                throw new ArgumentException("Неизвестный дата-центр: " + dc);
        }

        /// <summary>
        /// Вызывает метод в основном дата-центре. Без сети запрос ждёт её появления; ожидание прерывает
        /// <paramref name="cancellation"/>.
        /// </summary>
        /// <exception cref="RpcException">Сервер вернул ошибку.</exception>
        /// <exception cref="AuthKeyLostException">Нужно войти в аккаунт заново.</exception>
        public Task<T> CallAsync<T>(TLMethod<T> method, CancellationToken cancellation = default(CancellationToken))
        {
            return CallAsync(null, method, true, cancellation);
        }

        /// <summary>
        /// То же, но без повтора, когда сервер ответил временной ошибкой. Нужно, если повтор сделал бы то же самое ещё раз.
        /// </summary>
        public Task<T> CallOnceAsync<T>(TLMethod<T> method, CancellationToken cancellation = default(CancellationToken))
        {
            return CallAsync(null, method, false, cancellation);
        }

        /// <summary>Вызывает метод в указанном дата-центре.</summary>
        public Task<T> CallAsync<T>(int dc, TLMethod<T> method, CancellationToken cancellation = default(CancellationToken))
        {
            return CallAsync((int?)dc, method, true, cancellation);
        }

        /// <summary>
        /// Вызывает метод загрузки файлов. Файлы идут по отдельному соединению, чтобы не задерживать сообщения;
        /// оставшись без запросов, оно закрывается. Ошибки сервера не обрабатываются.
        /// </summary>
        public async Task<T> CallFileAsync<T>(int dc, TLMethod<T> method, CancellationToken cancellation = default(CancellationToken))
        {
            FileSession files;
            lock (_lock)
            {
                if (_isDisposed)
                    throw new ObjectDisposedException(nameof(MtpClient));
                if (!_fileSessions.TryGetValue(dc, out files))
                    _fileSessions.Add(dc, files = new FileSession(NewSession(dc)));
                files.Calls++;
            }
            try
            {
                return await files.Session.CallAsync(method, cancellation).ConfigureAwait(false);
            }
            finally
            {
                int uses;
                lock (_lock)
                    uses = --files.Calls == 0 ? ++files.Uses : 0;
                if (uses != 0)
                    CloseWhenIdle(dc, files, uses);
            }
        }

        /// <summary>Запоминает адреса из ответа help.getConfig: встроенные в приложение могут устареть.</summary>
        public void UpdateAddresses(Config config)
        {
            lock (_lock)
            {
                var updated = new HashSet<int>();
                foreach (var option in config.DcOptions)
                {
                    // Адреса только для файлов, CDN и прокси требуют другого протокола; первый в списке — предпочтительный.
                    if (option.Ipv6 || option.MediaOnly || option.Cdn || option.TcpoOnly || option.Secret != null || !updated.Add(option.Id))
                        continue;
                    _addresses[option.Id] = new DataCenter(option.Id, option.IpAddress, option.Port, _options.IsTest);
                }
            }
        }

        /// <summary>
        /// Закрывает соединения до вызова <see cref="Reconnect"/>. Нужно, когда приложение уходит в фон: система всё равно
        /// их оборвёт. Запросы никуда не денутся и выполнятся потом.
        /// </summary>
        public void Pause()
        {
            foreach (var session in SessionsWhen(true))
                session.Pause();
        }

        /// <summary>
        /// Соединяется заново сразу, не дожидаясь паузы между попытками. Нужно, когда приложение вернулось из фона
        /// или телефон сменил сеть.
        /// </summary>
        public void Reconnect()
        {
            foreach (var session in SessionsWhen(false))
                session.Reconnect();
        }

        private List<MtpSession> SessionsWhen(bool isPaused)
        {
            lock (_lock)
            {
                _isPaused = isPaused;
                return _sessions.Values.Concat(_fileSessions.Values.Select(f => f.Session)).ToList();
            }
        }

        public void Dispose()
        {
            List<MtpSession> sessions;
            lock (_lock)
            {
                _isDisposed = true;
                sessions = _sessions.Values.Concat(_fileSessions.Values.Select(f => f.Session)).ToList();
                _sessions.Clear();
                _fileSessions.Clear();
            }
            foreach (var session in sessions)
                session.Dispose();
        }

        private async Task<T> CallAsync<T>(int? requestedDc, TLMethod<T> method, bool isRepeated, CancellationToken cancellation)
        {
            var migrations = 0;
            var failures = 0;
            var floodWait = TimeSpan.Zero;
            while (true)
            {
                var dc = requestedDc ?? MainDc;
                TimeSpan delay;
                try
                {
                    return await SessionFor(dc).CallAsync(method, cancellation).ConfigureAwait(false);
                }
                catch (RpcException e)
                {
                    if (requestedDc == null && IsAccountElsewhere(e) && ++migrations <= MaxMigrations && MoveTo(e.Parameter))
                        continue;

                    if (e.Type == "FLOOD_WAIT" || e.Type == "FLOOD_PREMIUM_WAIT")
                    {
                        delay = TimeSpan.FromSeconds(Math.Max(1, e.Parameter));
                        floodWait += delay;
                        if (floodWait > _options.MaxFloodWait)
                            throw;
                    }
                    else if (isRepeated && (e.Code == 500 || e.Code < 0) && ++failures <= MaxServerFailures)
                    {
                        delay = TimeSpan.FromTicks(_options.RetryDelay.Ticks * failures);
                    }
                    else
                    {
                        throw;
                    }
                }
                await Task.Delay(delay, cancellation).ConfigureAwait(false);
            }
        }

        // FILE_MIGRATE сюда не входит: файл лежит в другом месте, но аккаунт никуда не переехал.
        private static bool IsAccountElsewhere(RpcException e)
        {
            return e.Type == "PHONE_MIGRATE" || e.Type == "NETWORK_MIGRATE" || e.Type == "USER_MIGRATE";
        }

        private bool MoveTo(int dc)
        {
            lock (_lock)
            {
                if (!_addresses.ContainsKey(dc))
                    return false;
                _mainDc = dc;
            }
            _options.Store.MainDc = dc;
            return true;
        }

        private MtpSession SessionFor(int dc)
        {
            lock (_lock)
            {
                if (_isDisposed)
                    throw new ObjectDisposedException(nameof(MtpClient));
                MtpSession session;
                if (_sessions.TryGetValue(dc, out session))
                    return session;
                session = NewSession(dc);
                session.Updates += updates =>
                {
                    if (dc == MainDc)
                        Updates?.Invoke(updates);
                };
                session.UpdatesLost += () =>
                {
                    if (dc == MainDc)
                        UpdatesLost?.Invoke();
                };
                session.Connected += () =>
                {
                    if (dc == MainDc)
                        ConnectionChanged?.Invoke(true);
                };
                session.Disconnected += error =>
                {
                    if (dc == MainDc)
                        ConnectionChanged?.Invoke(false);
                };
                _sessions.Add(dc, session);
                return session;
            }
        }

        private MtpSession NewSession(int dc)
        {
            if (!_addresses.ContainsKey(dc))
                throw new ArgumentException("Неизвестный дата-центр: " + dc);
            var session = new MtpSession(_options.Store.Load(dc) ?? new DcState { DcId = dc }, () => AddressOf(dc),
                _rsa, _initPrefix, (address, stop) => ProxyConnector.ConnectAsync(_options, Proxy, address, ServerTime, stop), _options.Crypto, _options.Timings, _options.UtcNow);
            session.StateChanged += _options.Store.Save;
            session.KeyLost += () => OnKeyLost(dc);
            session.Disconnected += error => Disconnected?.Invoke(error);
            if (_isPaused)
                session.Pause();
            return session;
        }

        private async void CloseWhenIdle(int dc, FileSession files, int uses)
        {
            await Task.Delay(_options.Timings.FilesIdle).ConfigureAwait(false);
            lock (_lock)
            {
                FileSession current;
                if (files.Calls > 0 || files.Uses != uses || !_fileSessions.TryGetValue(dc, out current) || current != files)
                    return;
                _fileSessions.Remove(dc);
            }
            files.Session.Dispose();
        }

        private DataCenter AddressOf(int dc)
        {
            lock (_lock)
                return _addresses[dc];
        }

        private void OnKeyLost(int dc)
        {
            _options.Store.Save(new DcState { DcId = dc });
            lock (_lock)
            {
                _sessions.Remove(dc);
                _fileSessions.Remove(dc);
            }
            AuthKeyLost?.Invoke(dc);
        }

        // Всё, что стоит перед самим запросом в invokeWithLayer(initConnection(запрос)).
        private static byte[] InitPrefix(ClientOptions options)
        {
            return new InvokeWithLayer<TLObject>
            {
                Layer = ApiSchema.Layer,
                Query = new InitConnection<TLObject>
                {
                    ApiId = options.ApiId,
                    DeviceModel = options.DeviceModel,
                    SystemVersion = options.SystemVersion,
                    AppVersion = options.AppVersion,
                    SystemLangCode = options.SystemLanguage,
                    LangPack = "", // свои переводы: приложение не берёт их с сервера
                    LangCode = options.Language,
                    Query = new Nothing(),
                },
            }.ToBytes();
        }

        private sealed class FileSession
        {
            public readonly MtpSession Session;

            /// <summary>Сколько запросов ждут ответа.</summary>
            public int Calls;

            /// <summary>Сколько раз соединение оставалось без запросов: по этому числу видно, что им успели воспользоваться снова.</summary>
            public int Uses;

            public FileSession(MtpSession session)
            {
                Session = session;
            }
        }

        private sealed class Nothing : TLMethod<TLObject>
        {
            public override uint Constructor
            {
                get { return 0; }
            }

            public override void Write(TLWriter w)
            {
            }

            public override void WriteBody(TLWriter w)
            {
            }

            public override TLObject ReadResult(TLReader r)
            {
                throw new NotSupportedException();
            }
        }
    }
}
