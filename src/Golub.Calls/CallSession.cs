using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Security;

namespace Golub.Calls
{
    public enum CallState
    {
        /// <summary>Телефоны ищут друг друга и договариваются о ключах.</summary>
        Connecting,
        Connected,

        /// <summary>Связь пропала, но может вернуться.</summary>
        Lost,
        Failed,
    }

    /// <summary>Всё, что нужно, чтобы соединиться: ключ и адреса, которые дал Telegram.</summary>
    public sealed class CallOptions
    {
        /// <summary>Общий ключ, 256 байт.</summary>
        public byte[] Key { get; set; }

        /// <summary>Звоним мы.</summary>
        public bool IsOutgoing { get; set; }

        /// <summary>false — только через посредников: собеседник не узнает наш адрес.</summary>
        public bool IsDirectAllowed { get; set; }

        public Reflector[] Reflectors { get; set; } = new Reflector[0];

        /// <summary>Серверы, которые подсказывают свой внешний адрес.</summary>
        public UdpAddress[] StunServers { get; set; } = new UdpAddress[0];
    }

    /// <summary>
    /// Разговор: соединяется с телефоном собеседника и передаёт звук. Понимает официальные приложения: версии 8.0.0 и 9.0.0 их
    /// библиотеки звонков, то есть WebRTC со своим служебным каналом.
    /// </summary>
    public sealed class CallSession : IDisposable
    {
        /// <summary>Что назвать серверу: по этому списку он подбирает общий язык с собеседником.</summary>
        public static readonly string[] Versions = { "9.0.0", "8.0.0" };

        private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(50);
        private static readonly TimeSpan MaxConnecting = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan MaxLost = TimeSpan.FromSeconds(30);

        private readonly object _lock = new object();
        private readonly object _sending = new object();
        private readonly CallOptions _options;
        private readonly IUdpSocket _socket;
        private readonly Action<byte[]> _signal;
        private readonly SecureRandom _random = new SecureRandom();
        private readonly CancellationTokenSource _closing = new CancellationTokenSource();
        private readonly SignalingChannel _signaling;
        private readonly IceAgent _ice;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly uint _source;
        private readonly uint _exchange;
        private readonly VoiceSender _sender;
        private readonly CandidatesMessage _found = new CandidatesMessage();
        private readonly Queue<byte[]> _outbox = new Queue<byte[]>();
        private bool _isPosting;
        private List<CallMessage> _early = new List<CallMessage>(); // пришли раньше, чем был готов сертификат
        private Certificate _certificate;
        private DtlsChannel _dtls;
        private VoiceReceiver _receiver;
        private uint _remoteSource;
        private int _remoteType;
        private int _payloadType;
        private bool _isClientWaiting;
        private bool _isSetupSent;
        private bool _isOffered;
        private bool _isMuted;
        private TimeSpan _mutedAt;
        private TimeSpan _changedAt;
        private Resampler _capture;
        private int _captureRate;
        private Resampler _playback;
        private int _playbackRate;
        private short[] _playing = new short[0];
        private short[] _rest = new short[0];

        /// <param name="signal">Передаёт пакет собеседнику через сервер Telegram.</param>
        public CallSession(CallOptions options, IUdpSocket socket, Action<byte[]> signal)
        {
            _options = options;
            _socket = socket;
            _signal = signal;
            _signaling = new SignalingChannel(options.Key, options.IsOutgoing);
            _ice = new IceAgent(socket, _random, options.IsOutgoing, options.IsDirectAllowed, options.Reflectors, options.StunServers);
            _source = (uint)_random.Next(1, int.MaxValue);
            _exchange = (uint)_random.Next(1, int.MaxValue);
            _sender = new VoiceSender(_source, _random.Next(0x8000), (uint)_random.Next());
            _ice.Found += line =>
            {
                lock (_lock)
                    _found.Lines.Add(line);
            };
            _ice.Received += OnPacket;
        }

        public CallState State { get; private set; }

        /// <summary>Почему не вышло; null — просто не дождались связи.</summary>
        public Exception Error { get; private set; }

        /// <summary>Собеседник выключил микрофон.</summary>
        public bool IsRemoteMuted { get; private set; }

        /// <summary>Сменилось состояние. Вызывается в фоновом потоке.</summary>
        public event Action<CallState> StateChanged;

        public event Action<bool> RemoteMuted;

        /// <summary>Как идёт звонок и хороша ли связь.</summary>
        public string Quality
        {
            get
            {
                lock (_lock)
                    return (_ice.Route ?? "—") + (_receiver == null ? "" : ", запас " + (int)_receiver.Delay + " мс, потеряно " + _receiver.Lost + " из " + (_receiver.Lost + _receiver.Received));
            }
        }

