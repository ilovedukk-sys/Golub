using System.Text;
using System.Xml.Linq;
using Golub.Client;
using Golub.Screens;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

[Collection(nameof(LanguageCollection))]
public sealed class UnreadTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly PeerId _anna, _group, _channel;

    public UnreadTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        Telegram.AddUser(102, "Борис");
        _group = Telegram.AddGroup(201, "Группа");
        _channel = Telegram.AddChannel(301, "Канал");
        ((Channel)Telegram.Groups[_channel]).Megagroup = false;
        ((Channel)Telegram.Groups[_channel]).Broadcast = true;
    }

    /// <summary>Приложение закрыто, работает только фоновая задача.</summary>
    Task<Unread> CheckAsync() => UnreadCheck.RunAsync(NewOptions(), Secrets, Token);

    static string[] Show(Unread unread) =>
        [$"всего {unread.Count}", .. unread.Chats.Select(c => $"{c.Chat.Title}: {Texts.Describe(unread.Names, c.Chat.LastMessage)} {c.Count}{(c.IsLastNew ? " новое" : "")}")];

    [Fact]
    public async Task Check_sees_the_same_as_the_app()
    {
        Telegram.Receive(_anna, "раз");
        Telegram.Receive(_anna, "два");
        Telegram.Receive(_group, "Вас зовут", from: 102, mentioned: true);
        Telegram.Receive(_group, "и ещё", from: 102);
        Telegram.Receive(_channel, "новости");
        Telegram.Receive(PeerId.User(102), "прочитано");
        Telegram.ReadInbox(PeerId.User(102), Telegram[PeerId.User(102)].Top.Id());
        Telegram.Pin(_group, true);
        var client = await LogInAsync();
        await client.SetMutedAsync(_group, true, Token);
        string[] expected = ["всего 4", "Канал: новости 1 новое", "Группа: и ещё 1", "Анна: два 2 новое"];
        Assert.Equal(expected, Show(client.GetUnread()));

        await client.CloseAsync();
        var keys = Secrets.Files["keys"];
        Server.Salt++; // соль сервера меняется каждые полчаса, и у закрытого приложения она всегда старая
        Assert.Equal(expected, Show(await CheckAsync()));
        Assert.Same(keys, Secrets.Files["keys"]);
        Assert.Equal(4, Server.Calls.Count(c => c.Session == Server.Calls[^1].Session && c.IsWithoutUpdates));
    }

    [Fact]
    public async Task Check_does_not_take_updates_from_the_app()
    {
        var client = await LogInAsync();
        await CheckAsync();
        Telegram.Receive(_anna, "привет");
        await Synced(client);
        Assert.Equal(1, client.GetUnread().Count);
    }

    [Fact]
    public async Task Common_notification_settings_are_respected()
    {
        Telegram.Receive(_channel, "новости");
        Telegram.Receive(_anna, "привет");
        Telegram.NotifyDefaults[2] = new() { MuteUntil = int.MaxValue };
        var client = await LogInAsync();
        await Until(() => client.GetUnread().Count == 1);
        Assert.Equal(1, (await CheckAsync()).Count);

        Telegram.SetNotifyDefaults(new NotifyUsers(), new() { MuteUntil = int.MaxValue });
        await Until(() => client.GetUnread().Count == 0);
        Assert.Equal(0, (await CheckAsync()).Count);

        await client.SetMutedAsync(_channel, false, Token); // своя настройка важнее общей
        Assert.Equal(1, client.GetUnread().Count);
        Assert.Equal(1, (await CheckAsync()).Count);

        Server.RefuseConnections = int.MaxValue;
        client = await ReopenAsync(client);
        Assert.Equal(1, client.GetUnread().Count); // без связи помнит прошлое
        Assert.True(client.IsSyncing); // и по этому видно, что плитку обновлять рано
    }

    [Fact]
    public async Task Tells_only_about_the_new()
    {
        var client = await LogInAsync();
        Assert.Equal(0, new Alerts(client.GetUnread(), 0).Since); // чатов ещё нет
        Telegram.Receive(_anna, "старое");
        await Synced(client);
        await client.CloseAsync();
        var first = new Alerts(client.GetUnread(), 0);
        Assert.Empty(first.News); // ещё не с чем сравнить
        var known = first.Since;
        Assert.Empty(new Alerts(await CheckAsync(), known).News);

        Telegram.Receive(_anna, "новое");
        Telegram.Receive(_group, "Вас\nзовут", from: 102);
        Telegram.Receive(_channel, "тихо").Silent = true;
        Telegram.NotifyDefaults[1] = new() { ShowPreviews = false };
        var alerts = new Alerts(await CheckAsync(), known);
        Assert.Equal(["Анна (2): новое", "Группа: новое сообщение", "Канал: Анна: тихо, без звука, всплывает"],
            alerts.News.Select(n => $"{n.Title}: {n.Text}{(n.IsSilent ? ", без звука" : "")}{(n.PopsUp ? ", всплывает" : "")}"));
        Assert.Equal((4, "Канал|Анна: тихо|Группа: новое сообщение"), (alerts.Count, string.Join("|", alerts.Lines)));

        Telegram.Receive(_anna, "моё с другого устройства", from: FakeTelegram.SelfId);
        Telegram.ReadInbox(_group, Telegram[_group].Top.Id());
        alerts = new Alerts(await CheckAsync(), known);
        Assert.Equal([_channel], alerts.News.Select(n => n.Chat));
        Telegram.ReadInbox(_anna, Telegram[_anna].Top.Id());
        Telegram.ReadInbox(_channel, Telegram[_channel].Top.Id());
        alerts = new Alerts(await CheckAsync(), known);
        Assert.Equal((0, 0, 0), (alerts.Count, alerts.Lines.Count, alerts.News.Count));

        known = alerts.Since;
        Telegram.Delete(_channel, [.. Telegram[_channel].Messages.Keys]);
        Telegram.Delete(_group, [.. Telegram[_group].Messages.Keys]);
        Telegram.Delete(_anna, Telegram[_anna].Top.Id());
        Assert.Equal(known, new Alerts(await CheckAsync(), known).Since);
    }

    [Fact]
    public async Task Muted_chat_tells_only_about_mentions()
    {
        var client = await LogInAsync();
        await client.SetMutedAsync(_group, true, Token);
        Telegram.Receive(_group, "болтовня", from: 102);
        Assert.Empty((await CheckAsync()).Chats);
        Telegram.Receive(_group, "Вас зовут", from: 102, mentioned: true);
        Assert.Equal(["всего 1", "Группа: Вас зовут 1 новое"], Show(await CheckAsync()));
    }

    [Fact]
    public async Task Only_the_latest_chats_are_announced()
    {
        await LogInAsync();
        for (var i = 0; i < 40; i++)
            Telegram.Receive(Telegram.AddUser(1000 + i, $"Человек {i}"), "привет");
        var alerts = new Alerts(await CheckAsync(), 1);
        Assert.Equal(["Человек 35", "Человек 36", "Человек 37", "Человек 38", "Человек 39"], alerts.News.Select(n => n.Title));
        Assert.Equal([false, false, false, false, true], alerts.News.Select(n => n.PopsUp));
        Assert.Equal(30, alerts.Count); // дальше тридцати чатов проверка не смотрит
    }

    [Fact]
    public async Task Any_text_fits_into_a_notification()
    {
        await LogInAsync();
        var nasty = Telegram.AddUser(500, "<b>&\"Имя'\u0001\uFFFF" + new string('я', 100));
        Telegram.Receive(nasty, "]]></text>\0\uD83D 😀" + string.Concat(Enumerable.Repeat("😀", 200)));
        Telegram.Receive(_anna, "a & b");
        var alerts = new Alerts(await CheckAsync(), 1);
        var tile = XDocument.Parse(NotificationXml.Tile(alerts));
        Assert.Equal(["Анна", "a & b"], tile.Descendants("text").Select(t => t.Value).Take(2));
        Assert.Equal("2", XDocument.Parse(NotificationXml.Badge(alerts)).Root.Attribute("value").Value);
        Assert.InRange(Encoding.UTF8.GetByteCount(NotificationXml.Tile(alerts)), 1, 5000);
        Assert.All(tile.Descendants("image"), image => Assert.True(File.Exists(AssetOf(image.Attribute("src").Value)), image.ToString()));
        var toast = XDocument.Parse(NotificationXml.Toast(alerts.News[0]));
        Assert.StartsWith("<b>&\"Имя'яяя", toast.Descendants("text").First().Value);
        Assert.StartsWith("]]></text>\uFFFD 😀😀", toast.Descendants("text").Last().Value);
        Assert.EndsWith("😀…", toast.Descendants("text").Last().Value);
        Assert.Equal(nasty, NotificationXml.ChatOf(toast.Root.Attribute("launch").Value));
        Assert.All(["", null, "chat=", "chat=x", "123"], arguments => Assert.True(NotificationXml.ChatOf(arguments).IsEmpty));
    }

    static string AssetOf(string address)
    {
        var folder = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(folder, "src")))
            folder = Path.GetDirectoryName(folder);
        return Path.Combine(folder, "src", "Golub.App", address["ms-appx:///".Length..].Replace(".png", ".scale-240.png"));
    }

    [Theory, InlineData(9, "Small1", "Medium1"), InlineData(10, "Small2", "Medium2"), InlineData(120, "Small3", "Medium3")]
    public async Task The_longer_the_number_the_narrower_the_dove(int count, string small, string medium)
    {
        for (var i = 0; i < count; i++)
            Telegram.Receive(_anna, "сообщение " + i);
        await LogInAsync();
        var images = XDocument.Parse(NotificationXml.Tile(new Alerts(await CheckAsync(), 1))).Descendants("image").Select(i => i.Attribute("src").Value).ToList();
        Assert.Equal([$"ms-appx:///Assets/Dove{small}.png", $"ms-appx:///Assets/Dove{medium}.png", "ms-appx:///Assets/DoveMedium1.png"], images);
        Assert.All(images, image => Assert.True(File.Exists(AssetOf(image)), image));
    }

    [Fact]
    public async Task Without_an_account_there_is_nothing_to_check()
    {
        Assert.Null(await CheckAsync());
        Assert.Empty(Server.Calls);

        await (await LogInAsync()).CloseAsync();
        var keys = Secrets.Files["keys"];
        Telegram.Override = call => call.Method == MessagesGetDialogs.TLId ? new RpcErrorObject(401, "SESSION_REVOKED") : null;
        Assert.Null(await CheckAsync());
        Telegram.Override = _ => null;
        Server.ForgetKeys();
        Assert.Null(await CheckAsync());
        Assert.Same(keys, Secrets.Files["keys"]); // выйти из аккаунта должно само приложение
    }

    [Fact]
    public async Task Check_gives_up_in_time()
    {
        await (await LogInAsync()).CloseAsync();
        Server.RefuseConnections = int.MaxValue;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        stop.CancelAfter(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => UnreadCheck.RunAsync(NewOptions(), Secrets, stop.Token));
    }
}
