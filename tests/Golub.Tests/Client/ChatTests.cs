using System.Collections.Concurrent;
using Golub.Client;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

public class ChatTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly PeerId _anna;

    public ChatTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        Telegram.Receive(_anna, "первое");
    }

    int Count(uint method) => Server.Locked(() => Telegram.Methods.Count(m => m == method));

    /// <summary>Тексты, которые сервер хранит в чате, по порядку.</summary>
    string[] Texts(PeerId chat) => Server.Locked(() => Telegram[chat].Messages.Values.Select(m => ((Message)m).MessageValue).ToArray());

    static IEnumerable<string> Texts(HistoryPage page) => page.Messages.Reverse().Select(m => ((Message)m).MessageValue);

    #region Список

    [Fact]
    public async Task Chat_list_is_loaded_page_by_page_in_order()
    {
        List<PeerId> chats = [_anna];
        for (var i = 1; i <= 150; i++)
        {
            chats.Add(i % 3 == 0 ? Telegram.AddChannel(1000 + i, "Канал " + i) : i % 3 == 1 ? Telegram.AddGroup(1000 + i, "Группа " + i) : Telegram.AddUser(1000 + i, "Человек " + i));
            Telegram.Receive(chats[^1], "текст " + i);
        }
        chats.Reverse();
        Telegram.Pin(chats[120], true);
        var expected = chats.Where((_, i) => i != 120).Prepend(chats[120]).ToList();

        var client = await OpenAsync();
        await client.Login.SendCodeAsync("79990000000", Token);
        await client.Login.CheckCodeAsync("12345", Token);
        await Until(() => client.GetChats().Count == 21);
        Assert.Equal(expected.Take(21), client.GetChats().Select(c => c.Id));
        Assert.Equal("Человек 149", client.GetChat(PeerId.User(1149)).Title);

        // Экран прокрутили дважды подряд: запрос один.
        var results = await Task.WhenAll(client.LoadMoreChatsAsync(0, Token), client.LoadMoreChatsAsync(0, Token));
        Assert.Equal([true, true], results);
        Assert.Equal(expected.Take(121), client.GetChats().Select(c => c.Id));
        Assert.Equal(2, Count(MessagesGetDialogs.TLId));

        client = await ReopenAsync(client);
        Assert.Equal(expected.Take(121), client.GetChats().Select(c => c.Id));
        while (await client.LoadMoreChatsAsync(0, Token)) { }
        await Synced(client);
        Assert.False(await client.LoadMoreChatsAsync(1, Token)); // архив пуст
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Failed_first_page_is_loaded_later()
    {
        var failures = 3;
        Telegram.Override = call => call.Method == MessagesGetDialogs.TLId && failures-- > 0 ? new RpcErrorObject(500, "INTERNAL") : null;
        await LogInAsync();
        Assert.True(failures <= 0);
    }

    [Fact]
    public async Task Interrupted_first_page_is_loaded_after_a_restart()
    {
        Telegram.Override = call => call.Method == MessagesGetDialogs.TLId ? new RpcErrorObject(500, "INTERNAL") : null;
        var client = await OpenAsync();
        await client.Login.SendCodeAsync("79990000000", Token);
        await client.Login.CheckCodeAsync("12345", Token);
        await Until(() => Count(MessagesGetDialogs.TLId) > 1);
        await client.CloseAsync();
        Telegram.Override = _ => null;
        await Synced(await OpenAsync());
    }

    [Fact]
    public async Task Waiting_for_chats_can_be_cancelled()
    {
        var client = await OpenAsync();
        await client.Login.SendCodeAsync("79990000000", Token);
        Telegram.Override = call => call.Method == UpdatesGetState.TLId ? new RpcErrorObject(500, "INTERNAL") : null;
        await client.Login.CheckCodeAsync("12345", Token);
        using var cancellation = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.LoadMoreChatsAsync(0, cancellation.Token));
        Telegram.Override = _ => null;
        await Synced(client);
    }

    [Fact]
    public async Task Username_is_resolved()
    {
        Telegram.Users[102] = new User { Id = 102, FirstName = "Борис", Username = "boris", AccessHash = 9 };
        var client = await LogInAsync();
        Assert.Equal(PeerId.User(102), await client.ResolveUsernameAsync("@boris", Token));
        Assert.Equal("Борис", client.GetTitle(PeerId.User(102)));
        await Assert.ThrowsAsync<MTProto.RpcException>(() => client.ResolveUsernameAsync("никто", Token));
    }

    #endregion

    #region История

    [Theory, InlineData(false), InlineData(true)]
    public async Task History_is_read_to_the_start_and_cached(bool isChannel)
    {
        var chat = isChannel ? Telegram.AddChannel(301, "Супергруппа") : _anna;
        for (var i = 0; i < 130; i++)
            Telegram.Receive(chat, "текст " + i);
        Telegram.HistoryPageSize = 30; // меньше, чем просит клиент
        var client = await LogInAsync();
        List<string> read = [];
        HistoryPage page;
        var before = 0;
        do
        {
            page = await client.GetHistoryAsync(chat, before, 40, Token);
            Assert.True(page.IsComplete);
            Assert.Equal(page.Messages.OrderByDescending(m => m.Id()), page.Messages);
            read.InsertRange(0, Texts(page));
            before = page.HasStart ? 0 : page.Messages[^1].Id();
        } while (!page.HasStart);
        Assert.Equal(Texts(chat), read);

        var requests = Count(MessagesGetHistory.TLId);
        Telegram.Receive(chat, "новое");
        await Synced(client);
        Assert.Equal(Texts(chat)[^40..], Texts(await client.GetHistoryAsync(chat, 0, 40, Token)));
        Assert.Equal(requests, Count(MessagesGetHistory.TLId));

        client = await ReopenAsync(client);
        page = client.GetCachedHistory(chat, 100);
        Assert.False(page.IsComplete);
        Assert.Equal(Texts(chat)[^50..], Texts(page)); // кэшируются последние 50
    }

    [Fact]
    public async Task Short_history_is_complete_in_the_cache()
    {
        var client = await LogInAsync();
        await client.GetHistoryAsync(_anna, 0, 40, Token);
        Telegram.Receive(_anna, "второе");
        await Synced(client);
        await client.CloseAsync();
        Log.Clear();
        client = await OpenAsync();
        await Until(() => Log.Contains("ready"));
        var page = await client.GetHistoryAsync(_anna, 0, 40, Token);
        Assert.Equal((true, true), (page.IsComplete, page.HasStart));
        Assert.Equal(["первое", "второе"], Texts(page));
        Assert.Equal(1, Count(MessagesGetHistory.TLId));

        // Кэш хранит 50 сообщений: когда их стало больше, начала переписки в нём уже нет.
        for (var i = 0; i < 60; i++)
            Telegram.Receive(_anna, "текст " + i);
        await Synced(client);
        page = client.GetCachedHistory(_anna, 100);
        Assert.Equal((50, false, false), (page.Messages.Length, page.IsComplete, page.HasStart));
    }

    [Fact]
    public async Task Outdated_cache_is_not_taken_for_the_latest_messages()
    {
        ClientTimings.MaxRetry = TimeSpan.FromMinutes(10);
        var client = await LogInAsync();
        await client.GetHistoryAsync(_anna, 0, 40, Token);
        ClientTimings.Retry = TimeSpan.FromMinutes(10);
        Telegram.Override = call => call.Method == UpdatesGetDifference.TLId ? new RpcErrorObject(400, "PERSISTENT_TIMESTAMP_INVALID") : null;
        Telegram.LoseUpdate = () => true;
        Telegram.Receive(_anna, "второе");
        Server.SendUpdate(new UpdatesTooLong());
        await Until(() => client.IsSyncing);
        Assert.Equal(["первое", "второе"], Texts(await client.GetHistoryAsync(_anna, 0, 40, Token)));
    }

    [Fact]
    public async Task Cache_of_another_login_is_erased()
    {
        Telegram.Receive(_anna, "второе");
        var client = await LogInAsync();
        await client.GetHistoryAsync(_anna, 0, 40, Token);
        await client.CloseAsync();
        Secrets = new MemoryStorage(); // ключи стёрты, а стереть кэш приложение не успело
        client = await LogInAsync();
        Assert.Equal(["второе"], Texts(client.GetCachedHistory(_anna, 40)));
    }

    [Fact]
    public async Task Page_older_than_the_updates_does_not_undo_them()
    {
        static Message Text(int id, string text) => new() { Id = id, PeerId = PeerId.User(101).ToPeer(), MessageValue = text };
        var history = new History(await Database.OpenAsync(new object(), new MemoryStorage(), new TestCrypto(), TimeSpan.FromHours(1)));
        history.Add(_anna, Text(5, "пять"));
        history.BeginLoading(_anna); // запрос ушёл, сервер собрал ответ
        history.Remove(_anna, 3);
        history.Replace(_anna, Text(4, "изменено"));
        history.Add(_anna, Text(6, "новое"));
        var page = history.Extend(_anna, 0, [Text(5, "пять"), Text(4, "четыре"), Text(3, "три"), new MessageEmpty { Id = 2 }, Text(1, "раз")], true, true);
        history.EndLoading(_anna);
        Assert.Equal([5, 4, 1], page.Select(m => m.Id()));
        Assert.Equal(["раз", "изменено", "пять", "новое"], Texts(history.Read(_anna, 0, 40)));

        // Прокрутка вверх от места, до которого кэш не доходит, его не портит.
        for (var i = 7; i <= 60; i++)
            history.Add(_anna, Text(i, "ещё"));
        Assert.Equal(11, history.Read(_anna, 0, 100).Messages[^1].Id());
        history.Extend(_anna, 5, [Text(4, "изменено")], false, true);
        Assert.Equal(Enumerable.Range(11, 50), history.Ids(_anna));
    }

    [Fact]
    public async Task Channel_the_account_is_not_in_can_be_read_but_is_not_cached()
    {
        var channel = Telegram.AddChannel(301, "Чужой канал");
        var client = await LogInAsync();
        ((Channel)Telegram.Groups[channel]).Left = true;
        Telegram.LoseUpdate = () => true;
        Telegram.Receive(channel, "пост");
        Telegram.LoseUpdate = () => false;
        Telegram.Receive(_anna, "вместе с ним клиент узнаёт о канале");
        await Until(() => client.GetGroup(channel) != null);
        Assert.Equal(["пост"], Texts(await client.GetHistoryAsync(channel, 0, 10, Token)));
        Assert.Empty(client.GetCachedHistory(channel, 10).Messages);
        Assert.Null(client.GetChat(channel));
        Telegram.Receive(channel, "ещё");
        Assert.Equal(2, (await client.GetHistoryAsync(channel, 0, 10, Token)).Messages.Length);
    }

    [Fact]
    public async Task Reading_is_reported_and_survives_a_restart()
    {
        var group = Telegram.AddGroup(201, "Группа");
        var channel = Telegram.AddChannel(301, "Супергруппа");
        for (var i = 0; i < 6; i++)
            foreach (var chat in new[] { group, channel })
                Telegram.Receive(chat, "текст " + i, mentioned: i == 1);
        var client = await LogInAsync();
        foreach (var chat in new[] { group, channel })
        {
            var ids = Telegram[chat].Messages.Keys.ToArray();
            await client.GetHistoryAsync(chat, 0, 40, Token);
            client.MarkRead(chat, ids[2]);
            Assert.Equal((3, 0), (client.GetChat(chat).UnreadCount, client.GetChat(chat).UnreadMentionsCount));
            await Until(() => Server.Locked(() => (Telegram[chat].Unread, Telegram[chat].UnreadMentions)) == (3, 0));
            client.MarkRead(chat, ids[1]); // назад не читают
            Assert.Equal(3, client.GetChat(chat).UnreadCount);
        }
        await Synced(client);
        await client.CloseAsync();

        // Прочитано без связи, и приложение сразу закрыли.
        Server.RefuseConnections = int.MaxValue;
        client = await OpenAsync();
        client.MarkRead(channel, 6);
        client.MarkRead(group, client.GetChat(group).LastMessage.Id());
        await client.CloseAsync();
        Assert.Equal(3, Telegram[channel].Unread);
        Server.RefuseConnections = 0;
        client = await OpenAsync();
        await Until(() => Server.Locked(() => Telegram[channel].Unread + Telegram[group].Unread) == 0);
        await Synced(client);
    }

    [Fact]
    public async Task Open_channel_is_polled()
    {
        var channel = Telegram.AddChannel(301, "Большой канал");
        Telegram.Receive(channel, "пост");
        var client = await LogInAsync();
        client.OpenChat(channel);
        Telegram.LoseUpdate = () => true; // о постах в больших каналах сервер сам не сообщает
        Telegram.Receive(channel, "второй");
        await Synced(client);
        Telegram.Receive(channel, "третий");
        await Synced(client);
        client.CloseChat();
        await Task.Delay(100, Token);
        var requests = Count(UpdatesGetChannelDifference.TLId);
        await Task.Delay(150, Token);
        Assert.Equal(requests, Count(UpdatesGetChannelDifference.TLId));
    }

    #endregion

    #region Отправка

    [Theory, InlineData(false), InlineData(true)]
    public async Task Sent_messages_arrive_in_order(bool shortForm)
    {
        Telegram.ShortForm = shortForm;
        var channel = Telegram.AddChannel(301, "Супергруппа");
        Telegram.Receive(channel, "пост");
        var client = await LogInAsync();
        foreach (var chat in new[] { _anna, channel })
        {
            Assert.Null(client.SendMessage(chat, "0", replyTo: 1).Error);
            for (var i = 1; i < 10; i++)
                client.SendMessage(chat, i.ToString());
            Assert.NotEmpty(client.GetOutgoing(chat));
            await Until(() => client.GetOutgoing(chat).Count == 0);
            Assert.Equal(["0", "1", "2", "3", "4", "5", "6", "7", "8", "9"], Texts(chat)[1..]);
            Assert.Equal(1, ((MessageReplyHeader)((Message)client.GetCachedHistory(chat, 10).Messages[^1]).ReplyTo).ReplyToMsgId);
        }
        await Synced(client);
        await Until(() => Log.Count(e => e.StartsWith("sent")) == 20);
        Assert.Equal(20, Count(MessagesSendMessage.TLId));
        Assert.DoesNotContain(Log, e => e.StartsWith("sent") && e.EndsWith(' ')); // доставленное сообщение известно
        Assert.Empty(Errors);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Lost_connection_does_not_duplicate_or_lose_messages(bool shortForm)
    {
        Telegram.ShortForm = shortForm;
        var client = await LogInAsync();
        Telegram.OnAnswer = answer =>
        {
            if (answer is Updates or UpdateShortSentMessage && Random.Shared.Next(2) == 0)
                Server.DropConnections(); // запрос выполнен, а ответ не дошёл
            return answer;
        };
        for (var i = 0; i < 20; i++)
            client.SendMessage(_anna, "текст " + i);
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        Telegram.OnAnswer = answer => answer;
        Assert.Equal(Enumerable.Range(0, 20).Select(i => "текст " + i), Texts(_anna)[1..]);
        await Synced(client);
    }

    [Fact]
    public async Task Unsent_messages_survive_a_restart_and_are_sent_once()
    {
        var client = await LogInAsync();
        // Сервер принял сообщение, но приложение закрылось раньше, чем пришёл ответ.
        Telegram.OnAnswer = answer => answer is Updates ? new RpcErrorObject(500, "INTERNAL") : answer;
        ClientTimings.Second = TimeSpan.FromSeconds(10);
        client.SendMessage(_anna, "раз");
        client.SendMessage(_anna, "два");
        await Until(() => Texts(_anna).Length == 2);
        await client.CloseAsync();
        ClientTimings.Second = TimeSpan.FromMilliseconds(20);
        Telegram.OnAnswer = answer => answer;
        client = await OpenAsync();
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        Assert.Equal(["первое", "раз", "два"], Texts(_anna));
        await Synced(client);
    }

    [Fact]
    public async Task Message_delivered_during_a_too_long_gap_leaves_the_queue()
    {
        ClientTimings.Gap = ClientTimings.Idle = TimeSpan.FromMinutes(10);
        var client = await LogInAsync();
        Telegram.LoseUpdate = () => true;
        for (var i = 0; i < 5; i++)
            Telegram.Receive(_anna, "потеряно " + i);
        var sent = client.SendMessage(_anna, "моё"); // отправлено, но обновление об этом ждёт потерянных
        await Until(() => sent.SentId != 0);
        Assert.Single(client.GetOutgoing(_anna));
        Telegram.CommonBoxSize = 1; // пропущенного слишком много: сервер предложит начать заново
        Server.SendUpdate(new UpdatesTooLong());
        await Synced(client);
        Assert.Empty(client.GetOutgoing(_anna));
        Assert.Null(sent.Error);
    }

    [Fact]
    public async Task Refused_message_waits_for_the_user()
    {
        var client = await LogInAsync();
        Telegram.Override = call => call.Method == MessagesSendMessage.TLId && MessagesSendMessage.ReadBody(call.Body).Message == "нельзя"
            ? new RpcErrorObject(403, "CHAT_WRITE_FORBIDDEN") : null;
        var refused = client.SendMessage(_anna, "нельзя");
        client.SendMessage(_anna, "можно");
        await Until(() => Texts(_anna).Contains("можно") && client.GetOutgoing(_anna).Count == 1);
        Assert.Equal("CHAT_WRITE_FORBIDDEN", refused.Error);

        client = await ReopenAsync(client);
        refused = Assert.Single(client.GetOutgoing(_anna));
        Assert.Equal(("нельзя", "CHAT_WRITE_FORBIDDEN"), (refused.Text, refused.Error));
        Telegram.Override = _ => null;
        client.Resend(refused);
        await Until(() => Texts(_anna).Contains("нельзя"));
        await Until(() => client.GetOutgoing(_anna).Count == 0);

        Telegram.Override = call => call.Method == MessagesSendMessage.TLId ? new RpcErrorObject(400, "MESSAGE_TOO_LONG") : null;
        refused = client.SendMessage(_anna, "передумал");
        await Until(() => refused.Error != null);
        client.Cancel(refused);
        Assert.Empty(client.GetOutgoing(_anna));
        client.Resend(refused); // уже убрано
        await Synced(client);
        Assert.DoesNotContain("передумал", Texts(_anna));
    }

    [Fact]
    public async Task Server_can_ask_to_wait()
    {
        var client = await LogInAsync();
        var refusals = new ConcurrentQueue<RpcErrorObject>([new(420, "SLOWMODE_WAIT_2"), .. Enumerable.Repeat(new RpcErrorObject(500, "INTERNAL"), 5), new(500, "RANDOM_ID_DUPLICATE"), new(420, "FLOOD_WAIT_3")]);
        Telegram.Override = call => call.Method == MessagesSendMessage.TLId && refusals.TryDequeue(out var refusal) ? refusal : null;
        var message = client.SendMessage(_anna, "терпеливое");
        await Until(() => Texts(_anna).Contains("терпеливое"));
        Assert.Empty(refusals);
        Assert.Null(message.Error);

        // Сервер, который всегда отказывает, не заставит повторять вечно.
        Telegram.Override = call => call.Method == MessagesSendMessage.TLId ? new RpcErrorObject(500, "INTERNAL") : null;
        message = client.SendMessage(_anna, "безнадёжное");
        await Until(() => message.Error == "INTERNAL");
    }

    [Fact]
    public async Task Person_seen_only_in_a_group_can_be_written_to()
    {
        var group = Telegram.AddGroup(201, "Группа");
        var guest = Telegram.AddUser(102, "Гость", isMin: true);
        Telegram.Receive(group, "я тут мимоходом", from: 102);
        var client = await LogInAsync();
        client.SendMessage(guest, "привет");
        await Until(() => client.GetOutgoing(guest).Count == 0);
        Assert.Equal(["привет"], Texts(guest));
        Assert.Throws<ArgumentException>(() => { client.SendMessage(PeerId.User(999), "кому?"); });
        Assert.Throws<ArgumentException>(() => { client.SendMessage(_anna, "  \n"); });
    }

    #endregion
}
