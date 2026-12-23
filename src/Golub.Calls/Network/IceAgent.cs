using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Org.BouncyCastle.Security;

namespace Golub.Calls
{
    /// <summary>
    /// Ищет путь между двумя телефонами (ICE, RFC 8445): в одной сети, напрямую через интернет или через посредника Telegram.
    /// Пробует все сразу, выбирает лучший и следит, что он ещё работает.
    /// </summary>
    internal sealed class IceAgent : IDisposable
    {
        private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        private const int NameLength = 4;
        private const int PasswordLength = 24;
        private const int MaxPairs = 60;
        private const int MaxStunTries = 6;

        // Доли приоритета по RFC: своя сеть лучше внешнего адреса, а посредник — на крайний случай.
        private const int HostPreference = 126;
        private const int PeerPreference = 110;
        private const int MappedPreference = 100;
        private const int RelayPreference = 2;

        private static readonly TimeSpan FastCheck = TimeSpan.FromMilliseconds(200);
        private static readonly TimeSpan SlowCheck = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan HelloRetry = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan HelloInterval = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan Silence = TimeSpan.FromSeconds(6);

        private readonly object _lock = new object();
        private readonly SecureRandom _random;
        private readonly IUdpSocket _socket;
        private readonly bool _isOutgoing;
        private readonly bool _isDirectAllowed;
        private readonly Reflector[] _reflectors;
        private readonly UdpAddress[] _stunServers;
        private readonly byte[] _tieBreaker = new byte[8];
        private readonly List<Pair> _pairs = new List<Pair>();
        private readonly List<string> _remoteLines = new List<string>();
        private readonly Dictionary<string, UdpAddress> _stunAsked = new Dictionary<string, UdpAddress>();
        private readonly HashSet<string> _announced = new HashSet<string>();
        private readonly HashSet<UdpAddress> _mapped = new HashSet<UdpAddress>(); // свои внешние адреса
        private string _remoteName;
        private string _remotePassword;
        private Pair _selected;
        private DateTime _stunAt;
        private int _stunTries;
        private bool _isClosed;

        /// <param name="isOutgoing">Звоним мы: тогда путь выбираем тоже мы.</param>
        /// <param name="isDirectAllowed">false — только через посредников: собеседник не узнает наш адрес.</param>
        public IceAgent(IUdpSocket socket, SecureRandom random, bool isOutgoing, bool isDirectAllowed, Reflector[] reflectors, UdpAddress[] stunServers)
        {
            _socket = socket;
            _random = random;
            _isOutgoing = isOutgoing;
            _isDirectAllowed = isDirectAllowed;
            _reflectors = reflectors;
            _stunServers = stunServers;
            random.NextBytes(_tieBreaker);
            Name = RandomText(NameLength);
            Password = RandomText(PasswordLength);
            foreach (var reflector in reflectors)
                reflector.OwnTag = (uint)random.Next(1, int.MaxValue);
            socket.Received += OnReceived;
        }

        public string Name { get; }
        public string Password { get; }

        /// <summary>Есть работающий путь.</summary>
        public bool IsConnected { get; private set; }

        /// <summary>Как идёт звонок: напрямую или через посредника. Для сведений о связи.</summary>
        public string Route
        {
            get
            {
                lock (_lock)
                    return _selected?.ToString();
            }
        }

        /// <summary>Нашёлся свой адрес: о нём нужно сообщить собеседнику.</summary>
        public event Action<string> Found;

        /// <summary>Пришёл пакет, который к поиску пути не относится.</summary>
        public event Action<byte[]> Received;

        /// <summary>Собеседник сообщил свои имя и пароль. До этого проверять нечего.</summary>
        public void SetRemote(string name, string password)
        {
            lock (_lock)
            {
                _remoteName = name;
                _remotePassword = password;
            }
        }

        /// <param name="line">Адрес собеседника, как его пишут в SDP.</param>
        public void Add(string line)
        {
            lock (_lock)
                if (!_remoteLines.Contains(line))
                {
                    _remoteLines.Add(line);
                    AddPair(line);
                }
        }

        public void Send(byte[] data)
        {
            lock (_lock)
                if (!_isClosed && _selected != null)
                    Send(_selected, data);
        }

        /// <summary>Делает всё, чему пришло время. Нужно вызывать примерно десять раз в секунду.</summary>
        public void Tick(DateTime now)
        {
            var found = new List<string>();
            lock (_lock)
            {
                if (_isClosed)
                    return;
                Announce(now, found);
                if (_remotePassword != null)
                    foreach (var pair in _pairs.ToList())
                        Check(pair, now);
                Select(now);
            }
            foreach (var line in found)
                Found?.Invoke(line);
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _isClosed = true;
                IsConnected = false;
            }
            _socket.Received -= OnReceived;
        }

        #region Свои адреса

