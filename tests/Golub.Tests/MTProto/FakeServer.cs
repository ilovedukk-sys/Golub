using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using Golub.MTProto;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;
using Golub.TL.Proto;
using Golub.TL.Proto.Methods;

namespace Golub.Tests;

/// <summary>Запрос API, дошедший до сервера.</summary>
sealed record ServerCall(int Dc, long MsgId, uint Method, byte[] Content, InitConnectionInfo Init)
{
    /// <summary>Номер пакета, в котором пришёл запрос.</summary>
    public int Packet { get; init; }

    public long Session { get; init; }
    public bool IsWithoutUpdates { get; init; }

    /// <summary>Каждый раз с начала: прочитать запрос могут несколько обработчиков.</summary>
    public TLReader Body => new(Content);
}

sealed record InitConnectionInfo(int Layer, int ApiId, string DeviceModel, string SystemVersion, string AppVersion,
    string SystemLanguage, string LangPack, string Language);

/// <summary>
/// Имитация дата-центров Telegram в памяти. Криптография и разбор пакетов написаны отдельно от Golub.MTProto.
/// Всё, что настоящий сервер счёл бы нарушением протокола, попадает в <see cref="Violations"/>.
/// </summary>
sealed class FakeServer : ISocketFactory, IDisposable
{
    static readonly RSAParameters Rsa = CreateRsa();
    static readonly BigInteger P = 1786331737, Q = 1880278339;

    readonly Lock _lock = new();
    readonly Dictionary<(int Dc, long KeyId), byte[]> _keys = [];
    readonly Dictionary<(int Dc, long KeyId, long SessionId), Session> _sessions = [];
    readonly List<Connection> _connections = [];
    readonly Dictionary<int, int> _executed = [];
    readonly List<uint> _received = [];
    readonly List<ServerCall> _calls = [];
    long _lastMsgId;
    int _packets;

    /// <summary>Открытый ключ этого сервера для клиента.</summary>
    public static RsaKey PublicKey { get; } = new(Rsa.Modulus, Rsa.Exponent, new TestCrypto());

    public List<string> Violations { get; } = [];
    public int ConnectionCount { get; private set; }
    public int KeysCreated { get; private set; }
    public int LastHandshakeDc { get; private set; }

    /// <summary>Сколько раз сервер выполнил каждый запрос из <see cref="Echo"/>.</summary>
    public Dictionary<int, int> Executed => Locked(() => new Dictionary<int, int>(_executed));

    /// <summary>Типы всех сообщений клиента внутри сессий, по порядку.</summary>
    public List<uint> Received => Locked(() => _received.ToList());
    public List<ServerCall> Calls => Locked(() => _calls.ToList());

    // Настройки и сбои.
    public long Salt = 0x1122334455667788;
    public bool GzipAnswers;
    public bool AnnounceAnswers; // вместо ответа прислать msg_detailed_info
    public bool HoldAnswers; // выполнить запрос, но ответ пока не отправлять
    public bool IsSilent; // соединение есть, но пакеты пропадают
    public int RefuseConnections;
    public bool AllowsPlain; // принимать пакеты без заполнения: их присылают только через старые прокси
    public Task Reachable = Task.CompletedTask; // до этого соединение не устанавливается
    public int RejectWith; // отвергнуть следующий пакет с этим кодом bad_msg_notification
    public int RejectLastCalls; // столько раз отвергнуть последнее сообщение пакета, приняв остальные
    public Func<ServerCall, TLObject> OnCall = Echo;
    public Func<uint, bool> LosePacketWith = _ => false; // оборвать связь до обработки пакета с таким сообщением
    public Func<byte[], byte[]> OnSend = packet => packet;
    public Func<long, long> AnswerSessionId = id => id;
    public Func<long, long> AnswerMsgId = id => id;
    public Action<ResPQ> OnResPQ = _ => { };
    public Action<ServerDHParamsOk> OnDHParams = _ => { };
    public Action<ServerDHInnerData> OnDHInner = _ => { };
    public Func<int, SetClientDHParamsAnswerBase, SetClientDHParamsAnswerBase> OnDHAnswer = (_, answer) => answer;
    public Func<int, int> DhResult = _ => 1; // номер попытки → 1 ok, 2 retry, 3 fail

    static DateTime Clock() => DateTime.UtcNow;

