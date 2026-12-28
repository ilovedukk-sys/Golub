using Golub.Client;
using Golub.Screens;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

/// <summary>Меню чата в списке: закрепить, в архив, прочитать, удалить.</summary>
public class ChatMenuTests : TelegramFixture
{
    readonly UiThread _ui = new();
    readonly FakeHost _host = new();
    readonly PeerId _anna, _boris, _group, _channel;

    public ChatMenuTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        _boris = Telegram.AddUser(102, "Борис");
        _group = Telegram.AddGroup(201, "Группа");
        _channel = Telegram.AddPublicChannel(301, "Канал", "news");
        Telegram.Join(_channel);
        foreach (var chat in new[] { _anna, _boris, _group, _channel })
            Telegram.Receive(chat, "сообщение");
    }

    ChatListScreen Open(TelegramClient client, int folder = ChatListScreen.All)
    {
        var screen = _ui.Run(() => new ChatListScreen(client, folder, TimeSpan.FromMilliseconds(10)));
        _ui.Run(screen.LoadMoreAsync).GetAwaiter().GetResult();
        return screen;
    }

    IReadOnlyList<ChatAction> Menu(ChatListScreen screen, PeerId chat) => _ui.Run(() => screen.ActionsOf(_host, screen.Rows.Single(row => row.Id.Equals(chat))));

    string[] Titles(ChatListScreen screen, PeerId chat) => [.. Menu(screen, chat).Select(action => action.Title)];

    Task Choose(ChatListScreen screen, PeerId chat, string title)
    {
        var action = Menu(screen, chat).Single(a => a.Title == title);
        return _ui.Run(() => screen.RunAsync(action));
    }

    string[] Names(ChatListScreen screen) => _ui.Run(() => screen.Rows.Select(row => row.Title).ToArray());

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
    }

    [Fact]
    public async Task Menu_depends_on_the_chat()
    {
        Telegram.Receive(Telegram.AddSavedMessages(), "себе", from: FakeTelegram.SelfId);
        var client = await LogInAsync();
        var screen = Open(client);
        Assert.Equal(["закрепить", "прочитано", "выключить уведомления", "в архив", "удалить чат"], Titles(screen, _anna));
        Assert.Equal("выйти из группы", Titles(screen, _group)[^1]);
        Assert.Equal("отписаться", Titles(screen, _channel)[^1]);
        Assert.Equal(["закрепить", "не прочитано", "удалить чат"], Titles(screen, PeerId.User(FakeTelegram.SelfId)));
        // Свой канал в этом меню удалить нельзя, а выйти из него сервер не даёт.
        ((Channel)Telegram.Groups[_channel]).Creator = true;
        Telegram.Receive(_channel, "ещё");
        await Until(() => Titles(screen, _channel)[^1] == "в архив");
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Chat_is_pinned_and_unpinned()
    {
        var client = await LogInAsync();
        var screen = Open(client);
        await Choose(screen, _anna, "закрепить");
        await Until(() => Names(screen)[0] == "Анна");
        await Synced(client);
        await Choose(screen, _boris, "закрепить");
        await Until(() => Names(screen)[0] == "Борис" && Names(screen)[1] == "Анна");
        await Synced(client);
        client = await ReopenAsync(client);
        screen = Open(client);
        await Choose(screen, _boris, "открепить");
        await Until(() => Names(screen)[0] == "Анна");
        await Synced(client);

        Telegram.Override = call => call.Method == MessagesToggleDialogPin.TLId ? new RpcErrorObject(400, "PINNED_DIALOGS_TOO_MUCH") : null;
        await Choose(screen, _group, "закрепить");
        Assert.StartsWith("Больше чатов закрепить нельзя", screen.Error);
        await Synced(client);
    }

    [Fact]
    public async Task Own_changes_survive_an_older_difference()
    {
        var client = await LogInAsync();
        await Synced(client);
        await client.CloseAsync();
        Telegram.Pin(_boris, true);
        Telegram.MarkUnread(_anna, true);
        // Ответ о пропущенном собран до нажатий, а дойдёт после них.
        TL.TLObject stale = null;
        Telegram.Override = call =>
        {
            if (call.Method != UpdatesGetDifference.TLId)
                return null;
            stale ??= Telegram.DifferenceNow(call);
            return new RpcErrorObject(500, "INTERNAL");
        };
        client = await OpenAsync();
        await Until(() => stale != null);
        await client.PinAsync(_boris, false, TestContext.Current.CancellationToken);
        await client.MarkUnreadAsync(_anna, false, TestContext.Current.CancellationToken);
        var isDelivered = false;
        Telegram.Override = call =>
        {
            if (call.Method != UpdatesGetDifference.TLId)
                return null;
            var state = ((UpdatesDifference)stale).State;
            TL.TLObject answer = isDelivered ? new UpdatesDifferenceEmpty { Date = state.Date, Seq = state.Seq } : stale;
            isDelivered = true;
            return answer;
        };
        await Until(() => isDelivered);
        await Task.Delay(100, TestContext.Current.CancellationToken); // старый ответ применён
        await Synced(client);
    }

    [Fact]
    public async Task Chat_goes_to_the_archive_and_back()
    {
        var client = await LogInAsync();
        var screen = Open(client);
        var archive = Open(client, ChatListScreen.Archive);
        await Choose(screen, _anna, "закрепить");
        await Until(() => Names(screen)[0] == "Анна");
        await Choose(screen, _anna, "в архив");
        await Until(() => Names(archive) is ["Анна"] && !Names(screen).Contains("Анна"));
        await Synced(client);
        Assert.Equal(["закрепить", "прочитано", "выключить уведомления", "из архива", "удалить чат"], Titles(archive, _anna)); // закреплён он был в другом списке
        await Choose(archive, _anna, "из архива");
        await Until(() => Names(archive).Length == 0 && Names(screen).Contains("Анна"));
        await Synced(client);
        Assert.Equal("закрепить", Titles(screen, _anna)[0]);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Chat_is_marked_read_and_unread()
    {
        var client = await LogInAsync();
        var screen = Open(client);
        string Unread(PeerId chat) => _ui.Run(() => screen.Rows.Single(row => row.Id.Equals(chat)).Unread);
        Assert.Equal("1", Unread(_anna));
        await Choose(screen, _anna, "прочитано");
        await Until(() => Unread(_anna) == "" && Telegram[_anna].Unread == 0);
        await Synced(client);
        await Choose(screen, _anna, "не прочитано");
        await Until(() => Unread(_anna) == "•");
        await Synced(client);
        client = await ReopenAsync(client);
        screen = Open(client);
        Assert.Equal("•", Unread(_anna));
        await Choose(screen, _anna, "прочитано");
        await Until(() => Unread(_anna) == "");
        await Synced(client);
        await Choose(screen, _channel, "прочитано");
        await Until(() => Telegram[_channel].Unread == 0);
        await Synced(client);
    }

    [Fact]
    public async Task Sound_is_switched()
    {
        var client = await LogInAsync();
        var screen = Open(client);
        await Choose(screen, _anna, "выключить уведомления");
        Assert.Equal(int.MaxValue, client.GetChat(_anna).MuteUntil);
        await Choose(screen, _anna, "включить уведомления");
        Assert.Equal(0, client.GetChat(_anna).MuteUntil);
    }

    [Theory, InlineData("удалить только у меня", false), InlineData("удалить и у собеседника", true)]
    public async Task Chat_with_a_person_is_deleted(string choice, bool forBoth)
    {
        Telegram.HistoryPageSize = 2;
        for (var i = 0; i < 4; i++)
            Telegram.Receive(_anna, "ещё " + i);
        var client = await LogInAsync();
        var screen = Open(client);
        _host.Choose(null);
        await Choose(screen, _anna, "удалить чат");
        Assert.Equal("Удалить чат «Анна»?|", _host.Log[^1]);
        Assert.DoesNotContain(MessagesDeleteHistory.TLId, Telegram.Methods); // передумал

        _host.Choose(choice);
        await Choose(screen, _anna, "удалить чат");
        Assert.Equal(forBoth, Telegram.IsDeletedForBoth);
        await Until(() => !Names(screen).Contains("Анна"));
        await Synced(client);
        client = await ReopenAsync(client);
        await Synced(client);
        Assert.False(IsListed(client, _anna));
        Telegram.Receive(_anna, "я снова тут"); // человек написал опять — чат вернулся
        await Synced(client);
        Assert.True(IsListed(client, _anna));
    }

    [Fact]
    public async Task Group_that_was_left_can_be_deleted_later()
    {
        var client = await LogInAsync();
        var screen = Open(client);
        _host.Choose("выйти, а переписку оставить");
        await Choose(screen, _group, "выйти из группы");
        await Synced(client);
        await Until(() => Titles(screen, _group)[^1] == "удалить чат");
        _host.Confirm();
        await Choose(screen, _group, "удалить чат");
        await Until(() => !Names(screen).Contains("Группа"));
        await Synced(client);

        _host.Confirm();
        await Choose(screen, _channel, "отписаться");
        await Until(() => !Names(screen).Contains("Канал"));
        await Synced(client);
        Assert.True(_host.IsDone);
        Assert.Empty(_ui.Errors);
    }
}
