using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Proto;
using Golub.TL.Proto.Methods;

namespace Golub.MTProto
{
    /// <summary>
    /// Сессия с одним дата-центром. Сама соединяется, создаёт ключ, переподключается после обрыва и следит,
    /// чтобы каждый запрос был доставлен. Запросы можно отправлять и без сети: они подождут в очереди.
    /// </summary>
    /// <remarks>
    /// Состояние защищено _lock. События и завершение запросов вызываются вне блокировки.
    /// Описание протокола: https://core.telegram.org/mtproto/service_messages
    /// </remarks>
    internal sealed class MtpSession : IDisposable
    {
        private const uint RpcResultId = 0xf35c6d01;
        private const uint ContainerId = 0x73f1f8dc;

        // Пределы сервера: 1024 сообщения в контейнере, 8192 номера в подтверждении.
        private const int MaxContainerMessages = 1000;

        // Меньше, чем разрешает сервер: на медленной связи полмегабайта надолго задержали бы пинг.
        private const int MaxContainerSize = 1 << 17;
        private const int MaxAcks = 8192;

        private const int AcksToSendNow = 16;
        private const int MaxRejections = 5;
        private const int MaxKeyErrors = 3;
        private const int PacketHistory = 256;
        private const int TestDcShift = 10000;

        private readonly object _lock = new object();
        private readonly int _dcId;
        private readonly Func<DataCenter> _address;
        private readonly Func<DataCenter, CancellationToken, Task<PacketConnection>> _connect;
        private readonly ICrypto _crypto;
        private readonly RsaKey _rsa;
        private readonly byte[] _initPrefix;
        private readonly MtpTimings _timings;
        private readonly MessageClock _clock;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly SemaphoreSlim _wake = new SemaphoreSlim(0);
        private readonly Stopwatch _time = Stopwatch.StartNew();

        private readonly Dictionary<long, PendingCall> _sent = new Dictionary<long, PendingCall>();
        private readonly List<SentPacket> _packets = new List<SentPacket>();
        private readonly List<long> _acks = new List<long>();
        private readonly ReceivedIds _received = new ReceivedIds();
        private Queue<OutgoingMessage> _queue = new Queue<OutgoingMessage>();

        private MessageCipher _cipher;
        private byte[] _authKey;
        private long _salt;
        private bool _isStateChanged;
        private long _sessionId;
        private int _contentMessages;
        private bool _isInitialized;
        private bool _isStarted;
        private bool _isAlive;
        private bool _isAckScheduled;
        private bool _isPingRequested;
        private TimeSpan _pingAt;
        private TimeSpan _receivedAt;
        private Exception _fatal;
        private PacketConnection _connection;
        private CancellationTokenSource _attempt; // пока соединение только устанавливается

        // Завершается, когда ждать больше незачем: связь появилась или приложение вернулось из фона.
        private TaskCompletionSource<bool> _hurry = new TaskCompletionSource<bool>();
        private bool _isPaused;

        /// <param name="initPrefix">Начало invokeWithLayer(initConnection(...)): к нему дописывается первый запрос сессии.</param>
        public MtpSession(DcState state, Func<DataCenter> address, RsaKey rsa, byte[] initPrefix,
            Func<DataCenter, CancellationToken, Task<PacketConnection>> connect, ICrypto crypto, MtpTimings timings, Func<DateTime> utcNow)
        {
            _dcId = state.DcId;
            _address = address;
            _rsa = rsa;
            _initPrefix = initPrefix;
            _connect = connect;
            _crypto = crypto;
            _timings = timings;
            _clock = new MessageClock(state.TimeOffset, utcNow);
            _sessionId = crypto.RandomInt64();
            _salt = state.Salt;
            if (state.AuthKey != null)
                UseKey(new AuthKey(state.AuthKey, crypto));
        }

        public event Action Connected;

        /// <summary>Соединение не удалось или оборвалось. Сессия сама попробует снова.</summary>
        public event Action<Exception> Disconnected;

        /// <summary>Обновления в порядке получения, из фонового потока. Обработчик не должен задерживать поток.</summary>
        public event Action<UpdatesBase> Updates;

        /// <summary>Часть обновлений могла потеряться: нужно запросить разницу (updates.getDifference).</summary>
        public event Action UpdatesLost;