    /// <summary>Ответ — номер из запроса; так видно, что ответы не перепутаны.</summary>
    public static TLObject Echo(ServerCall call)
    {
        Assert.Equal(MessagesDeleteMessages.TLId, call.Method);
        var ids = MessagesDeleteMessages.ReadBody(call.Body).Id;
        return new MessagesAffectedMessages { Pts = ids[0], PtsCount = ids.Length };
    }

    public async Task<ISocket> ConnectAsync(string host, int port)
    {
        await Reachable;
        lock (_lock)
        {
            ConnectionCount++;
            if (RefuseConnections > 0)
            {
                RefuseConnections--;
                throw new IOException("Нет сети");
            }
            var dc = DataCenter.Defaults(false).Concat(DataCenter.Defaults(true)).First(d => d.Host == host).Id;
            var socket = new FakeSocket();
            var connection = new Connection(this, dc, socket.ServerEnd);
            _connections.Add(connection);
            _ = connection.RunAsync();
            return socket;
        }
    }

    public void DropConnections()
    {
        lock (_lock)
        {
            _connections.ForEach(c => c.Close());
            _connections.Clear();
        }
    }

    /// <summary>Сервер перезапустился: сессии забыты, ключи остались.</summary>
    public void ForgetSessions() => Locked(_sessions.Clear);

    public void ForgetKeys() => Locked(_keys.Clear);

    public void ForgetKeys(int dc) => Locked(() =>
    {
        foreach (var id in _keys.Keys.Where(k => k.Dc == dc).ToList())
            _keys.Remove(id);
    });

    /// <summary>Сколько соединений с этим дата-центром открыто.</summary>
    public int ConnectionsTo(int dc) => Locked(() => _connections.Count(c => c.Dc == dc && !c.IsClosed));

    /// <param name="except">Сессия, которой это обновление не нужно.</param>
    public void SendUpdate(TLObject update, long except = 0) => Locked(() =>
    {
        // Соединение, по которому идут одни файлы или запросы без обновлений, их не получает.
        foreach (var session in _sessions.Values.Where(s => s.WantsUpdates && s.Id != except))
            session.Send(update.ToBytes(), isContent: true);
    });

    public void SendToAll(TLObject message) => Locked(() =>
    {
        foreach (var session in _sessions.Values)
            session.Send(message.ToBytes(), isContent: false);
    });

    public void SendTransportError(int code) => Locked(() => _connections.ForEach(c => c.SendPacket(BitConverter.GetBytes(code))));

    /// <summary>Отправляет готовый пакет ещё раз, как это сделал бы посредник.</summary>
    public void Replay(byte[] packet) => Locked(() => _connections[^1].SendPacket(packet));

    public int UnacknowledgedCount => Locked(() => _sessions.Values.Sum(s => s.Unacknowledged.Count));

    public int SessionCount => Locked(() => _sessions.Count);

    public T Locked<T>(Func<T> read)
    {
        lock (_lock)
            return read();
    }

    public void Dispose() => DropConnections();

    /// <summary>Выполняет действие так, чтобы запросы клиента в это время не обрабатывались.</summary>
    public void Locked(Action action)
    {
        lock (_lock)
            action();
    }

    void Expect(bool condition, string rule)
    {
        if (!condition)
            Violations.Add(rule);
    }

