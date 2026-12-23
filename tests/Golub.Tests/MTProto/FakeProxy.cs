using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Golub.MTProto;

namespace Golub.Tests;

/// <summary>
/// Имитация прокси перед <see cref="FakeServer"/>. Как и сервер, написана отдельно от Golub.MTProto. Соединения мимо прокси
/// не запрещает, но считает.
/// </summary>
sealed class FakeProxy(FakeServer server) : ISocketFactory
{
    public const string Host = "proxy.example";
    public const int Port = 1443;

    public string User, Password; // SOCKS5
    public byte[] Key; // MTProto; null — это SOCKS5
    public string Domain; // под какой сайт маскируется
    public bool IsSilent; // соединение принимает, но молчит
    public byte SocksAnswer;
    public bool IsNamed; // в ответе SOCKS5 вместо адреса имя

    public int Accepted, Direct;
    public List<string> Violations { get; } = [];
    public List<int> DataCenters { get; } = [];

    public async Task<ISocket> ConnectAsync(string host, int port)
    {
        if ((host, port) != (Host, Port))
        {
            Interlocked.Increment(ref Direct);
            return await server.ConnectAsync(host, port);
        }
        Interlocked.Increment(ref Accepted);
        var socket = new FakeSocket();
        _ = ServeAsync(socket.ServerEnd);
        return socket;
    }

    async Task ServeAsync(ISocket client)
    {
        try
        {
            if (IsSilent)
                await Task.Delay(Timeout.Infinite);
            else if (Key == null)
                await ServeSocksAsync(client);
            else
                await ServeMtProtoAsync(client);
        }
        catch (Exception e) when (e is EndOfStreamException or IOException)
        {
            // Клиент ушёл.
        }
        catch (Exception e)
        {
            lock (Violations)
                Violations.Add(e.ToString());
        }
        client.Dispose();
    }

    async Task ServeSocksAsync(ISocket client)
    {
        var greeting = await Read(client, 2);
        Assert.Equal(5, greeting[0]);
        var methods = await Read(client, greeting[1]);
        var method = (byte)(User == null ? 0 : 2);
        if (!methods.Contains(method))
        {
            await Write(client, [5, 0xFF]);
            return;
        }
        await Write(client, [5, method]);
        if (User != null)
        {
            Assert.Equal(1, (await Read(client, 1))[0]);
            var user = Encoding.UTF8.GetString(await Read(client, (await Read(client, 1))[0]));
            var password = Encoding.UTF8.GetString(await Read(client, (await Read(client, 1))[0]));
            var isRight = (user, password) == (User, Password);
            await Write(client, [1, (byte)(isRight ? 0 : 1)]);
            if (!isRight)
                return;
        }
        Assert.Equal(new byte[] { 5, 1, 0, 1 }, await Read(client, 4));
        var host = string.Join('.', await Read(client, 4));
        var port = BinaryPrimitives.ReadUInt16BigEndian(await Read(client, 2));
        await Write(client, [5, SocksAnswer, 0, .. IsNamed ? [3, 4, .. "exit"u8] : new byte[] { 1, 10, 0, 0, 1 }, 0x12, 0x34]);
        if (SocksAnswer == 0)
            await Pump(client, await server.ConnectAsync(host, port), data => data, data => data);
    }

    async Task ServeMtProtoAsync(ISocket client)
    {
        if (Domain != null && (client = await PassHelloAsync(client)) == null)
            return;
        var header = await Read(client, 64);
        byte[] reversed = [.. header.Reverse()];
        var fromClient = new FakeServer.Stream(SHA256.HashData([.. header[8..40], .. Key]), header[40..56]);
        var toClient = new FakeServer.Stream(SHA256.HashData([.. reversed[8..40], .. Key]), reversed[40..56]);
        var opened = fromClient.Transform(header);
        if (opened[56] != opened[57] || opened[56] is not (0xdd or 0xee) || opened[56] != opened[59])
        {
            // Чужой секрет: настоящий прокси молчит, пока клиенту не надоест.
            await Read(client, int.MaxValue / 2);
            return;
        }
        int dc = BitConverter.ToInt16(opened, 60);
        lock (DataCenters)
            DataCenters.Add(dc);
        var address = DataCenter.Defaults(dc > 10000).Single(d => d.Id == dc % 10000);
        var telegram = await server.ConnectAsync(address.Host, address.Port);

        // Своё соединение с дата-центром, но с той же разбивкой на пакеты.
        var own = RandomNumberGenerator.GetBytes(64);
        own[0] = 1;
        own.AsSpan(4, 4).Fill(1);
        own.AsSpan(56, 4).Fill(opened[56]);
        byte[] ownReversed = [.. own.Reverse()];
        var toTelegram = new FakeServer.Stream(own[8..40], own[40..56]);
        var fromTelegram = new FakeServer.Stream(ownReversed[8..40], ownReversed[40..56]);
        await Write(telegram, [.. own[..56], .. toTelegram.Transform(own)[56..]]);
        await Pump(client, telegram, data => toTelegram.Transform(fromClient.Transform(data)), data => toClient.Transform(fromTelegram.Transform(data)));
    }

