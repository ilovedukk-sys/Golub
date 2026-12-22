using Golub.Client;
using Golub.MTProto;
using Golub.Screens;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

public class UpdateTests : TelegramFixture
{
    readonly UiThread _ui = new();

    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly PeerId _anna, _boris, _group, _channel;

    public UpdateTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        _boris = Telegram.AddUser(102, "Борис");
        _group = Telegram.AddGroup(201, "Группа");
        _channel = Telegram.AddChannel(301, "Супергруппа", pts: 50);
        foreach (var chat in new[] { _anna, _boris, _group, _channel })
            for (var i = 1; i <= 5; i++)
                Telegram.Receive(chat, $"старое {i}");
    }

    PeerId[] All => [_anna, _boris, _group, _channel];

    int Count(uint method) => Server.Locked(() => Telegram.Methods.Count(m => m == method));

    int Differences => Count(UpdatesGetDifference.TLId) + Count(UpdatesGetChannelDifference.TLId);

    [Theory, InlineData(false), InlineData(true)]
    public async Task Everything_that_happens_is_seen_at_once(bool shortForm)
    {
        Telegram.ShortForm = shortForm;
        var client = await LogInAsync();
        await Task.Delay(100, Token);
        var before = Differences;
        foreach (var chat in All)
        {
            var first = Telegram.Receive(chat, "раз");
            var second = Telegram.Receive(chat, "два", from: chat.IsUser ? null : 102, mentioned: !chat.IsUser);
            Telegram.Receive(chat, "сам с другого устройства", from: FakeTelegram.SelfId);
            Telegram.Edit(chat, second.Id, "два!");
            Telegram.ReadInbox(chat, first.Id);
            Telegram.ReadOutbox(chat, second.Id);
            await Synced(client);
            Assert.Equal(1, client.GetChat(chat).UnreadCount);
            Telegram.Delete(chat, first.Id, second.Id);
            await Synced(client);
            await Until(() => Log.Contains($"-{chat}/{first.Id},{second.Id}"));
            Assert.Contains($"+{chat}/{first.Id}", Log);
            Assert.Contains($"~{chat}/{second.Id}", Log);
        }
        Assert.Equal(before, Differences);
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Reordered_and_repeated_updates_need_no_request()
    {
        ClientTimings.Gap = TimeSpan.FromSeconds(5);
        var client = await LogInAsync();
        await Task.Delay(100, Token);
        var before = Differences;
        Telegram.HoldUpdates = true;
        foreach (var chat in All)
        {
            var message = Telegram.Receive(chat, "раз");
            Telegram.Edit(chat, message.Id, "два");
            Telegram.Receive(chat, "три");
            Telegram.Pin(chat, true);
        }
        Telegram.Release(count => Enumerable.Range(0, count).Reverse().SelectMany(i => new[] { i, i }));
        await Synced(client);
        Assert.Equal(before, Differences);
        Assert.Empty(Errors);
        await Task.Delay(50, Token);
        Assert.Equal(8, Log.Count(e => e.StartsWith('+') && int.Parse(e.Split('/')[1]) > (e.Contains(_channel.ToString()) ? 5 : 15)));
    }

    [Fact]
    public async Task Repeated_updates_are_not_taken_for_a_gap()
    {
        var client = await LogInAsync();
        await Task.Delay(100, Token);
        var before = Differences;
        Telegram.HoldUpdates = true;
        foreach (var chat in All)
        {
            Telegram.Receive(chat, "раз");
            Telegram.Pin(chat, true);
        }
        Telegram.Release(count => Enumerable.Range(0, count).SelectMany(i => new[] { i, i }));
        await Synced(client);
        await Task.Delay(ClientTimings.Gap * 3, Token);
        Assert.Equal(before, Differences);
        Assert.Equal(4, Log.Count(e => e.StartsWith('+')));
    }

    [Fact]
    public async Task Lost_updates_are_requested_again()
    {
        var client = await LogInAsync();
        foreach (var chat in All)
        {
            Telegram.LoseUpdate = () => true;
            var message = Telegram.Receive(chat, "потеряно");
            Telegram.Receive(chat, "потеряно и изменено");
            Telegram.Edit(chat, message.Id, "изменено");
            Telegram.Delete(chat, 1);
            Telegram.LoseUpdate = () => false;
            Telegram.Receive(chat, "дошло");
            await Synced(client);
        }
        Telegram.LoseUpdate = () => true;
        Telegram.Pin(_boris, true);
        Telegram.LoseUpdate = () => false;
        Telegram.Pin(_anna, true);
        await Synced(client);
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Return_from_the_background_brings_everything_missed()
    {
        ClientTimings.Idle = TimeSpan.FromMinutes(10);
        Timings.MinReconnectDelay = Timings.MaxReconnectDelay = TimeSpan.FromMinutes(1);
        var client = await LogInAsync();
        await client.SuspendAsync();
        Telegram.LoseUpdate = () => true; // долгое отсутствие: сервер обновления не хранил
        foreach (var chat in All)
            Telegram.Receive(chat, "пока вас не было");
        Telegram.LoseUpdate = () => false;
        var mine = client.SendMessage(_anna, "написано без связи");
        await Task.Delay(100, Token);
        Assert.False(client.IsConnected);
        Assert.Contains(mine, client.GetOutgoing(_anna));

        client.Resume();
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        await Synced(client);
        client.Resume(); // лишний вызов не мешает
        await Synced(client);
        await client.CloseAsync();
        client.Resume();
    }

    // Ответ сервера о пропущенном уже готов, и тут теряется ещё одно сообщение.
    [Theory, InlineData(false), InlineData(true)]
    public async Task Loss_during_a_request_is_noticed(bool isChannel)
    {
        ClientTimings.Idle = TimeSpan.FromMinutes(10);
        var client = await LogInAsync();
        var chat = isChannel ? _channel : _anna;
        void Lose(string text)
        {
            Telegram.LoseUpdate = () => true;
            Telegram.Receive(chat, text);
            Telegram.LoseUpdate = () => false;
            Server.SendUpdate(isChannel ? new UpdateShort { Update = new UpdateChannelTooLong { ChannelId = chat.Id } } : new UpdatesTooLong());
        }
        var isLost = false;
        Telegram.OnAnswer = answer =>
        {
            if (!isLost && answer is UpdatesDifference or UpdatesChannelDifference)
            {
                isLost = true;
                Lose("второе");
            }
            return answer;
        };
        Server.Locked(() => Lose("первое"));
        await Until(() => client.GetChat(chat).LastMessage is Message { MessageValue: "второе" });
        await Synced(client);
        Assert.True(isLost);
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Newer_snapshot_reveals_a_loss()
    {
        ClientTimings.Idle = TimeSpan.FromMinutes(10);
        var client = await LogInAsync();
        Telegram.LoseUpdate = () => true;
        Telegram.Receive(_anna, "потеряно");
        var vera = Telegram.AddUser(103, "Вера");
        Telegram.Receive(vera, "привет");
        Telegram.LoseUpdate = () => false;
        var unread = 0;
        client.Events.ChatChanged += _ => unread = Math.Max(unread, client.GetChat(vera)?.UnreadCount ?? 0);
        // О самой потере никто не сообщает, но для незнакомого чата клиент запросит снимок.
        Telegram.Pin(vera, true);
        await Synced(client);
        Assert.Equal(1, unread); // сообщение из снимка не посчитано ещё раз, когда пришло само
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Snapshot_reveals_a_lost_pin()
    {
        ClientTimings.Idle = TimeSpan.FromMinutes(10);
        var client = await LogInAsync();
        Telegram.LoseUpdate = () => true;
        Telegram.Pin(_anna, true);
        Telegram.Pin(_boris, true);
        Telegram.LoseUpdate = () => false;
        Telegram.Delete(_boris, 7); // клиент не видел это сообщение и запросит снимок чата
        await Synced(client);
        Assert.Empty(Errors);
    }

    #region Счётчики, когда сообщения видны раньше обновлений о них

    [Theory, InlineData(false), InlineData(true)]
    public async Task Deleted_message_known_only_from_history_is_not_subtracted(bool isLast)
    {
        ClientTimings.Idle = TimeSpan.FromMinutes(10);
        var client = await LogInAsync();
        // Счётчикам из списка чатов клиент не доверяет: они без номера обновления. Нужен снимок одного чата.
        Telegram.Delete(_anna, 2);
        await Synced(client);
        Telegram.LoseUpdate = () => true;
        var deleted = Telegram.Receive(_anna, "раз");
        if (!isLast)
            Telegram.Receive(_anna, "два");
        await client.GetHistoryAsync(_anna, 0, 2, Token);
        Telegram.Delete(_anna, deleted.Id);
        Telegram.LoseUpdate = () => false;
        Server.SendUpdate(new UpdatesTooLong()); // удалённого сообщения в разнице нет, есть только само удаление
        await Synced(client);
    }

    [Fact]
    public async Task Mention_known_only_from_history_is_not_subtracted()
    {
        ClientTimings.Idle = TimeSpan.FromMinutes(10);
        Telegram.Receive(_group, "Вас зовут", from: 102, mentioned: true);
        Telegram.Receive(_group, "и ещё", from: 102);
        var client = await LogInAsync();
        Telegram.Delete(_group, 12); // после этого счётчики точные
        await Synced(client);
        Telegram.LoseUpdate = () => true;
        var last = Telegram.Receive(_group, "Вас зовут снова", from: 102, mentioned: true);
        Telegram.LoseUpdate = () => false;
        await client.GetHistoryAsync(_group, 0, 2, Token);
        client.MarkRead(_group, last.Id);
        Assert.Equal(1, client.GetChat(_group).UnreadMentionsCount);
        await Until(() => Count(MessagesReadMessageContents.TLId) == 1);
        Server.SendUpdate(new UpdatesTooLong());
        await Synced(client);
        Assert.Equal(1, client.GetChat(_group).UnreadMentionsCount);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Late_page_does_not_bring_back_deleted_messages(bool isChannel)
    {
        ClientTimings.Idle = TimeSpan.FromMinutes(10);
        var client = await LogInAsync();
        var chat = isChannel ? _channel : _anna;
        Telegram.OnAnswer = answer =>
        {
            if (answer is MessagesMessages or MessagesChannelMessages) // страница уже собрана
            {
                Telegram.Delete(chat, 2);
                Telegram.Edit(chat, 3, "изменено");
            }
            return answer;
        };
        var page = await client.GetHistoryAsync(chat, 0, 100, Token);
        await Synced(client);
        Assert.Equal([5, 4, 3, 1], page.Messages.Select(m => m.Id()));
    }

    [Fact]
    public async Task Late_page_does_not_make_a_mention_unread_again()
    {
        var unseen = Telegram.Receive(_channel, "Вас зовут", from: 102, mentioned: true);
        var seen = Telegram.Receive(_channel, "Вас зовут снова", from: 102, mentioned: true);
        var client = await LogInAsync();
        Telegram.OnAnswer = answer =>
        {
            if (answer is MessagesChannelMessages) // страница уже собрана
            {
                client.MarkRead(_channel, seen.Id);
                Telegram.ReadContents(_channel, unseen.Id); // а это — с другого устройства
            }
            return answer;
        };
        var page = await client.GetHistoryAsync(_channel, 0, 100, Token);
        Assert.DoesNotContain(page.Messages, m => m.IsUnreadMention());
        Assert.DoesNotContain(client.GetCachedHistory(_channel, 100).Messages, m => m.IsUnreadMention());
        await Until(() => client.GetChat(_channel).UnreadMentionsCount == 0);
        await Synced(client);
    }

    /// <summary>Сервер прислал снимок чата с сообщениями, обновления о которых ещё идут, а о прочитанном здесь он не знает.</summary>
    [Fact]
    public async Task Snapshot_ahead_of_updates_does_not_hide_unread_messages()
    {
        ClientTimings.Idle = TimeSpan.FromMinutes(10);
        var first = Telegram.Receive(_group, "раз", from: 102);
        Telegram.Receive(_group, "два", from: 102);
        Telegram.Pin(_group, true);
        var client = await LogInAsync();
        await client.GetHistoryAsync(_group, 0, 100, Token);
        var isAsked = false;
        Telegram.Override = call =>
        {
            if (call.Method != MessagesGetPinnedDialogs.TLId || isAsked)
                return null;
            isAsked = true;
            Telegram.HoldUpdates = true;
            Telegram.Receive(_group, "три", from: 102);
            Telegram.Receive(_group, "Вас зовут", from: 102, mentioned: true);
            client.MarkRead(_group, first.Id);
            return null;
        };
        Server.SendUpdate(new UpdateShort { Update = new UpdatePinnedDialogs() });
        await Until(() => Count(MessagesReadHistory.TLId) == 1);
        Telegram.Release(count => Enumerable.Range(0, count));
        await Synced(client);
        Assert.Equal((3, 1), (client.GetChat(_group).UnreadCount, client.GetChat(_group).UnreadMentionsCount));
    }

    [Fact]
    public async Task Mention_seen_here_stays_seen_while_the_server_does_not_know()
    {
        var mention = Telegram.Receive(_group, "Вас зовут", from: 102, mentioned: true);
        var client = await LogInAsync();
        Telegram.Override = call => call.Method == MessagesReadMessageContents.TLId ? new RpcErrorObject(500, "INTERNAL") : null;
        client.MarkRead(_group, mention.Id);
        await client.GetHistoryAsync(_group, 0, 100, Token);
        Assert.DoesNotContain(client.GetCachedHistory(_group, 100).Messages, m => m.IsUnreadMention());
        Assert.Equal(0, client.GetChat(_group).UnreadMentionsCount);
        Telegram.Override = _ => null;
        await Synced(client);
    }

    [Fact]
    public async Task Unseen_mention_can_be_deleted_from_a_read_chat()
    {
        ClientTimings.Idle = TimeSpan.FromMinutes(10);
        foreach (var chat in new[] { _group, _channel })
        {
            Telegram.Receive(chat, "Вас зовут", from: 102, mentioned: true);
            Telegram.ReadInbox(chat, Telegram.Receive(chat, "и ещё", from: 102).Id);
        }
        var client = await LogInAsync();
        foreach (var chat in new[] { _group, _channel })
        {
            Assert.Equal((0, 1), (client.GetChat(chat).UnreadCount, client.GetChat(chat).UnreadMentionsCount));
            Telegram.Delete(chat, Telegram[chat].Messages.Keys.TakeLast(2).First());
        }
        await Synced(client);
        Assert.Equal(0, client.GetChat(_group).UnreadMentionsCount);
    }

    [Fact]
    public async Task Deletion_of_a_known_message_needs_no_request()
    {
        var client = await LogInAsync();
        foreach (var chat in All)
        {
            await client.GetHistoryAsync(chat, 0, 100, Token);
            Telegram.Delete(chat, Telegram[chat].Messages.Keys.First()); // после этого счётчики точные
            await Synced(client);
        }
        await Task.Delay(ClientTimings.Gap * 4, Token);
        var before = Count(MessagesGetPeerDialogs.TLId);
        foreach (var chat in All)
            Telegram.Delete(chat, Telegram[chat].Messages.Keys.First());
        await Synced(client);
        await Task.Delay(ClientTimings.Gap * 4, Token);
        Assert.Equal(before, Count(MessagesGetPeerDialogs.TLId));
    }

    [Fact]
    public async Task Message_from_history_is_counted_when_its_update_comes()
    {
        ClientTimings.Gap = ClientTimings.Idle = TimeSpan.FromMinutes(10);
        var client = await LogInAsync();
        Telegram.ReadInbox(_boris, 10);
        await Synced(client);
        Telegram.HoldUpdates = true;
        Telegram.Receive(_anna, "новое");
        Telegram.Delete(_boris, 10);
        Telegram.Receive(_boris, "новое");
        await client.GetHistoryAsync(_anna, 0, 100, Token);
        await client.GetHistoryAsync(_boris, 0, 100, Token);
        client.MarkRead(_anna, 3);
        Assert.Equal(2, client.GetChat(_anna).UnreadCount);
        Telegram.Release(count => Enumerable.Range(0, count));
        await Synced(client);
        Assert.Equal(3, client.GetChat(_anna).UnreadCount);
        Assert.Equal(1, client.GetChat(_boris).UnreadCount);
    }

    #endregion

    [Theory, InlineData(1), InlineData(2), InlineData(100)]
    public async Task Missed_while_closed_is_loaded_in_parts(int sliceSize)
    {
        var client = await LogInAsync();
        await client.CloseAsync();
        Telegram.SliceSize = sliceSize;
        foreach (var chat in All)
        {
            var read = Telegram.Receive(chat, "раз");
            Telegram.Receive(chat, "ответ", from: FakeTelegram.SelfId);
            Telegram.ReadInbox(chat, read.Id);
            var edited = Telegram.Receive(chat, "два", mentioned: true);
            Telegram.Receive(chat, "три");
            Telegram.Edit(chat, edited.Id, "два!");
            Telegram.ReadOutbox(chat, edited.Id);
            Telegram.Delete(chat, 2, read.Id);
        }
        Telegram.Pin(_group, true);
        client = await OpenAsync();
        Assert.Equal(4, client.GetChats().Count); // прежнее видно сразу
        await Synced(client);
        Assert.Equal(2, client.GetChat(_group).UnreadCount);
        Assert.Empty(Errors);
        Assert.Equal(2, Count(MessagesGetDialogs.TLId) + Count(UpdatesGetState.TLId)); // список заново не загружался
    }

    [Fact]
    public async Task Too_long_absence_reloads_the_chats()
    {
        var client = await LogInAsync();
        await client.GetHistoryAsync(_anna, 0, 20, Token);
        await client.CloseAsync();
        Telegram.CommonBoxSize = 3;
        for (var i = 0; i < 10; i++)
            Telegram.Receive(_anna, "много " + i);
        Telegram.Receive(Telegram.AddUser(103, "Вера"), "привет");
        client = await OpenAsync();
        var lost = 0;
        client.Events.HistoryLost += _ => lost++;
        await Synced(client);
        // Хвост начат заново: в нём нет дыры между старыми и новыми сообщениями.
        Assert.Equal(["много 9"], client.GetCachedHistory(_anna, 100).Messages.Select(m => ((Message)m).MessageValue));
        Assert.Equal(20, (await client.GetHistoryAsync(_anna, 0, 100, Token)).Messages.Length + 5);
        await Synced(client);
    }

    [Fact]
    public async Task Too_long_absence_in_a_channel_replaces_it()
    {
        var client = await LogInAsync();
        await client.CloseAsync();
        Telegram.ChannelBoxSize = 3;
        for (var i = 0; i < 10; i++)
            Telegram.Receive(_channel, "много " + i);
        client = await OpenAsync();
        await Synced(client);
        Assert.Equal(15, client.GetChat(_channel).UnreadCount);
        var page = await client.GetHistoryAsync(_channel, 0, 100, Token);
        Assert.Equal(15, page.Messages.Length);
        Telegram.Receive(_channel, "ещё");
        await Synced(client);
    }

    [Fact]
    public async Task Sender_nobody_told_about_is_found_out()
    {
        var client = await LogInAsync();
        Telegram.HoldUpdates = true;
        Telegram.Receive(_group, "от новенького", from: 104);
        Telegram.Users[104] = new User { Id = 104, FirstName = "Гость", AccessHash = 5 };
        Telegram.HoldUpdates = false;
        Server.SendUpdate(new UpdateShortChatMessage
        {
            Id = 21, ChatId = 201, FromId = 104, Message = "от новенького", Date = 1, Pts = Telegram.Pts, PtsCount = 1,
        });
        await Synced(client);
        Assert.Equal("Гость", client.GetTitle(PeerId.User(104)));
    }

    [Fact]
    public async Task Server_can_ask_to_load_everything()
    {
        var client = await LogInAsync();
        Telegram.LoseUpdate = () => true;
        Telegram.Receive(_anna, "не сообщили");
        Telegram.LoseUpdate = () => false;
        Server.SendUpdate(new UpdatesTooLong());
        await Synced(client);

        Telegram.LoseUpdate = () => true;
        Telegram.Receive(_channel, "не сообщили");
        Telegram.LoseUpdate = () => false;
        Telegram.Send(new UpdateChannelTooLong { ChannelId = _channel.Id });
        await Synced(client);

        Telegram.LoseUpdate = () => true;
        Telegram.Receive(_boris, "счётчики начаты заново");
        Telegram.LoseUpdate = () => false;
        Server.SendUpdate(Telegram.Container([new UpdatePtsChanged()]));
        await Synced(client);
        Assert.Equal(2, Count(UpdatesGetState.TLId));
    }

    [Fact]
    public async Task Quiet_line_is_checked()
    {
        ClientTimings.Idle = TimeSpan.FromMilliseconds(100);
        var client = await LogInAsync();
        Telegram.LoseUpdate = () => true;
        Telegram.Receive(_anna, "не сообщили");
        Telegram.Receive(_channel, "не сообщили");
        await Synced(client);
    }

    [Fact]
    public async Task Server_that_lost_the_state_gets_a_new_one()
    {
        var client = await LogInAsync();
        await client.CloseAsync();
        Telegram.Receive(_anna, "пока не было");
        var refusals = 1;
        Telegram.Override = call => call.Method == UpdatesGetDifference.TLId && refusals-- > 0 ? new RpcErrorObject(400, "PERSISTENT_TIMESTAMP_INVALID") : null;
        client = await OpenAsync();
        await Synced(client);
        Assert.Equal(2, Count(UpdatesGetState.TLId));
    }

    [Fact]
    public async Task Server_failures_only_delay_the_updates()
    {
        var client = await LogInAsync();
        await client.CloseAsync();
        foreach (var chat in All)
            Telegram.Receive(chat, "пока не было");
        var failures = 12;
        Telegram.Override = call => call.Method is UpdatesGetDifference.TLId or UpdatesGetChannelDifference.TLId && failures-- > 0
            ? new RpcErrorObject(500, "INTERNAL") : null;
        client = await OpenAsync();
        await Synced(client);
        Assert.True(failures <= 0);
    }

    [Fact]
    public async Task Channel_the_account_left_disappears()
    {
        var client = await LogInAsync();
        Telegram.Leave(_channel);
        await Until(() => client.GetChats().Count == 3);
        await Synced(client);
        client = await ReopenAsync(client);
        await Synced(client);
        Assert.Null(client.GetChat(_channel));

        // Вернули.
        Server.Locked(() =>
        {
            var channel = FakeTelegram.Copy((Channel)Telegram.Groups[_channel]);
            channel.Left = false;
            Telegram.Groups[_channel] = channel;
            Telegram[_channel].IsLeft = false;
        });
        Telegram.Send(new UpdateChannel { ChannelId = _channel.Id });
        await Synced(client);
        Telegram.Receive(_channel, "с возвращением");
        await Synced(client);
    }

    [Fact]
    public async Task Channel_that_became_private_disappears()
    {
        var client = await LogInAsync();
        await client.CloseAsync();
        Telegram.Receive(_channel, "этого уже не прочитать");
        Telegram[_channel].IsLeft = true; // о том, что канал закрыт, известно только по ошибке
        client = await OpenAsync();
        Telegram.Send(new UpdateChannelTooLong { ChannelId = _channel.Id });
        await Until(() => client.GetChat(_channel) == null);
        await Synced(client);
    }

    [Fact]
    public async Task New_chats_appear_with_exact_counters()
    {
        var client = await LogInAsync();
        var user = Telegram.AddUser(105, "Дина");
        var channel = Telegram.AddChannel(302, "Новый канал", pts: 700);
        Telegram.LoseUpdate = () => true;
        Telegram.Receive(channel, "до вступления");
        Telegram.LoseUpdate = () => false;
        Telegram.Receive(user, "привет");
        Telegram.Receive(channel, "после вступления");
        await Synced(client);
        Assert.Equal(2, client.GetChat(channel).UnreadCount);
        Telegram.Receive(channel, "ещё");
        await Synced(client);
    }

    [Fact]
    public async Task Order_of_pinned_chats_is_followed()
    {
        var client = await LogInAsync();
        Telegram.Pin(_anna, true);
        Telegram.Pin(_channel, true);
        await Synced(client);
        Assert.Equal([_channel, _anna], client.GetChats().Take(2).Select(c => c.Id));
        (Telegram[_anna].PinOrder, Telegram[_channel].PinOrder) = (1, 2);
        Telegram.Send(new UpdatePinnedDialogs { Order = [new DialogPeer { Peer = _anna.ToPeer() }, new DialogPeer { Peer = _channel.ToPeer() }] }, ordered: true);
        await Synced(client);
        Telegram[_boris].PinOrder = 3;
        Telegram.Send(new UpdatePinnedDialogs(), ordered: true);
        await Synced(client);
        Telegram.Pin(_anna, false);
        await Synced(client);
        client = await ReopenAsync(client);
        await Synced(client);
    }

    [Fact]
    public async Task Small_changes_are_applied()
    {
        var client = await LogInAsync();
        Server.SendUpdate(new UpdateShort { Update = new UpdateUserStatus { UserId = 101, Status = new UserStatusOnline { Expires = 5 } } });
        await Until(() => client.GetUser(101).Status is UserStatusOnline);
        Server.SendUpdate(new UpdateShort { Update = new UpdateUserName { UserId = 101, FirstName = "Анна", LastName = "Иванова", Usernames = [] } });
        await Until(() => client.GetTitle(_anna) == "Анна Иванова");
        Server.SendUpdate(new UpdateShort { Update = new UpdateDraftMessage { Peer = _anna.ToPeer(), Draft = new DraftMessage { Message = "черновик", Date = 2_000_000_000 } } });
        await Until(() => client.GetChats()[0].Draft?.Message == "черновик");
        Assert.Equal(_anna, client.GetChats()[0].Id);
        Server.SendUpdate(new UpdateShort { Update = new UpdateNotifySettings { Peer = new NotifyPeer { Peer = _boris.ToPeer() }, NotifySettings = new PeerNotifySettings { MuteUntil = int.MaxValue } } });
        await Until(() => client.GetChat(_boris).MuteUntil == int.MaxValue);
        Server.SendUpdate(new UpdateShort { Update = new UpdateDialogUnreadMark { Peer = new DialogPeer { Peer = _boris.ToPeer() }, Unread = true } });
        await Until(() => client.GetChat(_boris).IsMarkedUnread);
        Server.SendUpdate(new UpdateShort { Update = new UpdateFolderPeers { FolderPeers = [new FolderPeer { Peer = _boris.ToPeer(), FolderId = 1 }], Pts = Telegram.Pts + 1, PtsCount = 1 } });
        await Until(() => client.GetChats().All(c => c.Id != _boris));
        Server.SendUpdate(new UpdateShort { Update = new UpdateChannelMessageViews { ChannelId = _channel.Id, Id = 5, Views = 77 } });
        await Until(() => ((Message)client.GetChat(_channel).LastMessage).Views == 77);
        List<PeerId> typing = [];
        client.Events.Typing += (chat, who, _) => typing.AddRange([chat, who]);
        Server.SendUpdate(new UpdateShort { Update = new UpdateChatUserTyping { ChatId = 201, FromId = _anna.ToPeer(), Action = new SendMessageTypingAction() } });
        await Until(() => typing.Count == 2);
        Assert.Equal([_group, _anna], typing);
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Broken_subscriber_does_not_stop_the_updates()
    {
        var client = await LogInAsync();
        client.Events.MessageAdded += (_, _) => throw new InvalidOperationException("ошибка интерфейса");
        Telegram.Receive(_anna, "раз");
        Telegram.Receive(_anna, "два");
        await Synced(client);
        await Until(() => Errors.Count(e => e.Message == "ошибка интерфейса") == 2);
    }

    [Theory, InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(5), InlineData(6)]
    public async Task Any_mix_of_losses_restarts_and_crashes_ends_in_the_same_state(int seed)
    {
        // Повторить упавший прогон: то же число в InlineData. GOLUB_CHAOS задаёт другое начало.
        var random = new Random(seed + int.Parse(Environment.GetEnvironmentVariable("GOLUB_CHAOS") ?? "0"));
        Telegram.ShortForm = seed % 2 == 0;
        Telegram.SliceSize = random.Next(1, 20);
        var client = await LogInAsync();
        ChatScreen screen = null;
        for (var round = 0; round < 6; round++)
        {
            // Одна переписка всё это время открыта на экране.
            if (screen == null || random.Next(2) == 0)
                screen = Show(client, screen, All[random.Next(All.Length)]);
            Telegram.LoseUpdate = random.Next(2) == 0 ? () => false : () => random.Next(4) == 0;
            for (var i = 0; i < 25; i++)
            {
                if (random.Next(8) == 0)
                    _ = _ui.Run(screen.LoadOlderAsync);
                await Step(random, client);
            }
            if (random.Next(3) == 0)
            {
                await client.CloseAsync();
                var chat = screen.Chat;
                Cache = Cache.Crash(random.Next(2) * random.Next(5000));
                for (var i = random.Next(10); i > 0; i--)
                    await Step(random, null);
                client = await OpenAsync();
                screen = Show(client, screen, chat);
            }
            Telegram.LoseUpdate = () => false;
            Telegram.Release(count => Enumerable.Range(0, count));
            client.Resume();
            Server.SendUpdate(new UpdatesTooLong());
            await Until(() =>
            {
                // Сбой мог стереть запись о доставке, когда копии файла уже нет. Повторить отправку нельзя, решает пользователь.
                foreach (var message in All.SelectMany(client.GetOutgoing).Where(m => m.Error == "Копия файла пропала"))
                    client.Cancel(message);
                return All.All(chat => client.GetOutgoing(chat).Count == 0);
            });
            await Synced(client);
            await ExpectSameOnScreen(screen);
            foreach (var chat in All)
                foreach (var file in client.GetCachedHistory(chat, 1000).Messages.Select(RemoteFile.Of).Where(f => f != null).Take(2))
                {
                    await using var opened = await client.OpenFileAsync(file, null, Token);
                    var content = new byte[opened.Length];
                    await opened.ReadExactlyAsync(content, Token);
                    Assert.Equal(Telegram.ContentOf(chat, file.MessageId), content);
                }
        }
        _ui.Run(screen.Dispose);
        Assert.Empty(_ui.Errors);
        // Обрывы связи здесь намеренные, других ошибок быть не должно.
        var unexpected = Errors.FirstOrDefault(e => e is not (IOException or MtpTransportException));
        Assert.True(unexpected == null, unexpected?.ToString());
    }

    ChatScreen Show(TelegramClient client, ChatScreen previous, PeerId chat) => _ui.Run(() =>
    {
        previous?.Dispose();
        var screen = new ChatScreen(client, chat);
        _ = screen.OpenAsync();
        return screen;
    });

    /// <summary>Если долистать до начала, на экране окажется вся переписка с сервера, по порядку и без повторов.</summary>
    async Task ExpectSameOnScreen(ChatScreen screen)
    {
        string[] expected = Server.Locked(() => Telegram[screen.Chat].Messages.Values.OfType<Message>()
            .Select(m => $"{m.Id} {m.MessageValue}{(m.Out ? m.Id <= Telegram[screen.Chat].ReadOutboxMaxId ? " Read" : " Sent" : "")}").ToArray());
        string[] Rows() => _ui.Run(() => screen.Rows.Select(r => $"{r.Id} {r.PlainText}{(r.IsOutgoing ? " " + r.State : "")}").ToArray());
        for (var i = 0; i < 600; i++)
        {
            await _ui.Run(screen.LoadOlderAsync);
            if (!screen.HasMore && Rows().SequenceEqual(expected))
                return;
            await Task.Delay(10, Token);
        }
        Assert.Equal(expected, Rows());
        Assert.False(screen.HasMore, screen.Error);
    }

    async Task Step(Random random, TelegramClient client)
    {
        var chat = All[random.Next(All.Length)];
        var fake = Telegram[chat];
        var ids = Server.Locked(() => fake.Messages.Keys.ToArray());
        var some = ids.Length == 0 ? 0 : ids[Math.Max(0, ids.Length - 1 - random.Next(8))];
        switch (random.Next(19))
        {
            case <= 5:
                if (random.Next(4) == 0)
                    Telegram.Receive(chat, "с другого устройства " + random.Next(1000), FakeTelegram.SelfId);
                else
                    Telegram.Receive(chat, "сообщение " + random.Next(1000), mentioned: random.Next(5) == 0);
                break;
            case 6 when some != 0:
                Telegram.Edit(chat, some, "изменено " + random.Next(1000));
                break;
            case 7 when ids.Length > 3:
                Telegram.Delete(chat, some);
                break;
            case 8 when some != 0:
                Telegram.ReadInbox(chat, some);
                break;
            case 9 when some != 0:
                Telegram.ReadOutbox(chat, some);
                break;
            case 10:
                Telegram.Pin(chat, random.Next(2) == 0);
                break;
            case 11 when some != 0:
                Telegram.ReadContents(chat, some);
                break;
            case 12 when client != null:
                client.SendMessage(chat, "моё " + random.Next(1000));
                break;
            case 13 when client != null && some != 0:
                client.MarkRead(chat, some);
                break;
            case 14 when client != null:
                _ = client.GetHistoryAsync(chat, random.Next(2) * some, random.Next(1, 30), Token);
                break;
            case 15:
                if (random.Next(2) == 0)
                    Telegram.HoldUpdates = true;
                else
                    Telegram.Release(count => Enumerable.Range(0, count).OrderBy(_ => random.Next()));
                if (random.Next(5) == 0)
                    Server.DropConnections();
                break;
            case 16 when client != null:
                var content = new byte[random.Next(1, 200_000)];
                random.NextBytes(content);
                await client.SendFileAsync(chat, new MemoryStream(content), "файл", "text/plain", false, "файл " + random.Next(1000), cancellation: Token);
                break;
            case 17:
                Telegram.ExpireReferences();
                break;
            case 18 when client != null: // приложение ушло в фон и, может быть, не вернулось до конца раунда
                await client.SuspendAsync();
                if (random.Next(3) > 0)
                    client.Resume();
                break;
        }
        await Task.Delay(random.Next(4), Token);
    }

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
        GC.SuppressFinalize(this);
    }
}
