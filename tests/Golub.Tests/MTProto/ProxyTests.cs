using System.Diagnostics;
using System.Numerics;
using Golub.MTProto;

namespace Golub.Tests;

public sealed class ProxyTests : ClientFixture
{
    const string Hex = "00112233445566778899aabbccddeeff";
    static readonly byte[] Key = Convert.FromHexString(Hex);

    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly FakeProxy _proxy;

    public ProxyTests()
    {
        _proxy = new FakeProxy(Server);
        Sockets = _proxy;
    }

    public override void Dispose()
    {
        base.Dispose();
        Assert.Empty(_proxy.Violations);
    }

    static string TlsSecret(string domain) => "ee" + Hex + Convert.ToHexStringLower(System.Text.Encoding.ASCII.GetBytes(domain));

    /// <summary>Настраивает имитацию под вид прокси и возвращает то, что ввёл бы пользователь.</summary>
    Proxy SetUp(string kind)
    {
        Server.AllowsPlain = kind == "простой";
        _proxy.Key = kind.StartsWith("SOCKS") ? null : Key;
        _proxy.Domain = kind == "под сайт" ? "www.example.com" : null;
        if (kind == "SOCKS5 с паролем")
            (_proxy.User, _proxy.Password) = ("Анна", "п@роль&=");
        _proxy.IsNamed = _proxy.User != null;
        return kind switch
        {
            "SOCKS5" => Proxy.Socks5(FakeProxy.Host, FakeProxy.Port),
            "SOCKS5 с паролем" => Proxy.Socks5(FakeProxy.Host, FakeProxy.Port, _proxy.User, _proxy.Password),
            "простой" => Proxy.MtProto(FakeProxy.Host, FakeProxy.Port, Hex),
            "с заполнением" => Proxy.MtProto(FakeProxy.Host, FakeProxy.Port, "dd" + Hex),
            _ => Proxy.MtProto(FakeProxy.Host, FakeProxy.Port, TlsSecret(_proxy.Domain)),
        };
    }