    /// <summary>Проверяет приветствие TLS так, как это делают прокси и провайдеры.</summary>
    async Task<ISocket> PassHelloAsync(ISocket client)
    {
        var record = await Read(client, 5);
        Assert.Equal(new byte[] { 22, 3, 1 }, record[..3]);
        byte[] hello = [.. record, .. await Read(client, BinaryPrimitives.ReadUInt16BigEndian(record.AsSpan(3)))];
        Assert.Equal(517, hello.Length);
        Assert.Equal(Domain, TlsHello.Read(hello).ServerName);
        var random = hello[11..43];
        hello.AsSpan(11, 32).Clear();
        var expected = HMACSHA256.HashData(Key, hello);
        if (!expected.AsSpan(0, 28).SequenceEqual(random.AsSpan(0, 28)))
        {
            // Чужих настоящий прокси отправляет на сайт, под который маскируется, а тот отвечает по-своему.
            await Write(client, [21, 3, 3, 0, 2, 2, 40]);
            return null;
        }
        var time = BitConverter.ToInt32(Reference.Xor(expected.AsSpan(28), random.AsSpan(28)));
        Assert.InRange(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - time, -5, 5);

        byte[] answer = [22, 3, 3, 0, 122, 2, 0, 0, 118, 3, 3, .. new byte[32], 32, .. hello[44..76], 0x13, 1, 0, 0, 46, 0, 51, 0, 36, 0, 29, 0, 32,
            .. RandomNumberGenerator.GetBytes(32), 0, 43, 0, 2, 3, 4, 20, 3, 3, 0, 1, 1, 23, 3, 3, 8, 0, .. RandomNumberGenerator.GetBytes(2048)];
        HMACSHA256.HashData(Key, (byte[])[.. random, .. answer]).CopyTo(answer, 11);
        await Write(client, answer);
        return new TlsRecords(client);
    }

    /// <summary>Данные внутри записей TLS.</summary>
    sealed class TlsRecords(ISocket socket) : ISocket
    {
        byte[] _rest = [];
        bool _isStarted;

        public async Task<int> ReadAsync(byte[] buffer, int offset, int count)
        {
            if (!_isStarted)
                Assert.Equal(new byte[] { 20, 3, 3, 0, 1, 1 }, await FakeProxy.Read(socket, 6));
            _isStarted = true;
            if (_rest.Length == 0)
            {
                var header = await FakeProxy.Read(socket, 5);
                Assert.Equal(new byte[] { 23, 3, 3 }, header[..3]);
                var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(3));
                Assert.InRange(length, 1, 1 << 14);
                _rest = await FakeProxy.Read(socket, length);
            }
            var n = Math.Min(count, _rest.Length);
            _rest.AsSpan(0, n).CopyTo(buffer.AsSpan(offset));
            _rest = _rest[n..];
            return n;
        }

        public async Task WriteAsync(byte[] buffer, int offset, int count)
        {
            for (var sent = 0; sent < count;)
            {
                var size = Math.Min(count - sent, Random.Shared.Next(1, 9000));
                await FakeProxy.Write(socket, [23, 3, 3, (byte)(size >> 8), (byte)size, .. buffer.AsSpan(offset + sent, size)]);
                sent += size;
            }
        }

        public void Dispose() => socket.Dispose();
    }

    static async Task Pump(ISocket client, ISocket telegram, Func<byte[], byte[]> up, Func<byte[], byte[]> down)
    {
        await Task.WhenAny(Copy(client, telegram, up), Copy(telegram, client, down));
        client.Dispose();
        telegram.Dispose();

        static async Task Copy(ISocket from, ISocket to, Func<byte[], byte[]> convert)
        {
            var buffer = new byte[16384];
            for (int n; (n = await from.ReadAsync(buffer, 0, buffer.Length)) > 0;)
                await Write(to, convert(buffer[..n]));
        }
    }

    static Task Write(ISocket socket, byte[] data) => socket.WriteAsync(data, 0, data.Length);

    static async Task<byte[]> Read(ISocket socket, int count)
    {
        var data = new List<byte>();
        var buffer = new byte[4096];
        while (data.Count < count)
        {
            var n = await socket.ReadAsync(buffer, 0, Math.Min(buffer.Length, count - data.Count));
            if (n == 0)
                throw new EndOfStreamException();
            data.AddRange(buffer.AsSpan(0, n));
        }
        return [.. data];
    }
}

/// <summary>Строгий разбор приветствия TLS: все длины должны сойтись.</summary>
sealed record TlsHello(string ServerName, List<int> Extensions, byte[] KeyShare)
{
    public static TlsHello Read(byte[] hello)
    {
        var at = 0;
        byte[] Take(int count) => hello[at..(at += count)];
        int Short() => BinaryPrimitives.ReadUInt16BigEndian(Take(2));
        Assert.Equal(new byte[] { 22, 3, 1 }, Take(3));
        Assert.Equal(hello.Length - 5, Short());
        Assert.Equal(new byte[] { 1, 0 }, Take(2));
        Assert.Equal(hello.Length - 9, Short());
        Assert.Equal(new byte[] { 3, 3 }, Take(2));
        Take(32);
        Assert.Equal(32, Take(1)[0]);
        Take(32);
        var suites = Short();
        Assert.Equal(0, suites % 2);
        Take(suites);
        Assert.Equal(new byte[] { 1, 0 }, Take(2));
        Assert.Equal(hello.Length - at - 2, Short());
        string name = null;
        byte[] share = null;
        var extensions = new List<int>();
        while (at < hello.Length)
        {
            var type = Short();
            extensions.Add(type);
            var body = Take(Short());
            if (type == 0)
            {
                Assert.Equal(body.Length - 2, BinaryPrimitives.ReadUInt16BigEndian(body));
                Assert.Equal(body.Length - 5, BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(3)));
                name = Encoding.ASCII.GetString(body, 5, body.Length - 5);
            }
            else if (type == 51)
            {
                Assert.Equal(body.Length - 2, BinaryPrimitives.ReadUInt16BigEndian(body));
                share = body[^32..];
            }
            else if (type == 16)
            {
                Assert.Equal(body.Length - 2, BinaryPrimitives.ReadUInt16BigEndian(body));
            }
        }
        Assert.Equal(extensions.Count, extensions.Distinct().Count());
        return new TlsHello(name, extensions, share);
    }
}