    static RSAParameters CreateRsa()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportParameters(true);
    }

    long NextMsgId(bool isAnswer)
    {
        var time = (long)((Clock() - DateTime.UnixEpoch).TotalSeconds * 4294967296.0) & ~3L;
        _lastMsgId = Math.Max(time, (_lastMsgId & ~3L) + 4);
        return _lastMsgId | (isAnswer ? 1L : 3L);
    }

    static byte[] Sha1(params byte[][] parts) => SHA1.HashData([.. parts.SelectMany(p => p)]);

    static BigInteger Number(byte[] value) => new(value, isUnsigned: true, isBigEndian: true);

    static byte[] Bytes256(BigInteger value)
    {
        var bytes = value.ToByteArray(isUnsigned: true, isBigEndian: true);
        return [.. new byte[Math.Max(0, 256 - bytes.Length)], .. bytes];
    }

    /// <summary>Шифр потока: AES-CTR с продолжением между вызовами.</summary>
    internal sealed class Stream(byte[] key, byte[] iv)
    {
        readonly Aes _aes = CreateAes(key);
        UInt128 _counter = BinaryPrimitives.ReadUInt128BigEndian(iv);
        byte[] _gamma = [];

        public byte[] Transform(ReadOnlySpan<byte> data)
        {
            if (_gamma.Length < data.Length)
            {
                var blocks = new byte[(data.Length / 16 + 1) * 16];
                for (var i = 0; i < blocks.Length; i += 16)
                    BinaryPrimitives.WriteUInt128BigEndian(blocks.AsSpan(i), _counter++);
                _gamma = [.. _gamma, .. _aes.EncryptEcb(blocks, PaddingMode.None)];
            }
            var result = Reference.Xor(data, _gamma);
            _gamma = _gamma[data.Length..];
            return result;
        }

        static Aes CreateAes(byte[] key)
        {
            var aes = Aes.Create();
            aes.Key = key;
            return aes;
        }
    }

    sealed class Connection(FakeServer server, int dc, FakeSocket socket)
    {
        Stream _in, _out;
        byte[] _nonce, _serverNonce, _newNonce, _tmpKey, _tmpIv;
        BigInteger _a, _p;
        int _dhAttempt;
        bool _isPadded;

        public int Dc => dc;

        /// <summary>Чем больше, тем позже установлено.</summary>
        public int Number { get; } = server.ConnectionCount;

        public bool IsClosed { get; private set; }
        long _expectedRetryId;

        public async Task RunAsync()
        {
            try
            {
                var header = await ReadAsync(64);
                byte[] reversed = [.. header.Reverse()];
                _in = new Stream(header[8..40], header[40..56]);
                _out = new Stream(reversed[8..40], reversed[40..56]);
                var first = BitConverter.ToUInt32(header);
                server.Locked(() =>
                {
                    var tag = BitConverter.ToUInt32(_in.Transform(header), 56);
                    _isPadded = tag == 0xdddddddd;
                    server.Expect(_isPadded || tag == 0xeeeeeeee && server.AllowsPlain, "Неверный тег протокола");
                    server.Expect(header[0] != 0xef && first is not (0x44414548 or 0x54534f50 or 0x20544547 or 0x4954504f
                        or 0x02010316 or 0xdddddddd or 0xeeeeeeee) && BitConverter.ToInt32(header, 4) != 0, "Запрещённое начало потока");
                });
                while (true)
                {
                    var length = BitConverter.ToInt32(_in.Transform(await ReadAsync(4)));
                    Assert.InRange(length, 1, 1 << 24);
                    var packet = _in.Transform(await ReadAsync(length));
                    server.Locked(() => server.Expect(_isPadded || length % 4 == 0, "Заполнение там, где его быть не должно"));
                    if (server.IsSilent)
                        continue;
                    lock (server._lock)
                    {
                        if (IsClosed)
                            return; // то, что застряло в закрытом соединении, сервер уже не увидит
                        server._packets++;
                        if (BitConverter.ToInt64(packet) == 0)
                            Handshake(packet);
                        else
                            Message(packet);
                    }
                }
            }
            catch (EndOfStreamException)
            {
                IsClosed = true;
            }
            catch (Exception e)
            {
                server.Locked(() => server.Violations.Add(e.ToString()));
                Close();
            }
        }

        public void Close()
        {
            IsClosed = true;
            socket.Dispose();
        }

        public void SendPacket(byte[] payload)
        {
            byte[] padded = [.. payload, .. RandomNumberGenerator.GetBytes(_isPadded ? Random.Shared.Next(16) : 0)];
            byte[] packet = _out.Transform([.. BitConverter.GetBytes(padded.Length), .. padded]);
            try
            {
                socket.WriteAsync(packet, 0, packet.Length);
            }
            catch (IOException)
            {
                // Клиент уже закрыл соединение.
            }
        }

        async Task<byte[]> ReadAsync(int count)
        {
            var buffer = new byte[count];
            for (int read = 0, n; read < count; read += n)
                if ((n = await socket.ReadAsync(buffer, read, count - read)) == 0)
                    throw new EndOfStreamException();
            return buffer;
        }

        void SendPlain(TLObject answer)
        {
            var body = answer.ToBytes();
            SendPacket([.. new byte[8], .. BitConverter.GetBytes(server.NextMsgId(true)), .. BitConverter.GetBytes(body.Length), .. body]);
        }

        void Handshake(byte[] packet)
        {
            var r = new TLReader(packet);
            r.ReadInt64();
            server.Expect(r.ReadInt64() % 4 == 0, "msg_id клиента не кратен четырём");
            r = new TLReader(r.ReadFixed(r.ReadInt32()));
            switch (r.ReadUInt32())
            {
                case ReqPqMulti.TLId:
                    _nonce = ReqPqMulti.ReadBody(r).Nonce;
                    _serverNonce = RandomNumberGenerator.GetBytes(16);
                    var pq = new ResPQ
                    {
                        Nonce = _nonce,
                        ServerNonce = _serverNonce,
                        Pq = (P * Q).ToByteArray(true, true),
                        ServerPublicKeyFingerprints = [12345, PublicKey.Fingerprint],
                    };
                    server.OnResPQ(pq);
                    SendPlain(pq);
                    break;
                case ReqDHParams.TLId:
                    SendDhParams(ReqDHParams.ReadBody(r));
                    break;
                case SetClientDHParams.TLId:
                    FinishDh(SetClientDHParams.ReadBody(r));
                    break;
                default:
                    server.Expect(false, "Неизвестный запрос рукопожатия");
                    break;
            }
            server.Expect(r.Remaining == 0, "Лишние байты в запросе рукопожатия");
        }

        void SendDhParams(ReqDHParams request)
        {
            server.Expect(request.Nonce.SequenceEqual(_nonce) && request.ServerNonce.SequenceEqual(_serverNonce), "Неверный nonce");
            server.Expect(Number(request.P) == P && Number(request.Q) == Q && P < Q, "Неверные p и q");
            server.Expect(request.PublicKeyFingerprint == PublicKey.Fingerprint, "Неверный отпечаток ключа");
            server.Expect(request.EncryptedData.Length == 256, "Неверная длина encrypted_data");
            var inner = PQInnerDataDc.Read(new TLReader(Reference.UndoRsaPad(request.EncryptedData, Rsa)));
            server.Expect(inner.Nonce.SequenceEqual(_nonce) && inner.ServerNonce.SequenceEqual(_serverNonce)
                && Number(inner.Pq) == P * Q && Number(inner.P) == P && Number(inner.Q) == Q, "Неверные p_q_inner_data");
            server.LastHandshakeDc = inner.Dc;
            _newNonce = inner.NewNonce;

            byte[] h1 = Sha1(_newNonce, _serverNonce), h2 = Sha1(_serverNonce, _newNonce), h3 = Sha1(_newNonce, _newNonce);
            _tmpKey = [.. h1, .. h2[..12]];
            _tmpIv = [.. h2[12..], .. h3, .. _newNonce[..4]];
            _a = Number(RandomNumberGenerator.GetBytes(256));
            _p = Number(HandshakeTests.ServerInner.DhPrime);
            var data = new ServerDHInnerData
            {
                Nonce = _nonce,
                ServerNonce = _serverNonce,
                G = 3,
                DhPrime = Bytes256(_p),
                GA = Bytes256(BigInteger.ModPow(3, _a, _p)),
                ServerTime = (int)new DateTimeOffset(Clock()).ToUnixTimeSeconds(),
            };
            server.OnDHInner(data);
            byte[] answer = [.. Sha1(data.ToBytes()), .. data.ToBytes()];
            answer = [.. answer, .. RandomNumberGenerator.GetBytes(-answer.Length & 15)];
            var parameters = new ServerDHParamsOk
            {
                Nonce = _nonce,
                ServerNonce = _serverNonce,
                EncryptedAnswer = Reference.Ige(answer, _tmpKey, _tmpIv, encrypt: true),
            };
            server.OnDHParams(parameters);
            SendPlain(parameters);
        }

        void FinishDh(SetClientDHParams request)
        {
            server.Expect(request.Nonce.SequenceEqual(_nonce) && request.ServerNonce.SequenceEqual(_serverNonce), "Неверный nonce");
            var answer = Reference.Ige(request.EncryptedData, _tmpKey, _tmpIv, encrypt: false);
            var r = new TLReader(answer, 20, answer.Length - 20);
            var inner = ClientDHInnerData.Read(r);
            server.Expect(r.Remaining < 16 && Sha1(answer[20..^r.Remaining]).SequenceEqual(answer[..20]), "Неверный SHA1 client_DH_inner_data");
            server.Expect(inner.Nonce.SequenceEqual(_nonce) && inner.ServerNonce.SequenceEqual(_serverNonce), "Неверный nonce");
            server.Expect(inner.RetryId == _expectedRetryId, "Неверный retry_id");

            var key = Bytes256(BigInteger.ModPow(Number(inner.GB), _a, _p));
            var hash = SHA1.HashData(key);
            var result = server.DhResult(++_dhAttempt);
            var newNonceHash = Sha1(_newNonce, [(byte)result], hash[..8])[4..];
            _expectedRetryId = BitConverter.ToInt64(hash);
            if (result == 1)
            {
                server.KeysCreated++;
                server._keys[(dc, BitConverter.ToInt64(hash, 12))] = key;
                server.Salt = BitConverter.ToInt64(Reference.Xor(_newNonce.AsSpan(0, 8), _serverNonce));
            }
            SendPlain(server.OnDHAnswer(_dhAttempt, result switch
            {
                1 => new DhGenOk { Nonce = _nonce, ServerNonce = _serverNonce, NewNonceHash1 = newNonceHash },
                2 => new DhGenRetry { Nonce = _nonce, ServerNonce = _serverNonce, NewNonceHash2 = newNonceHash },
                _ => new DhGenFail { Nonce = _nonce, ServerNonce = _serverNonce, NewNonceHash3 = newNonceHash },
            }));
        }

        void Message(byte[] packet)
        {
            var keyId = BitConverter.ToInt64(packet);
            if (!server._keys.TryGetValue((dc, keyId), out var key))
            {
                SendPacket(BitConverter.GetBytes(-404));
                return;
            }
            var encrypted = packet[24..(24 + (packet.Length - 24) / 16 * 16)];
            var (aesKey, aesIv) = Reference.MessageKeys(key, packet[8..24], 0);
            var data = Reference.Ige(encrypted, aesKey, aesIv, encrypt: false);
            if (!SHA256.HashData([.. key[88..120], .. data])[8..24].SequenceEqual(packet[8..24]))
                throw new InvalidDataException("Неверный msg_key");
            var r = new TLReader(data);
            long salt = r.ReadInt64(), sessionId = r.ReadInt64(), msgId = r.ReadInt64();
            int seqNo = r.ReadInt32(), length = r.ReadInt32();
            server.Expect(length % 4 == 0 && r.Remaining - length is >= 12 and <= 1024, "Неверное заполнение");
            var body = r.ReadFixed(length);

            var messages = ReadContainer(msgId, seqNo, body);
            if (messages.Any(m => server.LosePacketWith(BitConverter.ToUInt32(m.Body))))
            {
                Close();
                return;
            }
            var id = (dc, keyId, sessionId);
            if (!server._sessions.TryGetValue(id, out var session))
                session = new Session(server, dc, key, sessionId);
            // Клиент закрыл это соединение и открыл другое, но последние данные ещё были в пути.
            var isLate = !session.Attach(this);
            if (salt != server.Salt)
            {
                session.Send(new BadServerSalt { BadMsgId = msgId, BadMsgSeqno = seqNo, ErrorCode = 48, NewServerSalt = server.Salt }.ToBytes(), false);
                return;
            }
            var age = (Clock() - DateTime.UnixEpoch).TotalSeconds - (msgId >> 32);
            if (age is > 300 or < -30)
            {
                session.Send(new BadMsgNotification { BadMsgId = msgId, BadMsgSeqno = seqNo, ErrorCode = age > 0 ? 16 : 17 }.ToBytes(), false);
                return;
            }
            if (server.RejectWith != 0)
            {
                session.Send(new BadMsgNotification { BadMsgId = msgId, BadMsgSeqno = seqNo, ErrorCode = server.RejectWith }.ToBytes(), false);
                server.RejectWith = 0;
                return;
            }
            if (server._sessions.TryAdd(id, session))
                session.Send(new NewSessionCreated { FirstMsgId = messages[0].Id, UniqueId = 1, ServerSalt = salt }.ToBytes(), true);
            var isContainer = messages[0].Id != msgId;
            if (server.RejectLastCalls > 0 && messages[^1].SeqNo % 2 == 1)
            {
                server.RejectLastCalls--;
                session.Send(new BadMsgNotification { BadMsgId = messages[^1].Id, BadMsgSeqno = messages[^1].SeqNo, ErrorCode = 20 }.ToBytes(), false);
                messages.RemoveAt(messages.Count - 1);
            }
            session.Receive(messages, isContainer ? (msgId, seqNo) : null, isLate);
        }

        List<ClientMessage> ReadContainer(long msgId, int seqNo, byte[] body)
        {
            var r = new TLReader(body);
            if (r.ReadUInt32() != 0x73f1f8dc)
                return [new(msgId, seqNo, body)];
            var count = r.ReadInt32();
            server.Expect(count is > 1 and <= 1024, "Неверный размер контейнера");
            var result = new List<ClientMessage>();
            for (var i = 0; i < count; i++)
                result.Add(new(r.ReadInt64(), r.ReadInt32(), r.ReadFixed(r.ReadInt32())));
            server.Expect(r.Remaining == 0, "Лишние байты в контейнере");
            return result;
        }
    }

    sealed record ClientMessage(long Id, int SeqNo, byte[] Body);

    sealed class Session(FakeServer server, int dc, byte[] key, long id)
    {
        readonly HashSet<long> _received = [];
        Connection _connection;
        long _lastClientId;
        int _clientSeqNo, _content;
        InitConnectionInfo _init;

        public long Id => id;

        public bool WantsUpdates { get; private set; }

        /// <summary>Сообщения, доставку которых клиент ещё не подтвердил.</summary>
        public SortedDictionary<long, (int SeqNo, byte[] Body)> Unacknowledged { get; } = [];

        /// <returns>false, если клиент уже перешёл на более новое соединение.</returns>
        public bool Attach(Connection connection)
        {
            if (_connection == connection)
                return true;
            if (_connection?.Number > connection.Number)
                return false;
            var isFirst = _connection == null;
            _connection = connection;
            if (!isFirst && !server.HoldAnswers)
                foreach (var (msgId, m) in Unacknowledged)
                    Encrypt(msgId, m.SeqNo, m.Body);
            return true;
        }

        public void Send(byte[] body, bool isContent, bool isAnswer = false)
        {
            var msgId = server.NextMsgId(isAnswer);
            var seqNo = isContent ? _content++ * 2 + 1 : _content * 2;
            if (isContent)
                Unacknowledged.Add(msgId, (seqNo, body));
            if (isAnswer && server.HoldAnswers)
                return;
            if (isAnswer && server.AnnounceAnswers)
            {
                Send(new MsgDetailedInfo { MsgId = BitConverter.ToInt64(body, 4), AnswerMsgId = msgId, Bytes = body.Length }.ToBytes(), false);
                return;
            }
            Encrypt(msgId, seqNo, body);
        }

        void Encrypt(long msgId, int seqNo, byte[] body)
        {
            var length = 32 + body.Length;
            byte[] data =
            [
                .. BitConverter.GetBytes(server.Salt), .. BitConverter.GetBytes(server.AnswerSessionId(id)),
                .. BitConverter.GetBytes(server.AnswerMsgId(msgId)), .. BitConverter.GetBytes(seqNo), .. BitConverter.GetBytes(body.Length),
                .. body, .. RandomNumberGenerator.GetBytes(12 + (-(length + 12) & 15) + 16 * Random.Shared.Next(4)),
            ];
            _connection.SendPacket(server.OnSend(Reference.EncryptFromServer(key, data)));
        }

        public void Receive(List<ClientMessage> messages, (long Id, int SeqNo)? container, bool isLate)
        {
            // Порядок номеров обязателен только внутри одного соединения.
            var (lastId, seqNo) = (_lastClientId, _clientSeqNo);
            if (isLate)
                (_lastClientId, _clientSeqNo) = (0, 0);
            ReceiveInOrder(messages, container);
            if (isLate)
                (_lastClientId, _clientSeqNo) = (lastId, seqNo);
        }

        void ReceiveInOrder(List<ClientMessage> messages, (long Id, int SeqNo)? container)
        {
            foreach (var m in messages)
            {
                server.Expect(m.Id % 4 == 0 && m.Id > _lastClientId, "msg_id клиента не возрастает или не кратен четырём");
                _lastClientId = m.Id;
                _received.Add(m.Id);
                server._received.Add(BitConverter.ToUInt32(m.Body));
                Handle(m);
            }
            if (container == null)
                return;
            server.Expect(container.Value.Id > _lastClientId, "Номер контейнера должен быть больше номеров внутри");
            _lastClientId = container.Value.Id;
            CheckSeqNo(container.Value.SeqNo, isContent: false);
        }

        void Handle(ClientMessage m)
        {
            var isService = true;
            var r = new TLReader(m.Body);
            switch (r.PeekUInt32())
            {
                case MsgsAck.TLId:
                    foreach (var acknowledged in MsgsAck.Read(r).MsgIds)
                        Unacknowledged.Remove(acknowledged);
                    break;
                case PingDelayDisconnect.TLId:
                    r.ReadUInt32();
                    Send(new Pong { MsgId = m.Id, PingId = PingDelayDisconnect.ReadBody(r).PingId }.ToBytes(), false);
                    break;
                case MsgsStateReq.TLId:
                    var asked = MsgsStateReq.Read(r).MsgIds;
                    Send(new MsgsStateInfo { ReqMsgId = m.Id, Info = [.. asked.Select(i => (byte)(_received.Contains(i) ? 4 : 1))] }.ToBytes(), false);
                    break;
                case MsgResendReq.TLId:
                    foreach (var wanted in MsgResendReq.Read(r).MsgIds)
                        if (Unacknowledged.TryGetValue(wanted, out var message))
                            Encrypt(wanted, message.SeqNo, message.Body);
                    break;
                case MsgsStateInfo.TLId:
                    MsgsStateInfo.Read(r);
                    break;
                default:
                    isService = false;
                    break;
            }
            CheckSeqNo(m.SeqNo, isContent: !isService);
            if (isService)
            {
                server.Expect(r.Remaining == 0, "Лишние байты в служебном сообщении");
                return;
            }
            Call(m.Id, r);
        }

        // Коды 32–35 настоящего сервера. Пропуски разрешены: отвергнутые и потерянные сообщения тоже считаются.
        void CheckSeqNo(int seqNo, bool isContent)
        {
            server.Expect(seqNo % 2 == (isContent ? 1 : 0), "Неверная чётность seqno");
            server.Expect(seqNo > _clientSeqNo || seqNo == _clientSeqNo && seqNo % 2 == 0, "seqno не возрастает");
            _clientSeqNo = seqNo;
        }

        void Call(long msgId, TLReader r)
        {
            var wrapper = r.PeekUInt32() == 0xda9b0d0d ? ReadInit(r) : null;
            if ((_init = wrapper ?? _init) == null)
            {
                Answer(msgId, new RpcError { ErrorCode = 400, ErrorMessage = "CONNECTION_NOT_INITED" });
                return;
            }
            var isWithoutUpdates = r.PeekUInt32() == InvokeWithoutUpdates<bool>.TLId;
            if (isWithoutUpdates)
                r.ReadUInt32();
            var call = new ServerCall(dc, msgId, r.ReadUInt32(), r.ReadFixed(r.Remaining), wrapper) { Packet = server._packets, Session = id, IsWithoutUpdates = isWithoutUpdates };
            server._calls.Add(call);
            WantsUpdates |= !isWithoutUpdates && call.Method is not (UploadGetFile.TLId or UploadSaveFilePart.TLId or UploadSaveBigFilePart.TLId or AuthImportAuthorization.TLId);
            var answer = server.OnCall(call);
            if (answer is MessagesAffectedMessages echo)
                server._executed[echo.Pts] = server._executed.GetValueOrDefault(echo.Pts) + 1;
            if (answer != null)
                Answer(msgId, answer);
        }

        void Answer(long msgId, TLObject answer)
        {
            var body = answer.ToBytes();
            if (server.GzipAnswers)
                body = Gzip(body);
            Send([.. BitConverter.GetBytes(0xf35c6d01), .. BitConverter.GetBytes(msgId), .. body], isContent: true, isAnswer: true);
        }

        static InitConnectionInfo ReadInit(TLReader r)
        {
            r.ReadUInt32();
            var layer = r.ReadInt32();
            Assert.Equal(0xc1cd5ea9, r.ReadUInt32());
            Assert.Equal(0, r.ReadInt32());
            return new(layer, r.ReadInt32(), r.ReadString(), r.ReadString(), r.ReadString(), r.ReadString(), r.ReadString(), r.ReadString());
        }
    }

    public static byte[] Gzip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal))
            gzip.Write(data);
        return new GzipPacked { PackedData = output.ToArray() }.ToBytes();
    }
}