        private void Announce(DateTime now, List<string> found)
        {
            foreach (var reflector in _reflectors)
            {
                if (now - reflector.HelloAt >= (reflector.IsReady ? HelloInterval : HelloRetry))
                {
                    reflector.HelloAt = now;
                    _socket.Send(reflector.Address, reflector.Hello());
                }
                if (reflector.IsReady)
                    Announce(found, "relay", RelayPreference, reflector.HostName, reflector.Address.Port, new UdpAddress("0.0.0.0", 0));
            }
            if (!_isDirectAllowed)
                return;
            foreach (var ip in _socket.LocalIps)
                Announce(found, "host", HostPreference, ip, _socket.LocalPort, null);
            foreach (var address in _mapped)
                Announce(found, "srflx", MappedPreference, address.Ip, address.Port, new UdpAddress("0.0.0.0", 0));
            if (_stunTries < MaxStunTries && _mapped.Count == 0 && now - _stunAt >= SlowCheck)
            {
                _stunAt = now;
                _stunTries++;
                foreach (var server in _stunServers)
                {
                    var request = new StunMessage(StunMessage.Request, NewTransaction());
                    _stunAsked[Convert.ToBase64String(request.Transaction)] = server;
                    _socket.Send(server, request.ToBytes(null));
                }
            }
        }

        private void Announce(List<string> found, string type, int preference, string host, int port, UdpAddress related)
        {
            if (!_announced.Add(type + " " + host + " " + port))
                return;
            var line = "candidate:" + (_announced.Count + 1000) + " 1 udp " + PriorityOf(preference) + " " + host + " " + port + " typ " + type
                + (related == null ? "" : " raddr " + related.Ip + " rport " + related.Port) + " generation 0 ufrag " + Name + " network-id 1";
            found.Add(line);
        }

        private long PriorityOf(int preference)
        {
            return ((long)preference << 24) + ((65535L - Math.Min(65535, _announced.Count)) << 8) + 255;
        }

        #endregion

        #region Проверка путей

