using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Golub.Tls.Tests;

/// <summary>Соединения с сервером .NET: рукопожатие, проверка сертификатов, передача данных и всё, что может пойти не так.</summary>
public class TlsTests
{
    static readonly Lazy<TestCertificates> Shared = new();

    readonly PcPlatform _platform = new();

    public TlsTests() => Core.Require();

    static CancellationToken Token => TestContext.Current.CancellationToken;
    static TestCertificates Certificates => Shared.Value;

    TlsClient Client(TestServer server, Action<TlsOptions>? change = null)
    {
        _platform.Redirect = server.Address;
        var options = new TlsOptions { Roots = Certificates.RootPem, ApplicationProtocols = "http/1.1", ConnectTimeout = TimeSpan.FromSeconds(20), IdleTimeout = TimeSpan.FromSeconds(20) };
        change?.Invoke(options);
        return new(_platform, options);
    }

    static async Task Echo(SslStream stream, CancellationToken stop)
    {
        await stream.CopyToAsync(stream, stop);
        await stream.ShutdownAsync();
    }

    static async Task<byte[]> ExchangeAsync(TlsStream stream, byte[] data, int answer)
    {
        await stream.WriteAsync(data, Token);
        var received = new byte[answer];
        await stream.ReadExactlyAsync(received, Token);
        return received;
    }

    static async Task<TlsException> ErrorOf(Task<TlsStream> connecting) => await Assert.ThrowsAsync<TlsException>(() => connecting);

    #region Рукопожатие

    [Theory]
    [InlineData(SslProtocols.Tls13, false, "TLSv1.3")]
    [InlineData(SslProtocols.Tls13, true, "TLSv1.3")]
    [InlineData(SslProtocols.Tls12, false, "TLSv1.2")]
    [InlineData(SslProtocols.Tls12, true, "TLSv1.2")]
    public async Task Server_with_only_one_version_is_understood(SslProtocols protocols, bool isRsa, string version)
    {
        await using var server = new TestServer(Certificates.Issue(TestCertificates.Host, isRsa: isRsa), Echo, protocols);
        using var stream = await Client(server).ConnectAsync(TestCertificates.Host, 443, Token);
        Assert.Equal((version, "http/1.1", TestCertificates.Host, 443), (stream.Info.Version, stream.Info.ApplicationProtocol, stream.Info.Host, stream.Info.Port));
        Assert.InRange(stream.Info.HandshakeTime, TimeSpan.FromTicks(1), TimeSpan.FromSeconds(20));
        Assert.Equal("привет"u8.ToArray(), await ExchangeAsync(stream, "привет"u8.ToArray(), 12));
        Assert.Equal([TestCertificates.Host], server.Names);
    }

