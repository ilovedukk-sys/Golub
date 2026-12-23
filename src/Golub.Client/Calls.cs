using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Golub.MTProto;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Client
{
    public enum CallStage
    {
        /// <summary>Звоним, но до телефона собеседника вызов ещё не дошёл.</summary>
        Requesting,

        /// <summary>У собеседника звонит.</summary>
        Ringing,

        /// <summary>Звонят нам.</summary>
        Incoming,

        /// <summary>Трубку сняли, стороны договариваются о ключе.</summary>
        Exchanging,

        /// <summary>Ключ и адреса есть, можно соединяться.</summary>
        Active,
        Ended,
    }

    public enum CallEnd
    {
        /// <summary>Повесили трубку.</summary>
        HungUp,
        Busy,

        /// <summary>Не ответили.</summary>
        Missed,

        /// <summary>Пропала связь или вышла ошибка.</summary>
        Disconnected,
    }

    /// <summary>Телефонный разговор. Меняется только внутри <see cref="Calls"/>.</summary>
    public sealed class TelegramCall
    {
        internal TelegramCall(PeerId peer, bool isOutgoing)
        {
            Peer = peer;
            IsOutgoing = isOutgoing;
        }

        public PeerId Peer { get; }
        public bool IsOutgoing { get; }
        public CallStage Stage { get; internal set; }

        /// <summary>Чем закончился; имеет смысл в <see cref="CallStage.Ended"/>.</summary>
        public CallEnd End { get; internal set; }

        /// <summary>Общий ключ, 256 байт. Как и всё ниже, известен в <see cref="CallStage.Active"/>.</summary>
        public byte[] Key { get; internal set; }

        /// <summary>Четыре картинки для сверки: у собеседника должны быть такие же.</summary>
        public string[] Emoji { get; internal set; }

        /// <summary>Серверы, которые помогают соединиться.</summary>
        public PhoneConnectionBase[] Connections { get; internal set; }

        /// <summary>Можно соединяться напрямую; иначе только через посредников Telegram.</summary>
        public bool IsDirectAllowed { get; internal set; }

        internal long Id { get; set; }
        internal long AccessHash { get; set; }
        internal BigInteger Secret { get; set; }
        internal BigInteger Prime { get; set; }
        internal byte[] OwnPublic { get; set; }

        /// <summary>Обещание звонящего: своё число он покажет только после ответа, и подогнать его уже не сможет.</summary>
        internal byte[] PromisedHash { get; set; }

        internal InputPhoneCall Input
        {
            get { return new InputPhoneCall { Id = Id, AccessHash = AccessHash }; }
        }
    }

    /// <summary>
    /// Звонки: вызов, ответ, обмен ключами и отбой. Сам звук передаёт другая библиотека. Порядок описан здесь:
    /// https://core.telegram.org/api/end-to-end/video-calls
    /// </summary>
    public sealed class Calls
    {
        private const int PublicSize = 256;
        private const int MinLayer = 65;
        private const int MaxLayer = 92;

        // Вызов старше этого уже неактуален: приложение открыли после него.
        private const int MaxAge = 60;

        // Сколько ждать, пока вызов дойдёт до телефона, пока ответят и пока обменяются ключами.
        private const int DeliverSeconds = 30;
        private const int RingSeconds = 90;
        private const int ExchangeSeconds = 30;

        private readonly object _sync;
        private readonly ApiConnection _api;
        private readonly Peers _peers;
        private readonly UpdateHandler _handler;
        private readonly ClientEvents _events;
        private readonly ICrypto _crypto;
        private readonly ClientTimings _timings;
        private readonly Func<int> _now;
        private Group _group;
        private TelegramCall _current;

        internal Calls(object sync, ApiConnection api, Peers peers, UpdateHandler handler, ClientEvents events, ICrypto crypto, ClientTimings timings, Func<int> now)
        {
            _sync = sync;
            _api = api;
            _peers = peers;
            _handler = handler;
            _events = events;
            _crypto = crypto;
            _timings = timings;
            _now = now;
            handler.CallUpdated += OnUpdate;
            handler.CallSignaled += OnSignal;
        }

        /// <summary>
        /// Версии библиотеки звонков, на языке которых мы умеем разговаривать. Пока их не назвали, звонить нельзя, а на чужие вызовы
        /// отвечать некому.
        /// </summary>
        public string[] Versions { get; set; } = new string[0];

        /// <summary>Нынешний разговор или null.</summary>
        public TelegramCall Current
        {
            get
            {
                lock (_sync)
                    return _current;
            }
        }

        private PhoneCallProtocol Protocol
        {
            get { return new PhoneCallProtocol { UdpP2p = true, UdpReflector = true, MinLayer = MinLayer, MaxLayer = MaxLayer, LibraryVersions = Versions }; }
        }

        #region Действия пользователя

        /// <exception cref="InvalidOperationException">Уже идёт другой разговор.</exception>
        public async Task<TelegramCall> StartAsync(PeerId user)
        {
            var call = new TelegramCall(user, true);
            InputUserBase address;
            lock (_sync)
            {
                if (_current != null)
                    throw new InvalidOperationException("Уже идёт другой разговор");
                address = _peers.InputUser(user);
                if (address == null)
                    throw new ArgumentException("Неизвестный собеседник " + user);
                _current = call;
                Raise(call);
            }
            try
            {
                await PrepareAsync(call).ConfigureAwait(false);
                var answer = await _api.CallAsync(new PhoneRequestCall
                {
                    UserId = address, RandomId = (int)_crypto.RandomInt64(), GAHash = _crypto.Sha256(call.OwnPublic), Protocol = Protocol,
                }).ConfigureAwait(false);
                Apply(call, answer);
                Limit(call, CallStage.Requesting, DeliverSeconds, CallEnd.Missed);
            }
            catch (Exception)
            {
                Finish(call, CallEnd.Disconnected, false);
                throw;
            }
            return call;
        }

        /// <summary>Снимает трубку.</summary>
        public async Task AcceptAsync(TelegramCall call)
        {
            lock (_sync)
            {
                if (_current != call || call.Stage != CallStage.Incoming)
                    return;
                call.Stage = CallStage.Exchanging;
                Raise(call);
            }
            try
            {
                await PrepareAsync(call).ConfigureAwait(false);
                Limit(call, CallStage.Exchanging, ExchangeSeconds, CallEnd.Disconnected);
                Apply(call, await _api.CallAsync(new PhoneAcceptCall { Peer = call.Input, GB = call.OwnPublic, Protocol = Protocol }).ConfigureAwait(false));
            }
            catch (Exception)
            {
                Finish(call, CallEnd.Disconnected, true);
                throw;
            }
        }

        /// <summary>Вешает трубку, отклоняет вызов или сообщает, что связь пропала.</summary>
        /// <param name="seconds">Сколько длился разговор.</param>
        public void HangUp(TelegramCall call, int seconds = 0, bool isLost = false)
        {
            Finish(call, isLost ? CallEnd.Disconnected : call.Stage == CallStage.Incoming ? CallEnd.Busy : call.Stage == CallStage.Active ? CallEnd.HungUp : CallEnd.Missed, true, seconds);
        }

        /// <summary>Передаёт собеседнику служебный пакет.</summary>
        public void SendSignal(TelegramCall call, byte[] packet)
        {
            _api.Run(() => _api.CallAsync(new PhoneSendSignalingData { Peer = call.Input, Data = packet }));
        }

        #endregion

        #region Обновления

        private void OnUpdate(PhoneCallBase update)
        {
            var requested = update as PhoneCallRequested;
            if (requested != null)
            {
                OnRequested(requested);
                return;
            }
            var id = IdOf(update);
            // Ответ собеседника может обогнать ответ сервера на сам вызов: тогда номера мы ещё не знаем.
            if (_current != null && (_current.Id == id || _current.Id == 0 && _current.IsOutgoing))
                Handle(_current, update);
        }

        private void OnSignal(UpdatePhoneCallSignalingData update)
        {
            if (_current?.Id == update.PhoneCallId)
                _events.RaiseCallSignal(_current, update.Data);
        }

        private void OnRequested(PhoneCallRequested update)
        {
            if (update.AdminId == _peers.SelfId || _current?.Id == update.Id || _now() - update.Date > MaxAge || Versions.Length == 0)
                return;
            var call = new TelegramCall(PeerId.User(update.AdminId), false) { Stage = CallStage.Incoming, Id = update.Id, AccessHash = update.AccessHash, PromisedHash = update.GAHash };
            if (_current != null)
            {
                Discard(call, CallEnd.Busy, 0);
                return;
            }
            _current = call;
            _api.Run(() => _api.CallAsync(new PhoneReceivedCall { Peer = call.Input }));
            Limit(call, CallStage.Incoming, RingSeconds, CallEnd.Missed);
            Raise(call);
        }

        private void Apply(TelegramCall call, PhonePhoneCall answer)
        {
            lock (_sync)
            {
                _api.Closed.ThrowIfCancellationRequested();
                _handler.MergePeers(answer.Users, new ChatBase[0]);
                if (_current == call)
                    Handle(call, answer.PhoneCall);
                else if (call.Id == 0)
                {
                    // Трубку повесили, пока сервер отвечал: номера ещё не было, и сообщить об отбое было нельзя.
                    var waiting = answer.PhoneCall as PhoneCallWaiting;
                    if (waiting != null)
                        Discard(new TelegramCall(call.Peer, true) { Id = waiting.Id, AccessHash = waiting.AccessHash }, CallEnd.Missed, 0);
                }
            }
        }

        private static long IdOf(PhoneCallBase call)
        {
            return (call as PhoneCallWaiting)?.Id ?? (call as PhoneCallAccepted)?.Id ?? (call as PhoneCall)?.Id ?? (call as PhoneCallDiscarded)?.Id ?? (call as PhoneCallEmpty)?.Id ?? 0;
        }

        private void Handle(TelegramCall call, PhoneCallBase update)
        {
            var waiting = update as PhoneCallWaiting;
            var accepted = update as PhoneCallAccepted;
            var ready = update as PhoneCall;
            var discarded = update as PhoneCallDiscarded;
            if (waiting != null)
            {
                Remember(call, waiting.Id, waiting.AccessHash);
                if (waiting.ReceiveDate == null || call.Stage != CallStage.Requesting)
                    return;
                call.Stage = CallStage.Ringing;
                Limit(call, CallStage.Ringing, RingSeconds, CallEnd.Missed);
                Raise(call);
            }
            else if (accepted != null && call.IsOutgoing && (call.Stage == CallStage.Requesting || call.Stage == CallStage.Ringing) && call.OwnPublic != null)
            {
                Remember(call, accepted.Id, accepted.AccessHash);
                call.Stage = CallStage.Exchanging;
                Limit(call, CallStage.Exchanging, ExchangeSeconds, CallEnd.Disconnected);
                Raise(call);
                RunOrFinish(call, () => ConfirmAsync(call, accepted.GB));
            }
            else if (ready != null && call.Stage == CallStage.Exchanging && call.Connections == null)
            {
                call.Connections = ready.Connections;
                call.IsDirectAllowed = ready.P2pAllowed;
                RunOrFinish(call, () => CompleteAsync(call, ready));
            }
            else if (discarded != null)
            {
                Finish(call, ReasonOf(discarded.Reason), false);
            }
            else if (update is PhoneCallEmpty)
            {
                Finish(call, CallEnd.Disconnected, false);
            }
        }

        private static void Remember(TelegramCall call, long id, long accessHash)
        {
            call.Id = id;
            call.AccessHash = accessHash;
        }

        private static CallEnd ReasonOf(PhoneCallDiscardReasonBase reason)
        {
            return reason is PhoneCallDiscardReasonBusy ? CallEnd.Busy : reason is PhoneCallDiscardReasonMissed ? CallEnd.Missed
                : reason is PhoneCallDiscardReasonDisconnect ? CallEnd.Disconnected : CallEnd.HungUp;
        }

        #endregion

        #region Ключ

        /// <summary>Готовит своё секретное число. Проверки сервера обязательны.</summary>
        private async Task PrepareAsync(TelegramCall call)
        {
            var answer = await _api.CallAsync(new MessagesGetDhConfig { Version = _group?.Version ?? 0, RandomLength = PublicSize }).ConfigureAwait(false);
            var config = answer as MessagesDhConfig;
            var random = config?.Random ?? ((MessagesDhConfigNotModified)answer).Random;
            await Task.Run(() =>
            {
                if (config != null)
                {
                    var p = Bytes.ToBigInteger(config.P);
                    DhParameters.CheckGroup(p, config.G, _crypto);
                    _group = new Group { Version = config.Version, Prime = p, Generator = config.G };
                }
                var group = _group;
                BigInteger secret, open;
                do
                {
                    var bytes = _crypto.RandomBytes(PublicSize);
                    // Случайность сервера подмешивается к своей: хуже от неё не станет.
                    for (var i = 0; i < bytes.Length && i < random.Length; i++)
                        bytes[i] ^= random[i];
                    secret = Bytes.ToBigInteger(bytes);
                    open = BigInteger.ModPow(new BigInteger(group.Generator), secret, group.Prime);
                }
                while (!DhParameters.IsPublicValue(open, group.Prime));
                lock (_sync)
                {
                    call.Secret = secret;
                    call.Prime = group.Prime;
                    call.OwnPublic = Bytes.FromBigInteger(open, PublicSize);
                }
            }).ConfigureAwait(false);
        }

        // Звонящий узнал число собеседника: ключ готов, осталось показать своё.
        private async Task ConfirmAsync(TelegramCall call, byte[] theirs)
        {
            await MakeKeyAsync(call, theirs).ConfigureAwait(false);
            var answer = await _api.CallAsync(new PhoneConfirmCall
            {
                Peer = call.Input, GA = call.OwnPublic, KeyFingerprint = FingerprintOf(call.Key), Protocol = Protocol,
            }).ConfigureAwait(false);
            Apply(call, answer);
        }

        private async Task CompleteAsync(TelegramCall call, PhoneCall ready)
        {
            if (!call.IsOutgoing)
            {
                MtpSecurityException.Check(_crypto.Sha256(ready.GAOrB).SequenceEqual(call.PromisedHash), "Звонящий прислал не то число, которое обещал");
                await MakeKeyAsync(call, ready.GAOrB).ConfigureAwait(false);
            }
            MtpSecurityException.Check(ready.KeyFingerprint == FingerprintOf(call.Key), "Ключи собеседников не совпали");
            lock (_sync)
            {
                if (_current != call || call.Stage != CallStage.Exchanging)
                    return;
                call.Emoji = CallEmoji.Of(_crypto.Sha256(call.Key, call.IsOutgoing ? call.OwnPublic : ready.GAOrB));
                call.Stage = CallStage.Active;
                Raise(call);
            }
        }

        private Task MakeKeyAsync(TelegramCall call, byte[] theirs)
        {
            return Task.Run(() =>
            {
                var value = Bytes.ToBigInteger(theirs);
                DhParameters.CheckPublicValue(value, call.Prime);
                call.Key = Bytes.FromBigInteger(BigInteger.ModPow(value, call.Secret, call.Prime), PublicSize);
                call.Secret = BigInteger.Zero;
            });
        }

        private long FingerprintOf(byte[] key)
        {
            return BitConverter.ToInt64(_crypto.Sha1(key), 12);
        }

        #endregion

        private void Finish(TelegramCall call, CallEnd end, bool isOurs, int seconds = 0)
        {
            lock (_sync)
            {
                if (call.Stage == CallStage.Ended)
                    return;
                if (isOurs && call.Id != 0)
                    Discard(call, end, seconds);
                call.Stage = CallStage.Ended;
                call.End = end;
                call.Key = null;
                call.Secret = BigInteger.Zero;
                if (_current == call)
                    _current = null;
                Raise(call);
            }
        }

        private void Discard(TelegramCall call, CallEnd end, int seconds)
        {
            var reason = end == CallEnd.Busy ? new PhoneCallDiscardReasonBusy() : end == CallEnd.Missed ? new PhoneCallDiscardReasonMissed()
                : end == CallEnd.Disconnected ? (PhoneCallDiscardReasonBase)new PhoneCallDiscardReasonDisconnect() : new PhoneCallDiscardReasonHangup();
            _api.Run(async () =>
            {
                var answer = await _api.CallAsync(new PhoneDiscardCall { Peer = call.Input, Duration = seconds, Reason = reason }).ConfigureAwait(false);
                lock (_sync)
                {
                    _api.Closed.ThrowIfCancellationRequested();
                    Accepted?.Invoke(answer);
                }
            });
        }

        /// <summary>В ответе на отбой приходит запись о звонке для переписки. Вызывается под общей блокировкой.</summary>
        internal event Action<UpdatesBase> Accepted;

        private void RunOrFinish(TelegramCall call, Func<Task> action)
        {
            _api.Run(async () =>
            {
                try
                {
                    await action().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    Finish(call, CallEnd.Disconnected, true);
                    throw;
                }
            });
        }

        // Вечно ждать собеседника незачем.
        private void Limit(TelegramCall call, CallStage stage, int seconds, CallEnd end)
        {
            _api.Run(async () =>
            {
                await Task.Delay(_timings.Seconds(seconds), _api.Closed).ConfigureAwait(false);
                if (call.Stage == stage)
                    Finish(call, end, true);
            });
        }

        private void Raise(TelegramCall call)
        {
            _events.RaiseCall(call, call.Stage);
        }

        private sealed class Group
        {
            public int Version;
            public BigInteger Prime;
            public int Generator;
        }
    }
}