        /// <summary>Ключ, соль или поправка времени изменились, их нужно сохранить.</summary>
        public event Action<DcState> StateChanged;

        /// <summary>Сервер забыл ключ. Сессия больше не работает.</summary>
        public event Action KeyLost;

        public async Task<T> CallAsync<T>(TLMethod<T> method, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var call = new PendingCall<T>(method);
            lock (_lock)
            {
                if (_fatal != null)
                    throw _fatal;
                Enqueue(call);
                if (!_isStarted)
                {
                    _isStarted = true;
                    var ignored = Task.Run(() => RunAsync());
                }
            }
            using (cancellation.Register(() => Cancel(call)))
                return await call.Task.ConfigureAwait(false);
        }

        /// <summary>Закрывает соединение до вызова <see cref="Reconnect"/>. Запросы остаются в очереди.</summary>
        public void Pause()
        {
            PacketConnection connection;
            CancellationTokenSource attempt;
            lock (_lock)
            {
                _isPaused = true;
                connection = _connection;
                attempt = _attempt;
            }
            connection?.Dispose();
            Cancel(attempt);
        }

        /// <summary>Соединяется заново сразу, без паузы между попытками.</summary>
        public void Reconnect()
        {
            PacketConnection connection;
            CancellationTokenSource attempt;
            TaskCompletionSource<bool> hurry;
            lock (_lock)
            {
                _isPaused = false;
                connection = _connection;
                attempt = _attempt; // она могла идти через прежнюю сеть или прежний прокси
                hurry = _hurry;
                _hurry = new TaskCompletionSource<bool>();
            }
            connection?.Dispose();
            Task.Run(() => hurry.TrySetResult(true)); // продолжение не должно выполняться в потоке того, кто вызвал
            Cancel(attempt);
        }

        private static void Cancel(CancellationTokenSource attempt)
        {
            if (attempt != null)
                Task.Run(() => attempt.Cancel());
        }

        public void Dispose()
        {
            Stop(new ObjectDisposedException(nameof(MtpSession)));
            _stop.Cancel();
            CancellationTokenSource attempt;
            lock (_lock)
                attempt = _attempt;
            Cancel(attempt);
        }

        private void Stop(Exception reason)
        {
            List<PendingCall> calls;
            lock (_lock)
            {
                if (_fatal != null)
                    return;
                _fatal = reason;
                calls = _sent.Values.Concat(_queue.OfType<PendingCall>()).ToList();
                _sent.Clear();
                _queue.Clear();
            }
            foreach (var call in calls)
                call.Fail(reason);
        }

        private void Cancel<T>(PendingCall<T> call)
        {
            call.Cancel();
            lock (_lock)
                _sent.Remove(call.MsgId);
        }

        #region Соединение

        private async Task RunAsync()
        {
            var delay = _timings.MinReconnectDelay;
            var keyErrors = 0;
            while (!_stop.IsCancellationRequested)
            {
                Exception error = null;
                Task hurry;
                bool isPaused;
                lock (_lock)
                {
                    hurry = _hurry.Task;
                    isPaused = _isPaused;
                }
                if (isPaused)
                {
                    await Task.WhenAny(hurry, Task.Delay(Timeout.Infinite, _stop.Token)).ConfigureAwait(false);
                    delay = _timings.MinReconnectDelay;
                    continue;
                }
                _isAlive = false;
                var hadKey = _cipher != null;
                try
                {
                    await ConnectAndServeAsync().ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    // Причин много: сеть, сервер, проверки. Действие всегда одно: закрыть соединение и начать заново.
                    error = e;
                }
                if (_stop.IsCancellationRequested)
                    return;
                if (error == null)
                    continue; // пока устанавливалось соединение, клиента приостановили или велели начать заново

                if (_isAlive)
                {
                    delay = _timings.MinReconnectDelay;
                    keyErrors = 0;
                }
                var code = (error as MtpTransportException)?.Code;
                // Одиночная ошибка бывает и при сбое сервера, а потеря ключа означает выход из аккаунта.
                if (code == MtpTransportException.KeyNotFound && hadKey && ++keyErrors == MaxKeyErrors)
                {
                    Stop(new AuthKeyLostException());
                    KeyLost?.Invoke();
                    return;
                }
                if (code == MtpTransportException.Flood)
                    delay = _timings.MaxReconnectDelay;

                Disconnected?.Invoke(error);
                await Task.WhenAny(hurry, Task.Delay(delay, _stop.Token)).ConfigureAwait(false);
                delay = hurry.IsCompleted ? _timings.MinReconnectDelay : Min(delay + delay, _timings.MaxReconnectDelay);
            }
        }

