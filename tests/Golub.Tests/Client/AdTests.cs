using Golub.Client;
using Golub.Screens;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

[Collection(nameof(LanguageCollection))]
public sealed class AdTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly UiThread _ui = new();
    readonly PeerId _channel, _bot, _group, _anna;

    public AdTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        _bot = Telegram.AddUser(103, "Бот");
        (Telegram.Users[103].Bot, Telegram.Users[103].BotInfoVersion) = (true, 1);
        _group = Telegram.AddChannel(302, "Супергруппа");
        _channel = Telegram.AddChannel(301, "Канал");
        ((Channel)Telegram.Groups[_channel]).Megagroup = false;
        ((Channel)Telegram.Groups[_channel]).Broadcast = true;
        foreach (var chat in new[] { _anna, _bot, _group, _channel })
        {
            Telegram.Receive(chat, "пост");
            Telegram.Ads[chat] = Ad(1, "https://example.com/buy");
        }
    }

    static SponsoredMessage Ad(byte id, string url) => new()
    {
        RandomId = [id], Url = url, Title = "Лавка", Message = "Купите слона", ButtonText = "ОТКРЫТЬ", CanReport = true, SponsorInfo = "ООО «Слон»", AdditionalInfo = "ИНН 1",
        Entities = [new MessageEntityBold { Offset = 0, Length = 6 }],
    };

    ChatScreen Open(TelegramClient client, PeerId chat) => _ui.Run(() =>
    {
        var screen = new ChatScreen(client, chat);
        _ = screen.OpenAsync();
        return screen;
    });

    string[] Report => Server.Locked(() => Telegram.AdLog.ToArray());
    int Requests => Server.Locked(() => Telegram.Methods.Count(m => m == MessagesGetSponsoredMessages.TLId));

    [Fact]
    public async Task Ad_is_shown_only_where_it_must_be()
    {
        var client = await LogInAsync();
        var screen = Open(client, _channel);
        await Until(() => _ui.Run(() => screen.Ad != null && !screen.IsLoading));
        var ad = screen.Ad;
        Assert.Equal(("реклама", "Лавка", "ОТКРЫТЬ", "ООО «Слон»\n\nИНН 1", true), (ad.Label, ad.Title, ad.Button, ad.Info, ad.CanReport));
        Assert.Equal([("Купите", TextStyle.Bold), (" слона", TextStyle.None)], ad.Text.Select(t => (t.Text, t.Style)));
        Assert.Equal(["пост"], _ui.Run(() => screen.Rows.Select(r => r.PlainText).ToArray())); // среди постов её нет
        Assert.NotNull(await client.GetAdAsync(_bot, Token));
        Assert.Null(await client.GetAdAsync(_anna, Token));
        Assert.Null(await client.GetAdAsync(_group, Token));
        Assert.Equal(2, Requests);

        var again = Open(client, _channel); // пять минут сервер об этом не спрашиваем
        await Until(() => _ui.Run(() => again.Ad != null));
        Assert.Equal(2, Requests);
        Telegram.Ads.Remove(_channel);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Views_and_clicks_are_reported()
    {
        var client = await LogInAsync();
        var screen = Open(client, _channel);
        await Until(() => _ui.Run(() => screen.Ad != null));
        _ui.Run(() =>
        {
            screen.Ad.Seen();
            screen.Ad.Seen();
        });
        await Until(() => Report.Length == 1);
        _ui.Run(() => screen.Ad.Clicked(false));
        await Until(() => Report.Length == 2);
        _ui.Run(() => screen.Ad.Clicked(true));
        await Until(() => Report.Length == 3);
        Assert.Equal(["показ 1", "нажатие 1", "нажатие на вложение 1"], Report);

        await client.LogOutAsync(Token);
        _ui.Run(() => screen.Ad.Clicked(false)); // ничего не случилось
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Complaint_removes_the_ad()
    {
        var client = await LogInAsync();
        var screen = Open(client, _channel);
        await Until(() => _ui.Run(() => screen.Ad != null));
        var question = await _ui.Run(() => screen.Ad.ReportAsync(null));
        Assert.Equal("Что не так?", question.Title);
        Assert.Equal(["Обман", "Другое"], question.Options.Select(o => o.Text));
        var answer = await _ui.Run(() => screen.Ad.ReportAsync(question.Options[0]));
        Assert.Empty(answer.Options);
        Assert.True(answer.IsAccepted);
        Assert.False(question.IsAccepted);
        Assert.StartsWith("Спасибо", answer.Title);
        _ui.Run(screen.HideAd);
        Assert.Null(screen.Ad);
        Assert.Null(await client.GetAdAsync(_channel, Token));
        Assert.Equal(["жалоба 1: ", "жалоба 1: 2"], Report);
    }

    [Theory]
    [InlineData("https://example.com/x", true, null, 0)]
    [InlineData("https://t.me/shop", false, "shop", 0)]
    [InlineData("https://t.me/shop/15", false, "shop", 15)]
    [InlineData("https://t.me/+AbCd", false, null, 0)]
    [InlineData("https://fragment.com/x", false, null, 0)]
    [InlineData("https://sub.telegram.org/x", false, null, 0)]
    [InlineData("https://nottelegram.org/x", true, null, 0)]
    [InlineData("https://t.me.evil.com/x", true, null, 0)]
    public async Task Unknown_sites_need_a_question(string url, bool needsQuestion, string username, int message)
    {
        Telegram.Ads[_channel] = Ad(1, url);
        var client = await LogInAsync();
        var screen = Open(client, _channel);
        await Until(() => _ui.Run(() => screen.Ad != null));
        var target = screen.Ad.Target;
        Assert.Equal((needsQuestion, username, message), (AdRow.NeedsQuestion(target), target.Username, target.MessageId));
    }

    [Fact]
    public async Task Dangerous_address_is_not_opened()
    {
        Telegram.Ads[_channel] = Ad(1, "ms-settings:reset");
        var client = await LogInAsync();
        var screen = Open(client, _channel);
        await Until(() => _ui.Run(() => screen.Ad != null));
        Assert.Null(screen.Ad.Target);
    }

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
    }
}
