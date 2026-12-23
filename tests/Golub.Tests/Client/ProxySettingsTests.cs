using Golub.Client;
using Golub.MTProto;
using Golub.Screens;
using Golub.TL.Api;

namespace Golub.Tests;

[Collection(nameof(LanguageCollection))]
public sealed class ProxySettingsTests : TelegramFixture
{
    const string Secret = "dd00112233445566778899aabbccddeeff";
    static readonly string Address = $"{FakeProxy.Host}:{FakeProxy.Port}";
    static readonly string Link = $"https://t.me/proxy?server={FakeProxy.Host}&port={FakeProxy.Port}&secret={Secret}";

    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly UiThread _ui = new();
    readonly FakeHost _host = new();
    readonly FakeProxy _proxy;
    readonly PeerId _anna;

    public ProxySettingsTests()
    {
        _proxy = new FakeProxy(Server) { Key = Convert.FromHexString(Secret[2..]) };
        Sockets = _proxy;
        _anna = Telegram.AddUser(101, "Анна");
        Telegram.Receive(_anna, "привет");
    }

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
        Assert.Empty(_proxy.Violations);
        Assert.True(_host.IsDone);
    }

    async Task<ProxySettings> OpenSectionAsync(TelegramClient client)
    {
        var section = _ui.Run(() => new ProxySettings(client, _host));
        await _ui.Run(section.OpenAsync);
        Assert.Null(section.Error);
        return section;
    }

    async Task Tap(SettingsSection section, string title)
    {
        var item = _ui.Run(() => section.Items.First(i => i.Title == title));
        await _ui.Run(() => section.ActivateAsync(item));
        Assert.Null(section.Error);
    }

    string ValueOf(SettingsSection section, string title) => _ui.Run(() => section.Items.First(i => i.Title == title).Value);

    [Fact]
    public async Task Proxy_is_set_up_before_login_and_survives_everything()
    {
        var client = await OpenAsync();
        var section = await OpenSectionAsync(client);
        Assert.Equal(["добавить прокси", Texts.ProxyNote], _ui.Run(() => section.Items.Select(i => i.Title).ToList()));
        _host.Answer(Link);
        await Tap(section, "добавить прокси");
        Assert.Matches(@"^MTProto · включён · работает, \d+ мс$", ValueOf(section, Address));
        Assert.True(_ui.Run(() => section.Items[0].IsOn));

        // Вход, обычная работа и перезапуск: ни одного соединения напрямую.
        await client.Login.SendCodeAsync("+7 (999) 000-00-00", Token);
        Assert.IsType<LoggedInStep>(await client.Login.CheckCodeAsync(Telegram.Code, Token));
        await Synced(client);
        client = await ReopenAsync(client);
        Telegram.Receive(_anna, "ещё");
        await Synced(client);
        Assert.Equal(Address, client.Proxies.Active.ToString());

        // Фоновая проверка идёт тем же путём.
        await client.CloseAsync();
        var before = _proxy.Accepted;
        Assert.Equal(2, (await UnreadCheck.RunAsync(NewOptions(), Secrets, Token)).Count);
        Assert.True(_proxy.Accepted > before);

        client = await OpenAsync();
        await client.LogOutAsync(Token);
        await Until(() => !client.IsLoggedIn);
        client = await ReopenAsync(client);
        Assert.Equal(Address, client.Proxies.Active.ToString());
        Assert.Equal(0, _proxy.Direct);
    }

    [Fact]
    public async Task Proxies_are_added_by_hand_switched_and_removed()
    {
        Timings.ConnectTimeout = TimeSpan.FromMilliseconds(500);
        var client = await LogInAsync();
        var direct = _proxy.Direct;
        var section = await OpenSectionAsync(client);

        // Ошибки исправляются на месте.
        _host.Answer("ерунда", Address);
        _host.Choose("MTProto");
        _host.Answer("0011", Secret);
        await Tap(section, "добавить прокси");
        Assert.Contains("добавить прокси|ерунда|" + Texts.ProxyAddressWrong, _host.Log);
        Assert.Contains("секрет|0011|" + Texts.ProxySecretWrong, _host.Log);
        Telegram.Receive(_anna, "через прокси");
        await Synced(client);
        Assert.Equal(direct, _proxy.Direct);

        // Второй не отвечает: он другого вида. Первый остаётся в списке.
        _host.Answer(Address);
        _host.Choose("SOCKS5");
        _host.Answer("user", "p&ss");
        await Tap(section, "добавить прокси");
        Assert.Equal("SOCKS5 · включён · не отвечает", ValueOf(section, Address));
        Assert.Equal([$"https://t.me/socks?server={FakeProxy.Host}&port={FakeProxy.Port}&user=user&pass=p%26ss", Link], client.Proxies.All.Select(p => p.ToLink()));

        _host.Choose("удалить");
        await Tap(section, Address);
        Assert.Null(client.Proxies.Active);
        Assert.Equal([Link], client.Proxies.All.Select(p => p.ToLink()));
        Telegram.Receive(_anna, "напрямую");
        await Synced(client);
        Assert.True(_proxy.Direct > direct);

        await Tap(section, "соединяться через прокси");
        Assert.Equal(Link, client.Proxies.Active.ToLink());
        await Tap(section, "соединяться через прокси");
        Assert.Null(client.Proxies.Active);
        _host.Choose("подключиться");
        await Tap(section, Address);
        Assert.Equal(Link, client.Proxies.Active.ToLink());
        _host.Choose("ссылка на прокси");
        _host.Answer((string)null);
        await Tap(section, Address);
        Assert.Contains($"ссылка на прокси|{Link}|{Texts.ProxyLinkNote}", _host.Log);

        // Передумать можно на любом шаге.
        _host.Answer((string)null);
        await Tap(section, "добавить прокси");
        _host.Answer(Address);
        _host.Choose(null);
        await Tap(section, "добавить прокси");
        _host.Answer(Address);
        _host.Choose("SOCKS5");
        _host.Answer((string)null);
        await Tap(section, "добавить прокси");
        Assert.Single(client.Proxies.All);
    }

    [Fact]
    public async Task Main_page_and_status_mention_the_proxy()
    {
        var client = await LogInAsync();
        var main = _ui.Run(() => new MainSettings(client, _host));
        await _ui.Run(main.OpenAsync);
        Assert.Equal("выключен", ValueOf(main, "прокси"));
        var status = _ui.Run(() => new ConnectionStatus(client));
        await Until(() => _ui.Run(() => status.Text) == null);

        _proxy.IsSilent = true;
        client.Proxies.Use(Proxy.Parse(Link));
        await Until(() => _ui.Run(() => status.Text) == "соединение через прокси…");
        await _ui.Run(main.OpenAsync);
        Assert.Equal(Address, ValueOf(main, "прокси"));
        client.Proxies.Turn(false);
        await Until(() => _ui.Run(() => status.Text) == null);
    }

    [Fact]
    public async Task Link_in_a_message_offers_the_proxy()
    {
        var client = await LogInAsync();
        var part = TextPart.Split("Жми", [new MessageEntityTextUrl { Offset = 0, Length = 3, Url = Link.Replace("https://t.me/", "tg://") }]).Single();
        Assert.True(part.IsLink);
        Assert.Null(part.Link);
        Assert.Null(part.Username);
        _host.Confirm(false);
        await _ui.Run(() => ProxySettings.OfferAsync(client, _host, part.Proxy));
        Assert.Empty(client.Proxies.All);
        _host.Confirm();
        await _ui.Run(() => ProxySettings.OfferAsync(client, _host, part.Proxy));
        Assert.Equal(Link, client.Proxies.Active.ToLink());

        // Прочие ссылки tg:// по-прежнему ни к чему не ведут.
        Assert.False(TextPart.Split("Жми", [new MessageEntityTextUrl { Offset = 0, Length = 3, Url = "tg://settings" }]).Single().IsLink);
    }

    [Fact]
    public async Task Keys_written_by_the_previous_version_still_work()
    {
        var client = await LogInAsync();
        await client.CloseAsync();
        // Раньше файл кончался на ключах, списка прокси в нём не было.
        Secrets.Files["keys"] = Secrets.Files["keys"][..^12];
        client = await OpenAsync();
        Assert.True(client.IsLoggedIn);
        Assert.Empty(client.Proxies.All);
        Assert.Null(client.Proxies.Active);
        await Synced(client);
    }
}