        private async Task ConnectAndServeAsync()
        {
            var address = _address();
            var opened = await ConnectAsync(address).ConfigureAwait(false);
            if (opened == null)
                return;
            using (var connection = opened)
            using (_stop.Token.Register(connection.Dispose))
            {
                lock (_lock)
                {
                    if (_isPaused)
                        return;
                    _connection = connection;
                }
                if (_cipher == null)
                    await CreateKeyAsync(connection, address).ConfigureAwait(false);
                lock (_lock)
                {
                    // Пока клиент молчит, сервер не знает, что сессия переехала на это соединение, и копит обновления.
                    _isPingRequested = true;
                    _pingAt = _time.Elapsed;
                    _receivedAt = TimeSpan.Zero;
                    AskAboutSentCalls();
                }
                Connected?.Invoke();

                using (var closed = new CancellationTokenSource())
                {
                    var loops = new[] { SendAsync(connection, closed.Token), ReceiveAsync(connection), WatchAsync(connection, closed.Token) };
                    try
                    {
                        await (await Task.WhenAny(loops).ConfigureAwait(false)).ConfigureAwait(false);
                    }
                    finally
                    {
                        closed.Cancel();
                        connection.Dispose();
                        // Остальные циклы завершатся ошибкой: соединение закрыто. Важна только первая.
                        await Task.WhenAny(Task.WhenAll(loops)).ConfigureAwait(false);
                    }
                }
            }
        }

        /// <returns>null — попытку прервал сам клиент: его приостановили или велели соединиться заново. Это не ошибка.</returns>
        private async Task<PacketConnection> ConnectAsync(DataCenter address)
        {
            var attempt = new CancellationTokenSource();
            lock (_lock)
            {
                if (_isPaused || _stop.IsCancellationRequested)
                    return null;
                _attempt = attempt;
            }
            try
            {
                return await _connect(address, attempt.Token).ConfigureAwait(false);
            }
            catch (Exception) when (attempt.IsCancellationRequested)
            {
                return null;
            }
            finally
            {
                lock (_lock)
                    _attempt = null;
            }
        }

        private async Task CreateKeyAsync(PacketConnection connection, DataCenter address)
        {
            var creator = new AuthKeyCreator(request => WithTimeout(ExchangeAsync(connection, request)), _rsa, _crypto);
            await creator.CreateAsync(address.IsTest ? address.Id + TestDcShift : address.Id).ConfigureAwait(false);
            lock (_lock)
            {
                _salt = creator.Salt;
                _clock.Set(creator.ServerTime);
                UseKey(creator.Key);
                _isStateChanged = true;
            }
            SaveState();
        }

        private async Task<byte[]> ExchangeAsync(PacketConnection connection, byte[] request)
        {
            await connection.SendAsync(PlainMessage.Pack(_clock.Next(), request)).ConfigureAwait(false);
            return PlainMessage.Unpack(await connection.ReceiveAsync().ConfigureAwait(false));
        }

        private async Task<T> WithTimeout<T>(Task<T> task)
        {
            var first = await Task.WhenAny(task, Task.Delay(_timings.ConnectTimeout, _stop.Token)).ConfigureAwait(false);
            if (first != task)
                throw new TimeoutException("Сервер не отвечает");
            return await task.ConfigureAwait(false);
        }

        private async Task SendAsync(PacketConnection connection, CancellationToken closed)
        {
            while (true)
            {
                Func<byte[]> packet;
                while ((packet = NextPacket()) != null)
                    await connection.SendAsync(packet()).ConfigureAwait(false);
                await _wake.WaitAsync(closed).ConfigureAwait(false);
            }
        }