        private void AddPair(string line)
        {
            var parts = (line.StartsWith("a=", StringComparison.Ordinal) ? line.Substring(2) : line).Split(' ');
            int port;
            if (parts.Length < 8 || !string.Equals(parts[2], "udp", StringComparison.OrdinalIgnoreCase) || !int.TryParse(parts[5], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535)
                return;
            foreach (var reflector in _reflectors)
            {
                var tag = reflector.TagOf(parts[4], port);
                if (tag != 0)
                    FindPair(reflector, null, tag, true);
            }
            if (_isDirectAllowed && UdpAddress.IsIp(parts[4]))
                FindPair(null, new UdpAddress(parts[4], port), 0, true);
        }

        /// <returns>null, если такого пути нет и создавать его не нужно.</returns>
        private Pair FindPair(Reflector reflector, UdpAddress address, uint tag, bool isNew)
        {
            var pair = _pairs.FirstOrDefault(p => p.Reflector == reflector && p.Tag == tag && Equals(p.Address, address));
            if (pair == null && isNew && _pairs.Count < MaxPairs)
                _pairs.Add(pair = new Pair { Reflector = reflector, Address = address, Tag = tag });
            return pair;
        }

        private void Check(Pair pair, DateTime now)
        {
            var isAlive = now - pair.HeardAt < Silence;
            var interval = isAlive ? (pair == _selected ? KeepAlive : SlowCheck) : pair.Tries < 20 ? FastCheck : SlowCheck;
            if (now - pair.CheckedAt < interval && !pair.IsUrgent)
                return;
            pair.CheckedAt = now;
            pair.IsUrgent = false;
            pair.Tries++;
            var priority = new byte[4];
            Bits.Write32(priority, 0, (uint)PriorityOf(PeerPreference));
            var request = new StunMessage(StunMessage.Request, NewTransaction()).With(StunMessage.UserName, _remoteName + ":" + Name)
                .With(StunMessage.Priority, priority).With(_isOutgoing ? StunMessage.Controlling : StunMessage.Controlled, _tieBreaker);
            if (_isOutgoing && pair == _selected)
                request.With(StunMessage.UseCandidate, new byte[0]);
            pair.Asked[Convert.ToBase64String(request.Transaction)] = now;
            foreach (var old in pair.Asked.Where(asked => now - asked.Value > Silence).ToList())
                pair.Asked.Remove(old.Key);
            Send(pair, request.ToBytes(_remotePassword));
        }

        private void Select(DateTime now)
        {
            var alive = _pairs.Where(pair => now - pair.HeardAt < Silence).ToList();
            var best = alive.OrderBy(pair => pair.Cost).FirstOrDefault();
            var isCurrentAlive = _selected != null && alive.Contains(_selected);
            var old = _selected;
            if (_isOutgoing)
            {
                // Из-за случайного колебания путь менять не стоит.
                if (best != null && (!isCurrentAlive || best.Cost + Pair.WorthSwitching < _selected.Cost))
                    _selected = best;
            }
            else
            {
                // Путь выбирает звонящий, а пока он не решил, годится любой.
                var nominated = alive.Where(pair => pair.NominatedAt != default(DateTime)).OrderByDescending(pair => pair.NominatedAt).FirstOrDefault();
                _selected = nominated ?? (isCurrentAlive ? _selected : best ?? _selected);
            }
            if (_selected != old && _isOutgoing)
                _selected.IsUrgent = true; // сообщаем о выборе сразу
            IsConnected = _selected != null && alive.Contains(_selected);
        }

        private void Send(Pair pair, byte[] data)
        {
            if (pair.Reflector == null)
                _socket.Send(pair.Address, data);
            else
                _socket.Send(pair.Reflector.Address, pair.Reflector.Wrap(pair.Tag, data));
        }

        #endregion

        #region Приём

        private void OnReceived(UdpAddress from, byte[] packet)
        {
            byte[] data;
            lock (_lock)
            {
                if (_isClosed)
                    return;
                var reflector = _reflectors.FirstOrDefault(r => r.Address.Equals(from));
                uint tag = 0;
                data = reflector == null ? packet : reflector.Unwrap(packet, out tag);
                if (data == null)
                    return;
                if (!StunMessage.IsStun(data))
                {
                    if (FindPair(reflector, reflector == null ? from : null, tag, false) == null)
                        return; // с этим адресом мы не знакомились
                }
                else
                {
                    var message = StunMessage.Read(data);
                    if (message != null)
                        Handle(message, reflector, from, tag, DateTime.UtcNow);
                    return;
                }
            }
            Received?.Invoke(data);
        }

        private void Handle(StunMessage message, Reflector reflector, UdpAddress from, uint tag, DateTime now)
        {
            var address = reflector == null ? from : null;
            if (message.Type == StunMessage.Request)
            {
                var name = message[StunMessage.UserName];
                if (name == null || !System.Text.Encoding.UTF8.GetString(name, 0, name.Length).StartsWith(Name + ":", StringComparison.Ordinal) || !message.IsSignedWith(Password)
                    || reflector == null && !_isDirectAllowed)
                    return;
                var pair = FindPair(reflector, address, tag, true);
                if (pair == null)
                    return;
                Send(pair, new StunMessage(StunMessage.Success, message.Transaction).WithAddress(from).ToBytes(Password));
                if (message[StunMessage.UseCandidate] != null)
                    pair.NominatedAt = now;
                if (now - pair.HeardAt >= Silence)
                    pair.IsUrgent = true; // собеседник нас нашёл: проверяем, слышит ли он и ответы
                return;
            }
            if (message.Type != StunMessage.Success)
                return;
            var key = Convert.ToBase64String(message.Transaction);
            UdpAddress server;
            if (_stunAsked.TryGetValue(key, out server) && server.Equals(from))
            {
                _stunAsked.Remove(key);
                var own = message.ReadAddress();
                if (own != null)
                    _mapped.Add(own);
                return;
            }
            var asked = FindPair(reflector, address, tag, false);
            DateTime sentAt;
            if (asked == null || !asked.Asked.TryGetValue(key, out sentAt) || !message.IsSignedWith(_remotePassword))
                return;
            asked.Asked.Remove(key);
            asked.HeardAt = now;
            var time = (now - sentAt).TotalMilliseconds;
            asked.RoundTrip = asked.RoundTrip == 0 ? time : asked.RoundTrip * 0.7 + time * 0.3;
        }

        #endregion

        private byte[] NewTransaction()
        {
            var transaction = new byte[StunMessage.TransactionSize];
            _random.NextBytes(transaction);
            return transaction;
        }

        private string RandomText(int length)
        {
            var text = new char[length];
            for (var i = 0; i < length; i++)
                text[i] = Letters[_random.Next(Letters.Length)];
            return new string(text);
        }

        /// <summary>Один из возможных путей к собеседнику.</summary>
        private sealed class Pair
        {
            /// <summary>На столько миллисекунд новый путь должен быть быстрее, чтобы перейти на него.</summary>
            public const double WorthSwitching = 60;

            // Посредник добавляет дорогу туда и обратно, и без нужды нагружать его незачем.
            private const double RelayCost = 100;

            public Reflector Reflector;
            public UdpAddress Address;
            public uint Tag;
            public DateTime CheckedAt;
            public DateTime HeardAt;
            public DateTime NominatedAt;
            public bool IsUrgent;
            public int Tries;
            public double RoundTrip;
            public readonly Dictionary<string, DateTime> Asked = new Dictionary<string, DateTime>();

            public double Cost
            {
                get { return RoundTrip + (Reflector == null ? 0 : RelayCost); }
            }

            public override string ToString()
            {
                return (Reflector == null ? "напрямую " + Address : "через посредника " + Reflector.Address) + ", " + (int)RoundTrip + " мс";
            }
        }
    }
}