    [Theory]
    [InlineData("SOCKS5")]
    [InlineData("SOCKS5 с паролем")]
    [InlineData("простой")]
    [InlineData("с заполнением")]
    [InlineData("под сайт")]
    public async Task Everything_goes_through_the_proxy(string kind)
    {
        var proxy = SetUp(kind);
        var client = NewClient();
        client.Proxy = proxy;
        await Task.WhenAll(Enumerable.Range(1, 200).Select(n => Call(client, n)));
        Server.DropConnections();
        await Task.WhenAll(Enumerable.Range(201, 200).Select(n => Call(client, n)));
        AssertExecutedOnce(Enumerable.Range(1, 400));
        Assert.Equal(0, _proxy.Direct);
        Assert.True(_proxy.Accepted >= 2);
        Assert.InRange(await client.CheckProxyAsync(proxy, Token), TimeSpan.Zero, TimeSpan.FromSeconds(5));
        if (_proxy.Key != null)
            Assert.All(_proxy.DataCenters, dc => Assert.Equal(2, dc));
    }

    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 10003)]
    public async Task Proxy_is_told_the_data_center(bool isTest, int expected)
    {
        IsTest = isTest;
        var proxy = SetUp("с заполнением");
        Store.MainDc = expected % 10000;
        var client = NewClient();
        client.Proxy = proxy;
        await Call(client, 1);
        Assert.Equal([expected], _proxy.DataCenters);
    }

    [Fact]
    public async Task Proxy_can_be_changed_at_any_moment()
    {
        var client = NewClient();
        await Call(client, 1);
        Assert.Equal((1, 0), (_proxy.Direct, _proxy.Accepted));
        client.Proxy = SetUp("под сайт");
        await Call(client, 2);
        Assert.Equal((1, 1), (_proxy.Direct, _proxy.Accepted));
        client.Proxy = SetUp("под сайт"); // тот же самый: соединение не рвётся
        await Call(client, 3);
        Assert.Equal((1, 1), (_proxy.Direct, _proxy.Accepted));
        client.Proxy = null;
        await Call(client, 4);
        Assert.Equal((2, 1), (_proxy.Direct, _proxy.Accepted));
        AssertExecutedOnce(1, 2, 3, 4);
    }

    [Theory]
    [InlineData("SOCKS5")]
    [InlineData("под сайт")]
    public async Task Hung_proxy_is_dropped_at_once(string kind)
    {
        Timings.ConnectTimeout = TimeSpan.FromSeconds(60);
        _proxy.IsSilent = true;
        var client = NewClient();
        client.Proxy = SetUp(kind);
        var call = Call(client, 1);
        await Until(() => _proxy.Accepted == 1);
        var time = Stopwatch.StartNew();
        client.Proxy = null;
        await call;
        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        AssertExecutedOnce(1);
    }

    [Fact]
    public async Task Wrong_phone_clock_does_not_matter_once_telegram_told_the_time()
    {
        PhoneClockError = TimeSpan.FromHours(-7);
        var client = NewClient();
        await Call(client, 1);
        client.Proxy = SetUp("под сайт");
        await Call(client, 2);
        Assert.Equal((1, 1), (_proxy.Direct, _proxy.Accepted));
    }

    [Fact]
    public async Task Paused_client_does_not_connect_after_a_change()
    {
        var client = NewClient();
        await Call(client, 1);
        client.Pause();
        client.Proxy = SetUp("SOCKS5");
        var call = Call(client, 2);
        await Task.Delay(200, Token);
        Assert.Equal(0, _proxy.Accepted);
        client.Reconnect();
        await call;
        Assert.Equal((1, 1), (_proxy.Direct, _proxy.Accepted));
    }

    async Task<ProxyError> Fail(Proxy proxy) => (await Assert.ThrowsAsync<ProxyException>(() => NewClient().CheckProxyAsync(proxy, Token))).Reason;

    [Fact]
    public async Task Check_explains_what_is_wrong()
    {
        Timings.ConnectTimeout = TimeSpan.FromMilliseconds(300);
        SetUp("SOCKS5 с паролем");
        Assert.Equal(ProxyError.WrongLogin, await Fail(Proxy.Socks5(FakeProxy.Host, FakeProxy.Port)));
        Assert.Equal(ProxyError.WrongLogin, await Fail(Proxy.Socks5(FakeProxy.Host, FakeProxy.Port, "Анна", "нет")));
        _proxy.User = null;
        _proxy.SocksAnswer = 4;
        Assert.Equal(ProxyError.NoTelegram, await Fail(Proxy.Socks5(FakeProxy.Host, FakeProxy.Port)));

        var other = "ffeeddccbbaa99887766554433221100";
        SetUp("под сайт");
        Assert.Equal(ProxyError.WrongSecret, await Fail(Proxy.MtProto(FakeProxy.Host, FakeProxy.Port, TlsSecret("www.example.com").Replace(Hex, other))));
        SetUp("с заполнением");
        await Assert.ThrowsAsync<TimeoutException>(() => NewClient().CheckProxyAsync(Proxy.MtProto(FakeProxy.Host, FakeProxy.Port, "dd" + other), Token));

        // Прокси жив, а Telegram за ним — нет.
        Server.IsSilent = true;
        await Assert.ThrowsAsync<TimeoutException>(() => NewClient().CheckProxyAsync(SetUp("с заполнением"), Token));
        _proxy.IsSilent = true;
        await Assert.ThrowsAsync<TimeoutException>(() => NewClient().CheckProxyAsync(SetUp("под сайт"), Token));
        Assert.Equal(0, _proxy.Direct);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(182)]
    public async Task Greeting_has_the_right_length_for_any_site(int length)
    {
        SetUp("под сайт");
        _proxy.Domain = new string('a', length);
        await NewClient().CheckProxyAsync(Proxy.MtProto(FakeProxy.Host, FakeProxy.Port, TlsSecret(_proxy.Domain)), Token);
    }

    [Fact]
    public void Key_in_the_greeting_lies_on_the_curve()
    {
        var p = BigInteger.Pow(2, 255) - 19;
        for (var i = 0; i < 20; i++)
        {
            var x = new BigInteger(TlsDisguise.CreatePublicKey(new TestCrypto()), isUnsigned: true);
            Assert.True(x < p);
            var right = (BigInteger.ModPow(x, 3, p) + 486662 * BigInteger.ModPow(x, 2, p) + x) % p;
            var root = BigInteger.ModPow(right, (p + 3) / 8, p);
            Assert.Contains(root * root % p, new[] { right, p - right }.Select(v => v % p));
            Assert.Equal(1, BigInteger.ModPow(right, (p - 1) / 2, p));
        }
    }

    [Theory]
    [InlineData("tg://proxy?server=1.2.3.4&port=443&secret=" + Hex, "https://t.me/proxy?server=1.2.3.4&port=443&secret=" + Hex)]
    [InlineData("https://t.me/proxy?server=a.example&port=8443&secret=dd" + Hex, "https://t.me/proxy?server=a.example&port=8443&secret=dd" + Hex)]
    [InlineData(" t.me/proxy?port=443&secret=7gARIjNEVWZ3iJmqu8zd7v93d3cuZXhhbXBsZS5jb20&server=a.example ", "https://t.me/proxy?server=a.example&port=443&secret=7gARIjNEVWZ3iJmqu8zd7v93d3cuZXhhbXBsZS5jb20")]
    [InlineData("https://telegram.me/socks?server=a.example&port=1080", "https://t.me/socks?server=a.example&port=1080")]
    [InlineData("tg://socks?server=a.example&port=1080&user=me&pass=a%26b%3D", "https://t.me/socks?server=a.example&port=1080&user=me&pass=a%26b%3D")]
    [InlineData("tg://proxy?server=a.example&port=443", null)]
    [InlineData("tg://proxy?server=a.example&port=443&secret=0011", null)]
    [InlineData("tg://proxy?server=a.example&port=443&secret=aa" + Hex, null)]
    [InlineData("tg://proxy?server=a.example&port=443&secret=ee" + Hex, null)]
    [InlineData("tg://proxy?server=a.example&port=443&secret=***", null)]
    [InlineData("tg://proxy?server=a.example&port=70000&secret=" + Hex, null)]
    [InlineData("tg://proxy?server=a%20b&port=443&secret=" + Hex, null)]
    [InlineData("https://example.com/proxy?server=a.example&port=443&secret=" + Hex, null)]
    [InlineData("https://t.me/durov", null)]
    [InlineData("a.example:443", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Links_are_understood(string link, string expected)
    {
        var proxy = Proxy.Parse(link);
        Assert.Equal(expected, proxy?.ToLink());
        if (proxy != null)
            Assert.Equal(proxy, Proxy.Parse(proxy.ToLink()));
    }

    [Fact]
    public void Base64_and_hex_secrets_mean_the_same()
    {
        var link = Proxy.MtProto("a.example", 443, "7gARIjNEVWZ3iJmqu8zd7v93d3cuZXhhbXBsZS5jb20");
        var hex = Proxy.MtProto("a.example", 443, TlsSecret("www.example.com"));
        Assert.Equal(("www.example.com", true), (link.Domain, link.IsPadded));
        Assert.Equal((hex.Domain, Convert.ToHexString(hex.Key)), (link.Domain, Convert.ToHexString(link.Key)));
    }
}