        private async Task ReceiveAsync(PacketConnection connection)
        {
            while (true)
            {
                var message = _cipher.Decrypt(await connection.ReceiveAsync().ConfigureAwait(false));
                MtpSecurityException.Check(message.SessionId == _sessionId, "Сообщение относится к другой сессии");
                lock (_lock)
                {
                    _isAlive = true;
                    _receivedAt = _time.Elapsed;
                    _clock.Observe(message.MsgId);
                }
                Handle(message.MsgId, message.SeqNo, message.Body, false);
                SaveState();
            }
        }

        // Обрыв связи не всегда виден: телефон мог сменить сеть. Поэтому тишину проверяет пинг.
        private async Task WatchAsync(PacketConnection connection, CancellationToken closed)
        {
            var moved = 0L;
            var movedAt = _time.Elapsed;
            while (true)
            {
                await Task.Delay(TimeSpan.FromTicks(_timings.SilenceTimeout.Ticks / 4), closed).ConfigureAwait(false);
                lock (_lock)
                {
                    var now = _time.Elapsed;
                    if (connection.Moved != moved)
                    {
                        moved = connection.Moved;
                        movedAt = now;
                    }
                    var isWaiting = _pingAt > _receivedAt;
                    var isSilent = now - movedAt > _timings.SilenceTimeout;
                    if (isWaiting && isSilent && now - _pingAt > _timings.SilenceTimeout)
                        throw new TimeoutException("Сервер перестал отвечать");
                    if (now - _pingAt > _timings.PingInterval || !isWaiting && _sent.Count > 0 && isSilent)
                    {
                        _pingAt = now;
                        _isPingRequested = true;
                        Wake();
                    }
                }
            }
        }

        private void UseKey(AuthKey key)
        {
            _authKey = key.Data;
            _cipher = new MessageCipher(key, _crypto);
        }

        private void SaveState()
        {
            DcState state;
            lock (_lock)
            {
                if (!_isStateChanged)
                    return;
                _isStateChanged = false;
                state = new DcState { DcId = _dcId, AuthKey = _authKey, Salt = _salt, TimeOffset = _clock.Offset };
            }
            StateChanged?.Invoke(state);
        }

        #endregion

        #region Отправка

        private void Enqueue(OutgoingMessage message)
        {
            _queue.Enqueue(message);
            Wake();
        }

        private void Wake()
        {
            if (_wake.CurrentCount == 0)
                _wake.Release();
        }

        /// <summary>Собирает всё, что ждёт отправки. Шифрование — в возвращённой функции, уже вне блокировки.</summary>
        private Func<byte[]> NextPacket()
        {
            lock (_lock)
            {
                var messages = TakeMessages();
                if (messages.Count == 0)
                    return null;

                var container = new TLWriter();
                container.WriteUInt32(ContainerId);
                container.WriteInt32(messages.Count);
                byte[] body = null;
                var packet = new SentPacket { Messages = messages };
                var seqNo = 0;
                foreach (var message in messages)
                {
                    body = message.Body;
                    packet.Id = message.MsgId = _clock.Next();
                    // Нечётный номер просит подтверждение; служебным сообщениям оно не нужно.
                    seqNo = 2 * _contentMessages;
                    var call = message as PendingCall;
                    if (call != null)
                    {
                        seqNo++;
                        _contentMessages++;
                        _sent.Add(call.MsgId, call);
                        call.IsInitializing = !_isInitialized;
                        if (call.IsInitializing)
                            body = Bytes.Concat(_initPrefix, body);
                    }
                    container.WriteInt64(message.MsgId);
                    container.WriteInt32(seqNo);
                    container.WriteInt32(body.Length);
                    container.WriteRaw(body, 0, body.Length);
                }
                if (messages.Count > 1)
                {
                    body = container.ToArray();
                    packet.Id = _clock.Next();
                    seqNo = 2 * _contentMessages;
                }
                foreach (var message in messages)
                    message.PacketId = packet.Id;
                // Выполненные запросы не держим в памяти: при отправке файлов это были бы десятки мегабайт.
                _packets.RemoveAll(p => p.Messages.TrueForAll(m => !IsUnresolved(p, m)));
                if (_packets.Count == PacketHistory)
                    _packets.RemoveAt(0);
                _packets.Add(packet);

                var salt = _salt;
                var sessionId = _sessionId;
                return () => _cipher.Encrypt(salt, sessionId, packet.Id, seqNo, body);
            }
        }

