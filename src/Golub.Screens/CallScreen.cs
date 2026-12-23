using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Golub.Calls;
using Golub.Client;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>Микрофон, динамик и сеть телефона.</summary>
    public interface ICallDevice
    {
        IUdpSocket OpenSocket();

        /// <summary>Включает микрофон и динамик: звук берётся из разговора и отдаётся в него.</summary>
        /// <param name="failed">Звук прервался посреди разговора. Вызывается в любом потоке.</param>
        /// <returns>То, что при освобождении всё выключит.</returns>
        /// <exception cref="Exception">Микрофон или динамик недоступен.</exception>
        Task<IDisposable> StartAudioAsync(CallSession session, Action<Exception> failed);

        /// <summary>Громкая связь; иначе звук идёт в трубку.</summary>
        void SetSpeaker(bool isOn);
    }

    /// <summary>Телефонный разговор: от вызова до отбоя.</summary>
    public sealed class CallScreen : Screen
    {
        private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(500);

        private readonly TelegramClient _client;
        private readonly ICallDevice _device;
        private readonly List<byte[]> _signals = new List<byte[]>(); // пришли раньше, чем мы готовы соединяться
        private TelegramCall _call;
        private CallStage _stage;
        private CallSession _session;
        private IDisposable _audio;
        private DateTime? _connectedAt;
        private TimeSpan _talked;
        private string _status;
        private string _quality;
        private string _error;
        private string _emoji;
        private bool _isMuted;
        private bool _isSpeaker;
        private bool _isEnded;
        private bool _canAnswer;

        /// <param name="incoming">Входящий вызов; null — звоним сами.</param>
        public CallScreen(TelegramClient client, ICallDevice device, PeerId peer, TelegramCall incoming = null)
        {
            _client = client;
            _device = device;
            _call = incoming;
            _stage = incoming?.Stage ?? CallStage.Requesting;
            Header = PeerRow.Of(client, peer);
            Photo = PeerRow.PhotoOf(client, peer, true);
            client.Events.CallChanged += OnCall;
            client.Events.CallSignal += OnSignal;
            Refresh();
            Watch();
        }

        public PeerRow Header { get; }
        public RemoteFile Photo { get; }

        /// <summary>Что происходит: «звоним…», «0:15», «звонок завершён».</summary>
        public string Status
        {
            get { return _status; }
            private set { Set(ref _status, value); }
        }

        /// <summary>Четыре картинки для сверки или null.</summary>
        public string Emoji
        {
            get { return _emoji; }
            private set { Set(ref _emoji, value); }
        }

        /// <summary>Каким путём идёт звук и много ли теряется.</summary>
        public string Quality
        {
            get { return _quality; }
            private set { Set(ref _quality, value); }
        }

        public string Error
        {
            get { return _error; }
            private set { Set(ref _error, value); }
        }

        /// <summary>Звонят нам, и трубку ещё не сняли.</summary>
        public bool CanAnswer
        {
            get { return _canAnswer; }
            private set { Set(ref _canAnswer, value); }
        }

        /// <summary>У собеседника звонит: пора играть гудки.</summary>
        public bool IsWaiting
        {
            get { return _stage == CallStage.Ringing; }
        }

        /// <summary>Разговор закончен: экран можно закрывать.</summary>
        public bool IsEnded
        {
            get { return _isEnded; }
            private set { Set(ref _isEnded, value); }
        }

        public bool IsMuted
        {
            get { return _isMuted; }
            private set { Set(ref _isMuted, value); }
        }

        public bool IsSpeaker
        {
            get { return _isSpeaker; }
            private set { Set(ref _isSpeaker, value); }
        }

        #region Действия

        /// <summary>Звонит. Для входящего вызова не нужно.</summary>
        public Task StartAsync()
        {
            return TryAsync(async () => _call = await _client.Calls.StartAsync(Header.Id));
        }

        public Task AnswerAsync()
        {
            return TryAsync(() => _client.Calls.AcceptAsync(_call));
        }

        public void HangUp()
        {
            var call = _call ?? _client.Calls.Current;
            if (call != null && !IsEnded)
                _client.Calls.HangUp(call, (int)_talked.TotalSeconds);
        }

        public void ToggleMuted()
        {
            IsMuted = !IsMuted;
            if (_session != null)
                _session.IsMuted = IsMuted;
        }

        public void ToggleSpeaker()
        {
            try
            {
                _device.SetSpeaker(!IsSpeaker);
                IsSpeaker = !IsSpeaker;
            }
            catch (Exception)
            {
                Error = Texts.NoSpeakerChoice;
            }
        }

        private async Task TryAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (OperationCanceledException)
            {
                // Вышли из аккаунта.
            }
            catch (Exception e)
            {
                Error = Texts.Explain(e);
                if (_call == null)
                    End(CallEnd.Disconnected); // до самого вызова дело не дошло
            }
        }

        #endregion

        protected override void OnClosed()
        {
            _client.Events.CallChanged -= OnCall;
            _client.Events.CallSignal -= OnSignal;
            if (_client.IsLoggedIn)
                HangUp();
            Release();
        }

        private void Release()
        {
            _audio?.Dispose();
            _session?.Dispose();
            _audio = null;
            _session = null;
        }

        private void OnCall(TelegramCall call, CallStage stage)
        {
            OnUi(() =>
            {
                if (IsEnded || call.Peer != Header.Id || _call != null && _call != call)
                    return;
                _call = call;
                _stage = stage;
                if (stage == CallStage.Active)
                    Connect();
                else if (stage == CallStage.Ended)
                    End(call.End);
                Refresh();
            });
        }

        private void OnSignal(TelegramCall call, byte[] packet)
        {
            OnUi(() =>
            {
                if (_call != null && _call != call)
                    return;
                if (_session != null)
                    _session.ReceiveSignal(packet);
                else if (!IsEnded)
                    _signals.Add(packet);
            });
        }

        private async void Connect()
        {
            var call = _call;
            if (_session != null || call.Key == null)
                return;
            Emoji = string.Join(" ", call.Emoji);
            var session = _session = new CallSession(OptionsOf(call), _device.OpenSocket(), packet => _client.Calls.SendSignal(call, packet)) { IsMutedAtStart = IsMuted };
            session.StateChanged += state => OnUi(() => OnState(session, state));
            session.RemoteMuted += isMuted => OnUi(Refresh);
            session.Start();
            foreach (var packet in _signals)
                session.ReceiveSignal(packet);
            _signals.Clear();
            try
            {
                var audio = await _device.StartAudioAsync(session, e => OnUi(() => Error = Texts.CallAudioLost + "\n" + e.Message));
                if (_session == session)
                    _audio = audio;
                else
                    audio.Dispose(); // пока микрофон включался, трубку повесили
            }
            catch (Exception e)
            {
                Error = Texts.NoCallAudio + "\n" + e.Message;
            }
        }

        /// <summary>Переводит ответ сервера на язык библиотеки звонков.</summary>
        internal static CallOptions OptionsOf(TelegramCall call)
        {
            // Номер посредника — его место среди всех по порядку идентификаторов: так считают и другие приложения.
            var relays = call.Connections.OfType<PhoneConnection>().ToList();
            var ids = relays.Select(relay => relay.Id).Distinct().OrderBy(id => id).ToList();
            return new CallOptions
            {
                Key = call.Key,
                IsOutgoing = call.IsOutgoing,
                IsDirectAllowed = call.IsDirectAllowed,
                Reflectors = relays.Where(relay => !relay.Tcp && relay.PeerTag.Length == 16 && UdpAddress.IsIp(relay.Ip))
                    .Select(relay => new Reflector(ids.IndexOf(relay.Id) + 1, new UdpAddress(relay.Ip, relay.Port), relay.PeerTag)).ToArray(),
                StunServers = call.Connections.OfType<PhoneConnectionWebrtc>().Where(server => server.Stun && UdpAddress.IsIp(server.Ip))
                    .Select(server => new UdpAddress(server.Ip, server.Port)).ToArray(),
            };
        }

        private void OnState(CallSession session, CallState state)
        {
            if (session != _session)
                return;
            if (state == CallState.Connected && _connectedAt == null)
                _connectedAt = DateTime.UtcNow;
            if (state == CallState.Failed)
            {
                Error = Texts.CallFailed + (session.Error == null ? "" : "\n" + session.Error.Message);
                _client.Calls.HangUp(_call, (int)_talked.TotalSeconds, true);
            }
            Refresh();
        }

        private void End(CallEnd end)
        {
            if (IsEnded)
                return;
            _stage = CallStage.Ended;
            Release();
            _signals.Clear();
            Status = Texts.Describe(end, _call?.IsOutgoing != false, _connectedAt != null) + (_connectedAt == null ? "" : ", " + Texts.Length(_talked.TotalSeconds));
            CanAnswer = false;
            IsEnded = true;
        }

        private async void Watch()
        {
            while (!IsEnded)
            {
                await Task.Delay(Tick);
                if (IsEnded)
                    return;
                if (_connectedAt != null)
                    _talked = DateTime.UtcNow - _connectedAt.Value;
                Quality = _session?.Quality;
                Refresh();
            }
        }

        private void Refresh()
        {
            if (IsEnded)
                return;
            CanAnswer = _stage == CallStage.Incoming;
            var state = _session?.State ?? CallState.Connecting;
            Status = _stage != CallStage.Active ? Texts.Name(_stage)
                : state == CallState.Connected ? Texts.Length(_talked.TotalSeconds) + (_session.IsRemoteMuted ? Texts.RemoteMuted : "")
                : state == CallState.Lost ? Texts.CallLost : Texts.CallConnecting;
        }
    }
}
