using Golub.Client;
using Golub.Screens;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

[Collection(nameof(LanguageCollection))]
public sealed class ReactionTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly UiThread _ui = new();
    readonly PeerId _anna, _group, _channel;

    public ReactionTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        _group = Telegram.AddGroup(201, "Группа");
        _channel = Telegram.AddChannel(301, "Супергруппа");
        Telegram.AddReactionIcon("👍", [1]);
        Telegram.AddReactionIcon("🥰", [2]);
        Telegram.AddReactionIcon("🦄", [3], isPremium: true);
    }

    async Task<ChatScreen> OpenAsync(TelegramClient client, PeerId chat)
    {
        var screen = _ui.Run(() => new ChatScreen(client, chat));
        await _ui.Run(screen.OpenAsync);
        return screen;
    }

    string Shown(ChatScreen screen) => _ui.Run(() => screen.Rows[^1].Reactions is { } all ? string.Join(" ", all.Select(r => r.Emoji + r.Count + (r.IsChosen ? "*" : ""))) : null);

    [Fact]
    public async Task Reaction_is_set_changed_and_removed()
    {
        var message = Telegram.Receive(_anna, "привет");
        Telegram.React(_anna, message.Id, 101, false, "👍");
        var client = await LogInAsync();
        var screen = await OpenAsync(client, _anna);
        await Until(() => Shown(screen) == "👍1" && _ui.Run(() => screen.Rows[^1].Reactions[0].Picture != null));
        var icons = await _ui.Run(screen.GetReactionsAsync);
        Assert.Equal(["👍", "🥰"], icons.Select(i => i.Emoji)); // платные обычному аккаунту недоступны

        var row = _ui.Run(() => screen.Rows[^1]);
        Assert.True(_ui.Run(() => screen.CanReact(row)));
        Assert.True(await _ui.Run(() => screen.ReactAsync(row, icons[0])));
        Assert.Equal("👍2*", Shown(screen));
        Assert.True(await _ui.Run(() => screen.ReactAsync(row, icons[1])));
        Assert.Equal("👍1 🥰1*", Shown(screen));
        await Synced(client);
        Assert.Equal("👍1 🥰1*", Shown(screen));
        Assert.True(await _ui.Run(() => screen.ReactAsync(row, row.Reactions[1])));
        Assert.Equal("👍1", Shown(screen));
        Telegram.React(_anna, message.Id, 101, false);
        await Until(() => Shown(screen) == null);

        await using var picture = await client.OpenFileAsync(icons[1].Picture, null, Token);
        Assert.Equal(2, picture.ReadByte());
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Reaction_shows_at_once_and_goes_away_if_refused()
    {
        Telegram.Receive(_anna, "привет");
        var client = await LogInAsync();
        var screen = await OpenAsync(client, _anna);
        var icons = await _ui.Run(screen.GetReactionsAsync);
        var row = _ui.Run(() => screen.Rows[^1]);
        Telegram.Override = call => call.Method == MessagesSendReaction.TLId ? new RpcErrorObject(400, "REACTION_INVALID") : null;
        var sending = _ui.Run(() =>
        {
            var task = screen.ReactAsync(row, icons[0]);
            Assert.True(row.Reactions[0].IsChosen);
            return task;
        });
        Assert.False(await sending);
        Assert.Null(Shown(screen));
        Assert.NotNull(screen.Error);
    }

    [Fact]
    public async Task Own_reaction_survives_anonymous_updates()
    {
        var message = Telegram.Receive(_channel, "новость");
        Telegram.React(_channel, message.Id, 100, false, "👍");
        Telegram.AnonymousReactions = true;
        var client = await LogInAsync();
        var screen = await OpenAsync(client, _channel);
        Assert.Equal("👍1*", Shown(screen));
        Telegram.React(_channel, message.Id, 101, false, "👍");
        await Until(() => Shown(screen) == "👍2*");
        Telegram.React(_channel, message.Id, 101, false, "🥰");
        await Until(() => Shown(screen) == "👍1* 🥰1");
        var cached = (Message)client.GetCachedHistory(_channel, 1).Messages[0];
        Assert.Equal(0, cached.Reactions.Results[0].ChosenOrder);

        // О чужой реакции в большой группе сервер не сообщил: число придёт, если спросить.
        Telegram.React(_channel, message.Id, 102, true, "🥰");
        await client.Reactions.RefreshAsync(_channel, [message.Id], Token);
        await Until(() => Shown(screen) == "🥰2 👍1*");
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Reactions_of_messages_outside_the_cache_change_too()
    {
        var first = Telegram.Receive(_group, "старое");
        Telegram.React(_group, first.Id, 100, true, "👍");
        for (var i = 0; i < 250; i++)
            Telegram.Receive(_group, "сообщение " + i);
        var client = await LogInAsync();
        var screen = await OpenAsync(client, _group);
        Assert.NotNull(await _ui.Run(() => screen.FindAsync(first.Id)));
        Assert.DoesNotContain(client.GetCachedHistory(_group, 1000).Messages, m => m.Id() == first.Id);
        Telegram.AnonymousReactions = true;
        Telegram.React(_group, first.Id, 101, false, "👍");
        await Until(() => _ui.Run(() => screen.Rows[0].Reactions[0] is { Count: "2", IsChosen: true }));
    }

    [Fact]
    public async Task Only_allowed_reactions_are_offered()
    {
        Telegram.Receive(_group, "привет");
        Telegram.AllowedReactions = new ChatReactionsSome { Reactions = [new ReactionEmoji { Emoticon = "🥰" }] };
        var client = await LogInAsync();
        var screen = await OpenAsync(client, _group);
        Assert.Equal(["🥰"], (await _ui.Run(screen.GetReactionsAsync)).Select(i => i.Emoji));
        Telegram.AllowedReactions = null;
        screen = await OpenAsync(client, _group);
        Assert.Empty(await _ui.Run(screen.GetReactionsAsync));
        Assert.Null(screen.Error);
    }

    [Fact]
    public async Task Custom_emoji_get_their_pictures_and_people_are_listed()
    {
        var message = Telegram.Receive(_group, "привет");
        var custom = "#" + Telegram.AddCustomEmoji([7]);
        Telegram.AddUser(102, "Борис");
        Telegram.React(_group, message.Id, 101, false, "👍");
        Telegram.React(_group, message.Id, 102, false, custom);
        var client = await LogInAsync();
        var screen = await OpenAsync(client, _group);
        await Until(() => Shown(screen) == "👍1 ✨1" && _ui.Run(() => screen.Rows[^1].Reactions.All(r => r.Picture != null)));
        var row = _ui.Run(() => screen.Rows[^1]);
        Assert.True(_ui.Run(() => screen.CanSeeReactions(row)));
        Assert.Equal(["👍 Анна", "✨ Борис"], await _ui.Run(() => screen.GetWhoReactedAsync(row)));
        Assert.Empty(_ui.Errors);
    }

    [Theory, InlineData(5, "5"), InlineData(999, "999"), InlineData(1999, "1.9K"), InlineData(12_345, "12.3K"), InlineData(123_456, "123K"), InlineData(2_000_000, "2M")]
    public void Counts_are_short(int count, string expected) => Assert.Equal(expected, Texts.Short(count));

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
    }
}