        private List<OutgoingMessage> TakeMessages()
        {
            var messages = new List<OutgoingMessage>();
            if (_acks.Count > 0)
            {
                var ids = _acks.Take(MaxAcks).ToArray();
                _acks.RemoveRange(0, ids.Length);
                messages.Add(new OutgoingMessage(new MsgsAck { MsgIds = ids }) { IsDisposable = true });
            }
            if (_isPingRequested)
            {
                _isPingRequested = false;
                messages.Add(new OutgoingMessage(new PingDelayDisconnect
                {
                    PingId = _crypto.RandomInt64(),
                    // Если приложение исчезнет без предупреждения, сервер сам закроет соединение.
                    DisconnectDelay = (int)Math.Ceiling((_timings.PingInterval + _timings.SilenceTimeout + _timings.SilenceTimeout).TotalSeconds),
                }) { IsDisposable = true });
            }
            var size = 0;
            while (_queue.Count > 0 && messages.Count < MaxContainerMessages)
            {
                var next = _queue.Peek();
                size += next.Body.Length;
                if (size > MaxContainerSize && messages.Count > 0)
                    break;
                _queue.Dequeue();
                if (!((next as PendingCall)?.IsDone ?? false)) // запрос могли отменить
                    messages.Add(next);
            }
            return messages;
        }

        private void Requeue(OutgoingMessage message)
        {
            _sent.Remove(message.MsgId);
            message.MsgId = message.PacketId = 0;
            Enqueue(message);
        }

        private void RequeueCalls(Func<PendingCall, bool> filter)
        {
            foreach (var call in _sent.Values.Where(filter).OrderBy(c => c.MsgId).ToList())
                Requeue(call);
        }

        /// <summary>
        /// После обрыва неизвестно, что успело дойти. Повторять запросы вслепую нельзя: действие выполнилось бы дважды.
        /// </summary>
        private void AskAboutSentCalls()
        {
            DropServiceMessages();
            var ids = _sent.Keys.ToArray();
            if (ids.Length > 0)
                Enqueue(new OutgoingMessage(new MsgsStateReq { MsgIds = ids }) { StateOf = ids });
        }

        private void DropServiceMessages()
        {
            _queue = new Queue<OutgoingMessage>(_queue.OfType<PendingCall>());
        }

        private void StartNewSession()
        {
            _sessionId = _crypto.RandomInt64();
            _contentMessages = 0;
            _isInitialized = false;
            _received.Clear();
            _acks.Clear();
            _packets.Clear();
            DropServiceMessages();
            RequeueCalls(c => true);
        }

        private void Acknowledge(long id)
        {
            _acks.Add(id);
            if (_acks.Count >= AcksToSendNow)
            {
                Wake();
            }
            else if (!_isAckScheduled)
            {
                // Обычно подтверждение уходит вместе с ближайшим запросом, без отдельного пакета.
                _isAckScheduled = true;
                Task.Delay(_timings.AckDelay).ContinueWith(t =>
                {
                    lock (_lock)
                    {
                        _isAckScheduled = false;
                        if (_acks.Count > 0)
                            Wake();
                    }
                }, TaskScheduler.Default);
            }
        }

        #endregion

        #region Получение

        private void Handle(long msgId, int seqNo, TLReader r, bool isInContainer)
        {
            MtpSecurityException.Check((msgId & 1) != 0, "Чётный номер сообщения от сервера");
            if (r.PeekUInt32() == ContainerId)
            {
                if (isInContainer)
                    throw new TLException("Контейнер внутри контейнера");
                HandleContainer(r);
                return;
            }

            bool isNew;
            lock (_lock)
            {
                isNew = _received.Add(msgId);
                // Повтор означает, что прошлое подтверждение не дошло, поэтому подтверждается и он.
                if ((seqNo & 1) != 0)
                    Acknowledge(msgId);
            }
            if (isNew)
                HandleContent(msgId, r);
        }

        private void HandleContainer(TLReader r)
        {
            r.ReadUInt32();
            for (var count = r.ReadInt32(); count > 0; count--)
            {
                var msgId = r.ReadInt64();
                var seqNo = r.ReadInt32();
                Handle(msgId, seqNo, new TLReader(r.ReadFixed(r.ReadInt32())), true);
            }
        }