        public bool IsMuted
        {
            get { return _isMuted; }
            set
            {
                lock (_sending)
                {
                    if (_isMuted == value)
                        return;
                    _isMuted = value;
                    if (value)
                        _mutedAt = _clock.Elapsed;
                    else
                        _sender.Skip(_clock.Elapsed - _mutedAt);
                }
                lock (_lock)
                    Signal(new StateMessage { IsMuted = value });
                Post();
            }
        }

        /// <summary>Микрофон выключили ещё до соединения. Собеседник узнает об этом, когда услышит наше предложение.</summary>
        public bool IsMutedAtStart
        {
            set { _isMuted = value; }
        }

        public void Start()
        {
            Task.Run(RunAsync);
        }

        private async Task RunAsync()
        {
            try
            {
                // На телефоне создание ключа занимает заметное время, поэтому не в конструкторе.
                var certificate = Certificate.Create(_random);
                lock (_lock)
                {
                    _certificate = certificate;
                    if (_options.IsOutgoing)
                    {
                        SendSetup();
                        SendOffer();
                    }
                    foreach (var message in _early)
                        Handle(message);
                    _early = null;
                }
                Post();
                while (!_closing.IsCancellationRequested)
                {
                    _ice.Tick(DateTime.UtcNow);
                    lock (_lock)
                    {
                        if (_isSetupSent && _found.Lines.Count > 0)
                        {
                            Signal(_found);
                            _found.Lines.Clear();
                        }
                        Flush();
                    }
                    Post();
                    Update();
                    await Task.Delay(Tick, _closing.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Разговор закончен.
            }
            catch (Exception e)
            {
                Error = e;
                Change(CallState.Failed);
            }
        }

        private void Update()
        {
            if (_isClientWaiting && _ice.IsConnected)
            {
                // Раньше начинать незачем: пакеты уходили бы в никуда, а повторяют их не скоро.
                _isClientWaiting = false;
                _dtls.Start(true);
            }
            var isWorking = _ice.IsConnected && _dtls?.Outgoing != null;
            var waited = _clock.Elapsed - _changedAt;
            if (isWorking)
                Change(CallState.Connected);
            else if (State == CallState.Connected)
                Change(CallState.Lost);
            else if (waited > (State == CallState.Lost ? MaxLost : MaxConnecting))
                Change(CallState.Failed);
        }

        private void Change(CallState state)
        {
            if (State == state || State == CallState.Failed)
                return;
            State = state;
            _changedAt = _clock.Elapsed;
            StateChanged?.Invoke(state);
        }

        public void Dispose()
        {
            _closing.Cancel();
            lock (_lock)
                _dtls?.Dispose();
            _ice.Dispose();
            _socket.Dispose();
        }

        #region Служебный канал

        /// <summary>Пришёл пакет собеседника через сервер Telegram.</summary>
        public void ReceiveSignal(byte[] packet)
        {
            lock (_lock)
            {
                foreach (var data in _signaling.Receive(packet))
                {
                    var message = CallMessage.Read(data);
                    if (message == null)
                        continue;
                    if (_early != null)
                        _early.Add(message);
                    else
                        Handle(message);
                }
                Flush(); // подтверждаем сразу, иначе собеседник повторит
            }
            Post();
        }

        private void Handle(CallMessage message)
        {
            var setup = message as SetupMessage;
            var channels = message as ChannelsMessage;
            var candidates = message as CandidatesMessage;
            var state = message as StateMessage;
            if (setup != null)
            {
                _ice.SetRemote(setup.Name, setup.Password);
                if (!_isSetupSent)
                    SendSetup();
                if (_dtls == null)
                    StartDtls(setup);
            }
            else if (channels != null)
            {
                Negotiate(channels);
            }
            else if (candidates != null)
            {
                foreach (var line in candidates.Lines)
                    _ice.Add(line);
            }
            else if (state != null && IsRemoteMuted != state.IsMuted)
            {
                IsRemoteMuted = state.IsMuted;
                Task.Run(() => RemoteMuted?.Invoke(IsRemoteMuted));
            }
        }

        private void StartDtls(SetupMessage setup)
        {
            _dtls = new DtlsChannel(_ice.Send, _certificate, setup.Fingerprint, _random);
            _dtls.Failed += error =>
            {
                Error = error;
                Change(CallState.Failed);
            };
            _isClientWaiting = setup.Role == "passive" || setup.Role != "active" && _options.IsOutgoing;
            if (!_isClientWaiting)
                _dtls.Start(false);
        }

        private void SendSetup()
        {
            _isSetupSent = true;
            Signal(new SetupMessage { Name = _ice.Name, Password = _ice.Password, Fingerprint = _certificate.Fingerprint, Role = _options.IsOutgoing ? "actpass" : "passive" });
        }

        private void SendOffer()
        {
            _isOffered = true;
            Signal(ChannelsMessage.Offer(_exchange, _source));
            if (_isMuted)
                Signal(new StateMessage { IsMuted = true });
        }

        private void Negotiate(ChannelsMessage channels)
        {
            if (channels.Exchange == _exchange)
            {
                // Ответ на наше предложение: можно говорить.
                _payloadType = channels.Channels.Where(channel => channel.Source == _source).Select(channel => channel.Opus).FirstOrDefault();
                return;
            }
            var answer = channels.Answer();
            Signal(answer);
            var voice = answer.Channels.FirstOrDefault();
            if (voice != null && voice.Source != _remoteSource)
            {
                _remoteSource = voice.Source;
                _remoteType = voice.Opus;
                _receiver = new VoiceReceiver();
            }
            if (!_isOffered)
                SendOffer();
        }

        private void Signal(CallMessage message)
        {
            _outbox.Enqueue(_signaling.Send(message.ToBytes(), DateTime.UtcNow));
        }

        private void Flush()
        {
            var packet = _signaling.HasPending ? _signaling.Flush(DateTime.UtcNow) : null;
            if (packet != null)
                _outbox.Enqueue(packet);
        }

        // Чужой код под своим замком не вызываем: он может ждать замка, который держит другой поток. Порядок пакетов сохраняется.
        private void Post()
        {
            lock (_lock)
            {
                if (_isPosting)
                    return; // их отправит тот, кто уже начал
                _isPosting = true;
            }
            while (true)
            {
                byte[] packet;
                lock (_lock)
                {
                    if (_outbox.Count == 0)
                    {
                        _isPosting = false;
                        return;
                    }
                    packet = _outbox.Dequeue();
                }
                _signal(packet);
            }
        }

        #endregion

        #region Звук

        /// <summary>Записан звук с микрофона, один канал.</summary>
        public void Capture(short[] samples, int count, int rate)
        {
            lock (_sending)
            {
                var srtp = _dtls?.Outgoing;
                if (_isMuted || srtp == null || _payloadType == 0 || !_ice.IsConnected)
                    return;
                if (_captureRate != rate)
                {
                    _captureRate = rate;
                    _capture = new Resampler(rate, VoiceSender.Rate);
                }
                _sender.Add(_capture.Convert(samples, count), _payloadType, packet => _ice.Send(srtp.Protect(packet)));
            }
        }

        /// <summary>Наполняет буфер для динамика, один канал. Если звука нет, наполняет тишиной.</summary>
        public void Play(short[] buffer, int count, int rate)
        {
            lock (_lock)
            {
                if (_receiver == null)
                {
                    Array.Clear(buffer, 0, count);
                    return;
                }
                if (rate == VoiceReceiver.Rate)
                {
                    _receiver.Play(buffer, count);
                    return;
                }
                if (_playbackRate != rate)
                {
                    _playbackRate = rate;
                    _playback = new Resampler(VoiceReceiver.Rate, rate);
                    _rest = new short[0];
                }
                // Из 48 кГц кусок получается не точно нужной длины: остаток ждёт следующего раза.
                var filled = Math.Min(count, _rest.Length);
                Array.Copy(_rest, buffer, filled);
                _rest = _rest.Skip(filled).ToArray();
                while (filled < count)
                {
                    var wanted = VoiceReceiver.Rate / 100;
                    if (_playing.Length != wanted)
                        _playing = new short[wanted];
                    _receiver.Play(_playing, wanted);
                    var part = _playback.Convert(_playing, wanted);
                    var fits = Math.Min(count - filled, part.Length);
                    Array.Copy(part, 0, buffer, filled, fits);
                    filled += fits;
                    if (fits < part.Length)
                        _rest = part.Skip(fits).ToArray();
                }
            }
        }

        private void OnPacket(byte[] packet)
        {
            if (packet.Length < 2)
                return;
            if (packet[0] >= 20 && packet[0] < 64)
            {
                DtlsChannel dtls;
                lock (_lock)
                    dtls = _dtls;
                dtls?.Receive(packet);
                return;
            }
            var type = packet[1] & 127;
            if (packet[0] >> 6 != 2 || type >= 64 && type < 96)
                return; // это отчёты RTCP: без них можно обойтись
            lock (_lock)
            {
                var plain = _dtls?.Incoming?.Unprotect(packet);
                if (plain == null || _receiver == null || type != _remoteType || Bits.Read32(plain, 8) != _remoteSource)
                    return;
                var from = Srtp.HeaderSize(plain, plain.Length);
                var length = plain.Length - from - ((plain[0] & 32) != 0 ? plain[plain.Length - 1] : 0);
                if (length > 0)
                    _receiver.Put(Bits.Read16(plain, 2), Bits.Read32(plain, 4), Bits.Slice(plain, from, length), _clock.Elapsed.TotalMilliseconds);
            }
        }

        #endregion
    }
}