    [Theory]
    [InlineData(TlsCipherSuite.TLS_AES_128_GCM_SHA256, "TLS1-3-AES-128-GCM-SHA256")]
    [InlineData(TlsCipherSuite.TLS_AES_256_GCM_SHA384, "TLS1-3-AES-256-GCM-SHA384")]
    [InlineData(TlsCipherSuite.TLS_CHACHA20_POLY1305_SHA256, "TLS1-3-CHACHA20-POLY1305-SHA256")]
    [InlineData(TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256, "TLS-ECDHE-ECDSA-WITH-AES-128-GCM-SHA256")]
    [InlineData(TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384, "TLS-ECDHE-ECDSA-WITH-AES-256-GCM-SHA384")]
    [InlineData(TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_CHACHA20_POLY1305_SHA256, "TLS-ECDHE-ECDSA-WITH-CHACHA20-POLY1305-SHA256")]
    public async Task Every_modern_cipher_works(TlsCipherSuite suite, string name)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "В Windows шифр сервера не выбрать");
        await using var server = new TestServer(Certificates.Good, Echo, suites: suite);
        using var stream = await Client(server).ConnectAsync(TestCertificates.Host, 443, Token);
        Assert.Equal(name, stream.Info.CipherSuite);
        var data = RandomNumberGenerator.GetBytes(50_000);
        Assert.Equal(data, await ExchangeAsync(stream, data, data.Length));
    }

    [Fact]
    public async Task Old_ciphers_are_refused()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "В Windows шифр сервера не выбрать");
        await using var server = new TestServer(Certificates.Good, Echo, SslProtocols.Tls12, null, TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_CBC_SHA256,
            TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_CBC_SHA);
        Assert.Equal(TlsError.ProtocolError, (await ErrorOf(Client(server).ConnectAsync(TestCertificates.Host, 443, Token))).Error);
    }

    #endregion

    #region Сертификаты

    /// <summary>Клиент отказывается до того, как серверу уйдёт хоть один байт запроса.</summary>
    async Task Refused(TlsError expected, X509Certificate2 certificate, SslProtocols protocols, string host = TestCertificates.Host, IEnumerable<X509Certificate2>? chain = null)
    {
        var received = 0;
        await using var server = new TestServer(certificate, async (stream, stop) => received += await stream.ReadAsync(new byte[100], stop), protocols, chain);
        var error = await ErrorOf(Client(server).ConnectAsync(host, 443, Token));
        Assert.Equal(expected, error.Error);
        Assert.Equal(0, received);
    }

    public static TheoryData<SslProtocols> Versions => [SslProtocols.Tls12, SslProtocols.Tls13];

    [Theory, MemberData(nameof(Versions))]
    public Task Expired_certificate_is_refused(SslProtocols version) =>
        Refused(TlsError.CertificateExpired, Certificates.Issue(TestCertificates.Host, -20, -1), version);

    [Theory, MemberData(nameof(Versions))]
    public Task Certificate_from_the_future_is_refused(SslProtocols version) =>
        Refused(TlsError.CertificateNotYetValid, Certificates.Issue(TestCertificates.Host, 2, 20), version);

    [Theory, MemberData(nameof(Versions))]
    public Task Certificate_for_another_host_is_refused(SslProtocols version) => Refused(TlsError.WrongHost, Certificates.Issue("other.local"), version);

    [Theory, MemberData(nameof(Versions))]
    public Task Self_signed_certificate_is_refused(SslProtocols version) =>
        Refused(TlsError.UntrustedCertificate, TestCertificates.Create("CN=test.local", null, host: TestCertificates.Host), version);

    [Theory, MemberData(nameof(Versions))]
    public async Task Certificate_from_an_unknown_authority_is_refused(SslProtocols version)
    {
        // Имя у чужого центра такое же, как у нашего: отличается только ключ.
        var stranger = TestCertificates.Create("CN=Golub test root", null, isAuthority: true);
        await Refused(TlsError.UntrustedCertificate, Certificates.Issue(TestCertificates.Host, issuer: stranger), version);
        await Refused(TlsError.UntrustedCertificate, Certificates.Issue(TestCertificates.Host, issuer: stranger), version, chain: [stranger]);
    }

    [Theory, MemberData(nameof(Versions))]
    public Task Ordinary_certificate_cannot_issue_others(SslProtocols version)
    {
        var ordinary = Certificates.Issue("someone.local");
        return Refused(TlsError.UntrustedCertificate, Certificates.Issue(TestCertificates.Host, issuer: ordinary), version, chain: [ordinary]);
    }

    /// <summary>
    /// Сертификат для клиентов серверу не годится. Подпись SHA-1 и слабый ключ .NET не даёт поставить и на сервер, поэтому их
    /// проверяет tools/tls/check.py.
    /// </summary>
    [Theory, MemberData(nameof(Versions))]
    public Task Certificate_with_another_purpose_is_refused(SslProtocols version) =>
        Refused(TlsError.BadCertificate, TestCertificates.Create("CN=test.local", Certificates.Root, host: TestCertificates.Host, purpose: "1.3.6.1.5.5.7.3.2"), version);

    [Fact]
    public async Task Chain_must_be_complete()
    {
        X509Certificate2 Middle(string name) => TestCertificates.Create(name, Certificates.Root, isAuthority: true);
        var middle = Middle("CN=Middle");
        await using (var server = new TestServer(Certificates.Issue(TestCertificates.Host, issuer: middle), Echo, chain: [middle]))
        using (var stream = await Client(server).ConnectAsync(TestCertificates.Host, 443, Token))
            Assert.Equal([1, 2], await ExchangeAsync(stream, [1, 2], 2));
        // Центр здесь другой: в Windows сервер запоминает промежуточные сертификаты и прислал бы прежний и без просьбы.
        await Refused(TlsError.UntrustedCertificate, Certificates.Issue(TestCertificates.Host, issuer: Middle("CN=Forgotten")), SslProtocols.None);
    }

    [Theory, InlineData("a.wild.local", true), InlineData("A.Wild.Local", true), InlineData("wild.local", false), InlineData("a.b.wild.local", false)]
    public async Task Wildcard_covers_one_level(string host, bool isGood)
    {
        await using var server = new TestServer(Certificates.Issue("*.wild.local"), Echo);
        var connecting = Client(server).ConnectAsync(host, 443, Token);
        if (isGood)
            (await connecting).Dispose();
        else
            Assert.Equal(TlsError.WrongHost, (await ErrorOf(connecting)).Error);
    }

    /// <summary>Наш тестовый центр в наборе Mozilla не значится.</summary>
    [Fact]
    public async Task Mozilla_roots_are_used_by_default()
    {
        await using var server = new TestServer(Certificates.Good, Echo);
        Assert.Equal(TlsError.UntrustedCertificate, (await ErrorOf(Client(server, o => o.Roots = null).ConnectAsync(TestCertificates.Host, 443, Token))).Error);

        var file = TlsClient.LoadMozillaRoots();
        var count = Encoding.UTF8.GetString(file).Split("-----BEGIN CERTIFICATE-----").Length - 1;
        Assert.InRange(count, 100, 300);
        Assert.Equal((count, 0), new CoreFactory(file, "").Roots); // прочитаны все до одного
    }

    [Fact]
    public async Task Wrong_roots_are_an_error()
    {
        await using var server = new TestServer(Certificates.Good, Echo);
        foreach (var roots in new byte[][] { [], "не PEM"u8.ToArray() })
            await Assert.ThrowsAsync<TlsException>(() => Client(server, o => o.Roots = roots).ConnectAsync(TestCertificates.Host, 443, Token));
    }

    [Theory, InlineData(""), InlineData(null), InlineData("пример.рф"), InlineData("a b"), InlineData("a\r\nb")]
    public async Task Wrong_host_name_is_an_error(string? host) =>
        await Assert.ThrowsAsync<ArgumentException>(() => new TlsClient(_platform).ConnectAsync(host!, 443, Token));

    #endregion

    #region Передача данных

    /// <summary>Сеть режет данные как угодно, вплоть до одного байта.</summary>
    [Theory, InlineData(SslProtocols.Tls12), InlineData(SslProtocols.Tls13)]
    public async Task Any_slicing_of_the_stream_is_fine(SslProtocols version)
    {
        await using var server = new TestServer(Certificates.Good, Echo, version);
        var random = new Random(1);
        _platform.Wrap = transport => new BadTransport(transport) { MaxPiece = () => random.Next(4) == 0 ? 1 : random.Next(1, 3000) };
        using var stream = await Client(server).ConnectAsync(TestCertificates.Host, 443, Token);
        var data = RandomNumberGenerator.GetBytes(200_000);
        Assert.Equal(data, await ExchangeAsync(stream, data, data.Length));
    }

    /// <summary>Сервер отвечает, пока клиент ещё пишет: обе стороны заняты одновременно.</summary>
    [Theory, InlineData(SslProtocols.Tls12), InlineData(SslProtocols.Tls13)]
    public async Task Data_flows_both_ways_at_once(SslProtocols version)
    {
        await using var server = new TestServer(Certificates.Good, Echo, version);
        using var stream = await Client(server).ConnectAsync(TestCertificates.Host, 443, Token);
        var data = RandomNumberGenerator.GetBytes(3_000_000);
        var writing = stream.WriteAsync(data, 0, data.Length, Token);
        var received = new byte[data.Length];
        await stream.ReadExactlyAsync(received, Token);
        await writing;
        Assert.Equal(SHA256.HashData(data), SHA256.HashData(received));
    }

    [Fact]
    public async Task Many_connections_work_at_once()
    {
        await using var server = new TestServer(Certificates.Good, Echo);
        var client = Client(server);
        await Task.WhenAll(Enumerable.Range(0, 40).Select(async i =>
        {
            using var stream = await client.ConnectAsync(TestCertificates.Host, 443, Token);
            for (var n = 0; n < 5; n++)
            {
                var data = RandomNumberGenerator.GetBytes(1 + i * 700);
                Assert.Equal(data, await ExchangeAsync(stream, data, data.Length));
            }
        }));
    }

    #endregion

    #region Конец и обрыв

    [Theory, MemberData(nameof(Versions))]
    public async Task Honest_end_differs_from_a_cut(SslProtocols version)
    {
        async Task Send(SslStream stream, bool isHonest)
        {
            await stream.WriteAsync(new byte[1000]);
            if (isHonest)
                await stream.ShutdownAsync();
        }
        foreach (var isHonest in new[] { true, false })
        {
            await using var server = new TestServer(Certificates.Good, (stream, _) => Send(stream, isHonest), version);
            using var stream = await Client(server).ConnectAsync(TestCertificates.Host, 443, Token);
            await stream.ReadExactlyAsync(new byte[1000], Token);
            if (isHonest)
            {
                Assert.Equal(0, await stream.ReadAsync(new byte[10], Token));
                Assert.Equal(0, await stream.ReadAsync(new byte[10], Token));
            }
            else
                Assert.Equal(TlsError.ConnectionLost, (await Assert.ThrowsAsync<TlsException>(() => stream.ReadAsync(new byte[10], 0, 10, Token))).Error);
        }
    }

    [Fact]
    public async Task Server_learns_that_the_client_has_finished()
    {
        var end = new TaskCompletionSource<int>();
        await using var server = new TestServer(Certificates.Good, async (stream, stop) =>
        {
            try
            {
                end.SetResult(await stream.ReadAsync(new byte[10], stop));
            }
            catch (Exception e)
            {
                end.SetException(e);
            }
        });
        (await Client(server).ConnectAsync(TestCertificates.Host, 443, Token)).Dispose();
        Assert.Equal(0, await end.Task.WaitAsync(TimeSpan.FromSeconds(10), Token));
    }

    [Fact]
    public async Task Closing_interrupts_reading()
    {
        await using var server = new TestServer(Certificates.Good, Silence);
        var stream = await Client(server).ConnectAsync(TestCertificates.Host, 443, Token);
        var reading = stream.ReadAsync(new byte[10], 0, 10, Token);
        await Task.Delay(100, Token);
        stream.Dispose();
        await Assert.ThrowsAnyAsync<Exception>(() => reading.WaitAsync(TimeSpan.FromSeconds(10), Token));
        stream.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => stream.ReadAsync(new byte[10], 0, 10, Token));
    }

    static Task Silence(SslStream stream, CancellationToken stop) => Task.Delay(-1, stop);

    /// <summary>Любой испорченный байт либо обнаруживается, либо ни на что не влияет: неверных данных не бывает.</summary>
    [Theory, MemberData(nameof(Versions))]
    public async Task Spoiled_data_is_never_accepted(SslProtocols version)
    {
        var data = RandomNumberGenerator.GetBytes(3000);
        await using var server = new TestServer(Certificates.Good, async (stream, stop) =>
        {
            await stream.WriteAsync(data, stop);
            await stream.ShutdownAsync();
            Assert.Equal(0, await stream.ReadAsync(new byte[1], stop)); // клиент прощается первым
        }, version);
        var random = new Random(7);
        int spoiled = 0, whole = 0;
        await Parallel.ForEachAsync(Enumerable.Range(0, 150).Select(_ => (random.Next(4800), 1 + random.Next(255))), Token, async (change, _) =>
        {
            var platform = new PcPlatform { Redirect = server.Address, Wrap = transport => new BadTransport(transport) { SpoiledByte = change.Item1, Change = (byte)change.Item2 } };
            var own = new TlsClient(platform, new() { Roots = Certificates.RootPem, ConnectTimeout = TimeSpan.FromSeconds(1), IdleTimeout = TimeSpan.FromSeconds(1) });
            try
            {
                using var stream = await own.ConnectAsync(TestCertificates.Host, 443, Token);
                var received = new MemoryStream();
                await stream.CopyToAsync(received, Token);
                Assert.Equal(data, received.ToArray());
                Interlocked.Increment(ref whole);
            }
            catch (TlsException)
            {
                Interlocked.Increment(ref spoiled);
            }
        });
        Assert.InRange(spoiled, 75, 150); // байт за концом передачи ничего не портит
        Assert.Equal(150, spoiled + whole);
    }

    [Fact]
    public async Task Server_without_tls_is_an_error()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _platform.Redirect = (IPEndPoint)listener.LocalEndpoint;
        var client = new TlsClient(_platform, new() { Roots = Certificates.RootPem, ConnectTimeout = TimeSpan.FromSeconds(10) });
        foreach (var answer in new[] { "HTTP/1.1 400 Bad Request\r\n\r\n", "", new string('\x16', 5000) })
        {
            var connecting = client.ConnectAsync(TestCertificates.Host, 443, Token);
            using (var other = await listener.AcceptTcpClientAsync(Token))
            {
                Assert.NotEqual(0, await other.GetStream().ReadAsync(new byte[2000], Token));
                await other.GetStream().WriteAsync(Encoding.Latin1.GetBytes(answer), Token);
            }
            Assert.Contains((await ErrorOf(connecting)).Error, new[] { TlsError.ProtocolError, TlsError.ConnectionLost });
        }
        listener.Stop();
        Assert.Equal(TlsError.ConnectionFailed, (await ErrorOf(client.ConnectAsync(TestCertificates.Host, 443, Token))).Error);
    }

    #endregion

    #region Время и отмена

    [Fact]
    public async Task Silent_server_does_not_hang_the_client()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(); // соединение примет система, а отвечать никто не станет
        _platform.Redirect = (IPEndPoint)listener.LocalEndpoint;
        var watch = Stopwatch.StartNew();
        var client = new TlsClient(_platform, new() { Roots = Certificates.RootPem, ConnectTimeout = TimeSpan.FromMilliseconds(300) });
        Assert.Equal(TlsError.Timeout, (await ErrorOf(client.ConnectAsync(TestCertificates.Host, 443, Token))).Error);
        Assert.InRange(watch.ElapsedMilliseconds, 200, 5000);

        using var stop = new CancellationTokenSource(200);
        client = new(_platform, new() { Roots = Certificates.RootPem });
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ConnectAsync(TestCertificates.Host, 443, stop.Token));
        Assert.Equal(stop.Token, error.CancellationToken);
        listener.Stop();
    }

    [Fact]
    public async Task Silence_after_the_handshake_is_limited_too()
    {
        await using var server = new TestServer(Certificates.Good, Silence);
        using (var stream = await Client(server, o => o.IdleTimeout = TimeSpan.FromMilliseconds(300)).ConnectAsync(TestCertificates.Host, 443, Token))
        {
            Assert.Equal(TlsError.Timeout, (await Assert.ThrowsAsync<TlsException>(() => stream.ReadAsync(new byte[10], 0, 10, Token))).Error);
            // Дальше соединением пользоваться нельзя: что с ним, неизвестно.
            Assert.Equal(TlsError.ConnectionLost, (await Assert.ThrowsAsync<TlsException>(() => stream.WriteAsync(new byte[10], 0, 10, Token))).Error);
        }
        using (var stream = await Client(server).ConnectAsync(TestCertificates.Host, 443, Token))
        {
            using var stop = new CancellationTokenSource(200);
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream.ReadAsync(new byte[10], 0, 10, stop.Token));
            Assert.Equal(stop.Token, error.CancellationToken);
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(server).ConnectAsync(TestCertificates.Host, 443, new(true)));
    }

    #endregion

    /// <summary>Соединение, в котором данные режутся на куски или портятся.</summary>
    sealed class BadTransport(ITlsTransport transport) : ITlsTransport
    {
        public Func<int> MaxPiece = () => int.MaxValue;
        public int SpoiledByte = -1;
        public byte Change;
        int _position;

        public async Task<int> ReadAsync(byte[] buffer, CancellationToken cancellation)
        {
            var piece = new byte[Math.Min(buffer.Length, MaxPiece())];
            var read = await transport.ReadAsync(piece, cancellation);
            if (SpoiledByte >= _position && SpoiledByte < _position + read)
                piece[SpoiledByte - _position] ^= Change;
            _position += read;
            piece.AsSpan(0, read).CopyTo(buffer);
            return read;
        }

        public async Task WriteAsync(byte[] buffer, int count, CancellationToken cancellation)
        {
            for (var sent = 0; sent < count;)
            {
                var piece = buffer.AsSpan(sent, Math.Min(count - sent, MaxPiece())).ToArray();
                await transport.WriteAsync(piece, piece.Length, cancellation);
                sent += piece.Length;
            }
        }

        public void Dispose() => transport.Dispose();
    }
}