        private void HandleContent(long msgId, TLReader r)
        {
            if (r.PeekUInt32() == GzipPacked.TLId)
                r = Unpack(r);
            switch (r.PeekUInt32())
            {
                case RpcResultId:
                    OnResult(r);
                    break;
                case NewSessionCreated.TLId:
                    OnNewSession((NewSessionCreated)ProtoSchema.Read(r));
                    break;
                case BadServerSalt.TLId:
                    OnBadSalt((BadServerSalt)ProtoSchema.Read(r));
                    break;
                case BadMsgNotification.TLId:
                    OnBadMessage(msgId, (BadMsgNotification)ProtoSchema.Read(r));
                    break;
                case MsgsStateInfo.TLId:
                    OnStateInfo((MsgsStateInfo)ProtoSchema.Read(r));
                    break;
                case MsgDetailedInfo.TLId:
                    var info = (MsgDetailedInfo)ProtoSchema.Read(r);
                    OnAnswerWaiting(info.AnswerMsgId, info.MsgId);
                    break;
                case MsgNewDetailedInfo.TLId:
                    OnAnswerWaiting(((MsgNewDetailedInfo)ProtoSchema.Read(r)).AnswerMsgId, null);
                    break;
                case MsgsStateReq.TLId:
                    OnStateRequest(msgId, (MsgsStateReq)ProtoSchema.Read(r));
                    break;
                case MsgResendReq.TLId:
                    var ids = ((MsgResendReq)ProtoSchema.Read(r)).MsgIds;
                    lock (_lock)
                        RequeueCalls(c => ids.Contains(c.MsgId));
                    break;
                case MsgsAck.TLId: // доставку подтверждает сам ответ
                case MsgsAllInfo.TLId:
                case Pong.TLId: // важно лишь то, что что-то пришло
                case FutureSalts.TLId:
                    break;
                default:
                    OnUpdates(r);
                    break;
            }
        }

        private static TLReader Unpack(TLReader r)
        {
            var unpacked = new TLReader(Gzip.Unpack(((GzipPacked)ProtoSchema.Read(r)).PackedData));
            if (unpacked.PeekUInt32() == GzipPacked.TLId)
                throw new TLException("Сжатые данные внутри сжатых");
            return unpacked;
        }

        private void OnResult(TLReader r)
        {
            r.ReadUInt32();
            PendingCall call;
            lock (_lock)
            {
                var id = r.ReadInt64();
                if (!_sent.TryGetValue(id, out call))
                    return; // запрос отменён или ответ уже был
                _sent.Remove(id);
            }
            try
            {
                if (r.PeekUInt32() == GzipPacked.TLId)
                    r = Unpack(r);
                if (r.PeekUInt32() == RpcError.TLId)
                {
                    OnError(call, (RpcError)ProtoSchema.Read(r));
                    return;
                }
            }
            catch (TLException e)
            {
                call.Fail(e);
                return;
            }
            if (call.Complete(r) && call.IsInitializing)
                lock (_lock)
                    _isInitialized = true;
        }

        private void OnError(PendingCall call, RpcError error)
        {
            if (error.ErrorMessage == "CONNECTION_NOT_INITED" && !call.IsInitializing)
            {
                lock (_lock)
                {
                    _isInitialized = false;
                    Requeue(call);
                }
                return;
            }
            call.Fail(new RpcException(error.ErrorCode, error.ErrorMessage));
        }

        private void OnUpdates(TLReader r)
        {
            UpdatesBase updates;
            try
            {
                updates = UpdatesBase.Read(r);
            }
            catch (TLException)
            {
                UpdatesLost?.Invoke();
                return;
            }
            Updates?.Invoke(updates);
        }

        // Сервер начал сессию заново: всё, что отправлено до first_msg_id, он не помнит.
        private void OnNewSession(NewSessionCreated created)
        {
            lock (_lock)
            {
                UseSalt(created.ServerSalt);
                var firstPacket = FindPacket(created.FirstMsgId)?.Id ?? created.FirstMsgId;
                RequeueCalls(c => c.PacketId < firstPacket);
            }
            UpdatesLost?.Invoke();
        }

        private void OnBadSalt(BadServerSalt bad)
        {
            lock (_lock)
            {
                UseSalt(bad.NewServerSalt);
                Reject(bad.BadMsgId, bad.ErrorCode, true);
            }
        }

        private void OnBadMessage(long msgId, BadMsgNotification bad)
        {
            const int tooHigh = 17, seqNoTooLow = 32, seqNoTooHigh = 33;
            lock (_lock)
            {
                Reject(bad.BadMsgId, bad.ErrorCode, false);
                // Обычно достаточно отправить сообщение заново. Если номер был слишком мал (16), часы отставали,
                // и их уже поправило время этого уведомления.
                if (bad.ErrorCode != tooHigh && bad.ErrorCode != seqNoTooLow && bad.ErrorCode != seqNoTooHigh)
                    return;

                // Нумерация сбита, продолжать её нельзя. Запрос, который сервер успел принять в старой сессии,
                // выполнится ещё раз; от повторной отправки сообщений защищает их random_id.
                if (bad.ErrorCode == tooHigh)
                {
                    _clock.Set(msgId >> 32);
                    _isStateChanged = true;
                }
                StartNewSession();
            }
            SaveState();
            throw new MtpTransportException("Сервер отверг сообщение с кодом " + bad.ErrorCode + ", нужна новая сессия");
        }

        /// <param name="id">Номер самого пакета или сообщения внутри него.</param>
        private SentPacket FindPacket(long id)
        {
            // Сообщение, отправленное заново, остаётся и в списке старого пакета, но PacketId у него уже новый.
            return _packets.Find(p => p.Id == id || p.Messages.Exists(m => m.MsgId == id && m.PacketId == p.Id));
        }

        /// <summary>Нужно ли ещё сообщение: на него не ответили и его не отправили заново в другом пакете.</summary>
        private bool IsUnresolved(SentPacket packet, OutgoingMessage message)
        {
            return !message.IsDisposable && message.PacketId == packet.Id &&
                   (!(message is PendingCall) || _sent.ContainsKey(message.MsgId));
        }

        private void Reject(long id, int code, bool isWholePacket)
        {
            var packet = FindPacket(id);
            if (packet == null)
                return;
            foreach (var message in packet.Messages)
            {
                if (!IsUnresolved(packet, message) || !isWholePacket && packet.Id != id && message.MsgId != id)
                    continue;
                if (++message.Rejections <= MaxRejections)
                {
                    Requeue(message);
                    continue;
                }
                _sent.Remove(message.MsgId);
                (message as PendingCall)?.Fail(new MtpTransportException("Сервер не принимает запрос, код " + code));
            }
        }

        private void OnStateInfo(MsgsStateInfo info)
        {
            lock (_lock)
            {
                var ids = _packets.SelectMany(p => p.Messages).FirstOrDefault(m => m.StateOf != null && m.MsgId == info.ReqMsgId)?.StateOf;
                for (var i = 0; ids != null && i < Math.Min(ids.Length, info.Info.Length); i++)
                {
                    // 1–3 — сообщение не получено; 4 — получено, ответ придёт сам.
                    PendingCall call;
                    if ((info.Info[i] & 7) < 4 && _sent.TryGetValue(ids[i], out call))
                        Requeue(call);
                }
            }
        }

        // Вместо самого ответа сервер сообщил, что он готов.
        private void OnAnswerWaiting(long answerId, long? requestId)
        {
            lock (_lock)
            {
                if (_received.Contains(answerId) || requestId != null && !_sent.ContainsKey(requestId.Value))
                    Acknowledge(answerId);
                else
                    Enqueue(new OutgoingMessage(new MsgResendReq { MsgIds = new[] { answerId } }));
            }
        }

        private void OnStateRequest(long msgId, MsgsStateReq request)
        {
            lock (_lock)
                Enqueue(new OutgoingMessage(new MsgsStateInfo
                {
                    ReqMsgId = msgId,
                    Info = request.MsgIds.Select(id => _received.StateOf(id)).ToArray(),
                }) { IsDisposable = true });
        }

        private void UseSalt(long salt)
        {
            _isStateChanged |= salt != _salt;
            _salt = salt;
        }

        #endregion

        private static TimeSpan Min(TimeSpan a, TimeSpan b)
        {
            return a < b ? a : b;
        }

        private sealed class SentPacket
        {
            public long Id;
            public List<OutgoingMessage> Messages;
        }
    }
}
