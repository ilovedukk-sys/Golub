using Golub.Client;
using Golub.Screens;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

public class ChatScreenTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly UiThread _ui = new();
    readonly PeerId _anna, _group, _channel;

    public ChatScreenTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        Telegram.AddUser(102, "Борис");
        _group = Telegram.AddGroup(201, "Группа");
        _channel = Telegram.AddChannel(301, "Супергруппа");
    }

    ChatScreen Open(TelegramClient client, PeerId chat)
    {
        var screen = _ui.Run(() => new ChatScreen(client, chat));
        _ui.Run(screen.OpenAsync).GetAwaiter().GetResult();
        return screen;
    }

    /// <summary>Строки так, как их увидит человек: дата, автор, цитата, текст, отметка.</summary>
    string[] Rows(ChatScreen screen) => _ui.Run(() => screen.Rows.Select(row =>
        (row.StartsUnread ? "— " : "") + (row.Author == null ? "" : row.Author + ": ") + (row.ReplyTitle == null ? "" : $"[{row.ReplyTitle}: {row.ReplyText}] ") +
        string.Concat(row.Text.Select(part => part.Text)) + row.State switch
        {
            MessageState.Sending => " …", MessageState.Failed => " !", MessageState.Sent => " ✓", MessageState.Read => " ✓✓", _ => "",
        }).ToArray());

    async Task Expect(ChatScreen screen, params string[] rows)
    {
        for (var i = 0; i < 300 && !Rows(screen).SequenceEqual(rows); i++)
            await Task.Delay(10, Token);
        Assert.Equal(rows, Rows(screen));
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Conversation_follows_the_changes()
    {
        var first = Telegram.Receive(_anna, "привет");
        var mine = Telegram.Receive(_anna, "здравствуйте", from: FakeTelegram.SelfId);
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        await Expect(screen, "привет", "здравствуйте ✓");
        Assert.Equal("Анна", screen.Title);
        Assert.Equal(Texts.Day(first.Date, DateTime.Now), screen.Rows[0].Day);
        Assert.Null(screen.Rows[1].Day);
        Assert.False(screen.HasMore);

        Telegram.ReadOutbox(_anna, mine.Id);
        Telegram.Edit(_anna, first.Id, "добрый день");
        await Expect(screen, "добрый день", "здравствуйте ✓✓");
        Assert.StartsWith("изм. ", screen.Rows[0].Time);

        var sending = _ui.Run(() => screen.SubmitAsync("  как дела?  "));
        Assert.True(await sending);
        await Expect(screen, "добрый день", "здравствуйте ✓✓", "как дела? ✓");
        Telegram.Receive(_anna, "хорошо");
        Telegram.Delete(_anna, first.Id);
        await Expect(screen, "здравствуйте ✓✓", "как дела? ✓", "хорошо");
        Assert.False(await _ui.Run(() => screen.SubmitAsync("   ")));
        await Synced(client);
    }

    [Fact]
    public async Task Sent_message_keeps_its_row()
    {
        Telegram.Receive(_anna, "привет");
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        List<string> changes = [];
        _ui.Run(() => screen.Rows.CollectionChanged += (_, e) => changes.Add(e.Action.ToString()));
        await _ui.Run(() => screen.SubmitAsync("раз"));
        await Expect(screen, "привет", "раз ✓");
        Assert.Equal(["Add"], changes); // строка не пересоздавалась, а лишь сменила отметку
    }

    [Fact]
    public async Task Failed_message_can_be_resent_or_removed()
    {
        Telegram.Receive(_anna, "привет");
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        Telegram.Override = call => call.Method == MessagesSendMessage.TLId ? new RpcErrorObject(403, "CHAT_WRITE_FORBIDDEN") : null;
        await _ui.Run(() => screen.SubmitAsync("раз"));
        await _ui.Run(() => screen.SubmitAsync("два"));
        await Expect(screen, "привет", "раз !", "два !");
        Assert.Equal("Писать в этот чат нельзя.", screen.Rows[1].Error);
        Telegram.Override = _ => null;
        _ui.Run(() => screen.Resend(screen.Rows[2]));
        await Expect(screen, "привет", "два ✓", "раз !"); // доставленное встаёт раньше того, что ещё в очереди
        await _ui.Run(() => screen.DeleteAsync(screen.Rows[2], false));
        await Expect(screen, "привет", "два ✓");
    }

    [Fact]
    public async Task Long_history_is_loaded_piece_by_piece()
    {
        for (var i = 0; i < 250; i++)
            Telegram.Receive(_group, $"{i}", from: 101 + i / 3 % 2);
        Telegram.ReadInbox(_group, 1000);
        var client = await LogInAsync();
        var screen = Open(client, _group);
        Assert.Equal(40, screen.Rows.Count);
        for (var i = 0; i < 20 && screen.HasMore; i++)
        {
            // Пока грузится старое, приходит новое, правится и удаляется.
            var loading = _ui.Run(screen.LoadOlderAsync);
            if (i == 1)
            {
                Telegram.Receive(_group, "новое", from: 101);
                Telegram.Edit(_group, 100, "исправлено");
                Telegram.Delete(_group, 101);
            }
            await loading;
        }
        Assert.False(screen.HasMore);
        var expected = Server.Locked(() => Telegram[_group].Messages.Values.Select(m => ((Message)m).MessageValue).ToArray());
        for (var i = 0; i < 200 && !_ui.Run(() => screen.Rows.Select(r => r.PlainText).SequenceEqual(expected)); i++)
            await Task.Delay(10, Token);
        Assert.Equal(expected, _ui.Run(() => screen.Rows.Select(r => r.PlainText).ToArray()));
        // Имя стоит только над первым из сообщений подряд.
        Assert.Equal(["Анна: 0", "1", "2", "Борис: 3"], Rows(screen)[..4]);
        await _ui.Run(screen.LoadOlderAsync); // дальше грузить нечего
        await Synced(client);
    }

    [Fact]
    public async Task Unread_messages_start_with_a_line()
    {
        for (var i = 0; i < 100; i++)
            Telegram.Receive(_anna, $"{i}");
        Telegram.ReadInbox(_anna, 30);
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        Assert.Equal(80, screen.Rows.Count); // все семьдесят новых и немного прежних
        Assert.Equal("30", screen.FirstUnread.PlainText);
        Assert.Equal("— 30", Rows(screen)[10]);
        Assert.Equal(1, _ui.Run(() => screen.Rows.Count(r => r.StartsUnread)));

        // Прочитанным становится только то, что показалось на экране.
        _ui.Run(() => screen.Seen(screen.Rows[20]));
        await Until(() => client.GetChat(_anna).UnreadCount == 59);
        _ui.Run(() => screen.Seen(screen.Rows[5]));
        _ui.Run(() => screen.Seen(screen.Rows[79]));
        await Until(() => client.GetChat(_anna).UnreadCount == 0);
        await _ui.Run(() => screen.SubmitAsync("ответ"));
        Assert.Equal(0, _ui.Run(() => screen.Rows.Count(r => r.StartsUnread))); // ответил — значит, прочитал
        await Synced(client);
    }

    [Fact]
    public async Task Gap_in_the_history_is_closed()
    {
        var (client, screen) = await LoseHistoryAsync(() =>
        {
            for (var i = 60; i < 200; i++)
                Telegram.Receive(_channel, $"{i}");
        });
        client.Resume();
        await Until(() => _ui.Run(() => screen.Rows.LastOrDefault()?.PlainText == "199" && !screen.IsLoading));
        while (screen.HasMore)
            await _ui.Run(screen.LoadOlderAsync);
        Assert.Equal(Enumerable.Range(0, 200).Select(i => i.ToString()), _ui.Run(() => screen.Rows.Select(r => r.PlainText).ToArray()));
        Assert.Empty(_ui.Errors);
        await Synced(client);
    }

    [Fact]
    public async Task New_message_does_not_hide_a_gap()
    {
        var (client, screen) = await LoseHistoryAsync(() =>
        {
            for (var i = 60; i < 200; i++)
                Telegram.Receive(_channel, $"{i}");
        });
        // Новое сообщение приходит раньше страницы, и страница до прежних сообщений не достаёт.
        Telegram.HistoryPageSize = 30;
        var isReceived = false;
        Telegram.Override = call =>
        {
            if (call.Method != MessagesGetHistory.TLId || isReceived)
                return null;
            isReceived = true;
            Telegram.Receive(_channel, "200");
            return new RpcErrorObject(420, "FLOOD_WAIT_1");
        };
        client.Resume();
        await Until(() => _ui.Run(() => screen.Rows.LastOrDefault()?.PlainText == "200" && !screen.IsLoading));
        while (screen.HasMore)
            await _ui.Run(screen.LoadOlderAsync);
        Assert.Equal(Enumerable.Range(0, 201).Select(i => i.ToString()), Shown(screen));
        Assert.Empty(_ui.Errors);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(60)]
    public async Task Messages_deleted_during_a_gap_disappear(int deleted)
    {
        var (client, screen) = await LoseHistoryAsync(() =>
        {
            for (var i = 60; i < 200; i++)
                Telegram.Receive(_channel, $"{i}");
            foreach (var id in Telegram[_channel].Messages.Keys.Reverse().Take(140 + deleted).ToArray())
                Telegram.Delete(_channel, id);
        });
        client.Resume();
        await Until(() => _ui.Run(() => screen.Rows.LastOrDefault()?.PlainText == (deleted == 60 ? null : "56") && !screen.IsLoading));
        while (screen.HasMore)
            await _ui.Run(screen.LoadOlderAsync);
        Assert.Equal(Enumerable.Range(0, 60 - deleted).Select(i => i.ToString()), Shown(screen));
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Gap_is_closed_after_a_failure()
    {
        var (client, screen) = await LoseHistoryAsync(() =>
        {
            for (var i = 60; i < 200; i++)
                Telegram.Receive(_channel, $"{i}");
        });
        Telegram.Override = call => call.Method == MessagesGetHistory.TLId ? new RpcErrorObject(400, "CHAT_ID_INVALID") : null;
        client.Resume();
        await Until(() => _ui.Run(() => screen.Error != null && !screen.IsLoading));
        Telegram.Override = _ => null;
        await _ui.Run(screen.LoadOlderAsync); // список прокрутили вверх, а пропуск внизу
        while (screen.HasMore)
            await _ui.Run(screen.LoadOlderAsync);
        Assert.Equal(Enumerable.Range(0, 200).Select(i => i.ToString()), Shown(screen));
        Assert.Null(screen.Error);
    }

    /// <summary>Сервер сообщает о новых сообщениях уже после того, как страница истории с ними оказалась в кэше.</summary>
    [Fact]
    public async Task Page_may_come_before_the_updates()
    {
        Telegram.Receive(_anna, "0");
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        await Until(() => _ui.Run(() => !screen.IsLoading));
        Telegram.HoldUpdates = true;
        for (var i = 1; i < 5; i++)
            Telegram.Receive(_anna, $"{i}");
        await client.GetHistoryAsync(_anna, 0, 100, Token);
        _ui.Run(() => client.SendMessage(_anna, "моё"));
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        Telegram.Release(count => Enumerable.Range(0, count));
        await Until(() => _ui.Run(() => screen.Rows.Count == 6));
        Assert.Equal(["0", "1", "2", "3", "4", "моё"], Shown(screen));
        await Synced(client);
    }

    [Fact]
    public async Task Chat_from_a_notification_may_be_unknown_yet()
    {
        var client = await LogInAsync();
        await client.SuspendAsync();
        Telegram.LoseUpdate = () => true;
        var stranger = Telegram.AddUser(777, "Незнакомец");
        Telegram.Receive(stranger, "привет");
        var channel = Telegram.AddChannel(778, "Новый канал");
        Telegram.Receive(channel, "новость");
        Telegram.LoseUpdate = () => false;
        ChatScreen Start(PeerId chat) => _ui.Run(() =>
        {
            var opened = new ChatScreen(client, chat);
            _ = opened.OpenAsync();
            return opened;
        });
        var closed = Start(channel);
        _ui.Run(closed.Dispose); // не дождавшись
        var screen = Start(stranger);
        Assert.True(screen.IsLoading);
        client.Resume();
        await Until(() => _ui.Run(() => !screen.IsLoading));
        Assert.Equal((null, "Незнакомец", true), (screen.Error, screen.Title, screen.CanWrite));
        Assert.Equal(["привет"], Shown(screen));
        Assert.Empty(_ui.Errors);
        await Synced(client);
    }

    [Fact]
    public async Task Chat_closes_calmly_after_a_logout()
    {
        Telegram.Receive(_anna, "привет");
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        await Until(() => _ui.Run(() => !screen.IsLoading));
        await client.LogOutAsync(Token); // выйти могли и с другого устройства
        _ui.Run(() =>
        {
            screen.Seen(screen.Rows[^1]);
            screen.Typed("текст");
            screen.SaveDraft("текст");
            screen.Dispose();
        });
        Assert.Empty(_ui.Errors);
    }

    string[] Shown(ChatScreen screen) => _ui.Run(() => screen.Rows.Select(r => r.PlainText).ToArray());

    /// <summary>Пока приложение свёрнуто, в канале происходит столько, что сервер предложит начать историю заново.</summary>
    async Task<(TelegramClient Client, ChatScreen Screen)> LoseHistoryAsync(Action changes)
    {
        ClientTimings.Idle = TimeSpan.FromMinutes(10);
        for (var i = 0; i < 60; i++)
            Telegram.Receive(_channel, $"{i}");
        var client = await LogInAsync();
        var screen = Open(client, _channel);
        while (screen.HasMore)
            await _ui.Run(screen.LoadOlderAsync);
        await client.SuspendAsync();
        Telegram.LoseUpdate = () => true;
        changes();
        Telegram.LoseUpdate = () => false;
        Telegram.ChannelBoxSize = 3;
        return (client, screen);
    }

    [Fact]
    public async Task Reply_edit_delete_and_forward()
    {
        var question = Telegram.Receive(_group, "кто идёт?", from: 101);
        Telegram.Receive(_anna, "есть");
        var client = await LogInAsync();
        var screen = Open(client, _group);
        _ui.Run(() => screen.Reply(screen.Rows[0]));
        Assert.Same(screen.Rows[0], screen.Target);
        await _ui.Run(() => screen.SubmitAsync("я"));
        Assert.Null(screen.Target);
        await Expect(screen, "Анна: кто идёт?", "[Анна: кто идёт?] я ✓");

        var row = screen.Rows[1];
        Assert.True(_ui.Run(() => screen.CanEdit(row) && screen.CanDelete(row) && screen.CanDeleteForEveryone(row) && screen.CanForward(row) && screen.CanReply(row)));
        Assert.False(_ui.Run(() => screen.CanEdit(screen.Rows[0])));
        _ui.Run(() => screen.Edit(row));
        Assert.True(screen.IsEditing);
        await _ui.Run(() => screen.SubmitAsync("мы идём"));
        Assert.False(screen.IsEditing);
        await Expect(screen, "Анна: кто идёт?", "[Анна: кто идёт?] мы идём ✓");

        // Неудачная правка не теряет текст.
        Telegram.Override = call => call.Method == MessagesEditMessage.TLId ? new RpcErrorObject(400, "MESSAGE_EDIT_TIME_EXPIRED") : null;
        _ui.Run(() => screen.Edit(row));
        Assert.False(await _ui.Run(() => screen.SubmitAsync("поздно")));
        Assert.True(screen.IsEditing);
        Assert.Contains("прошло слишком много времени", screen.Error);
        Telegram.Override = _ => null;
        _ui.Run(screen.StopTargeting);

        Assert.True(await _ui.Run(() => screen.ForwardAsync(screen.Rows[0], _anna)));
        var other = Open(client, _anna);
        await Expect(other, "есть", "кто идёт? ✓");
        Assert.Equal("переслано от: Анна", other.Rows[1].Forwarded);

        _ui.Run(() => screen.Reply(screen.Rows[0]));
        Telegram.Delete(_group, question.Id);
        await Until(() => _ui.Run(() => screen.Rows.Count == 1));
        Assert.Null(screen.Target); // отвечать уже не на что
        Assert.True(await _ui.Run(() => screen.DeleteAsync(row, true)));
        await Expect(screen);
        await Synced(client);
    }

    [Fact]
    public async Task Text_photo_and_file_are_described()
    {
        var photo = Telegram.ReceivePhoto(_anna, new() { ["m"] = [1, 2], ["x"] = new byte[2000], ["y"] = new byte[9000] });
        var file = Telegram.ReceiveDocument(_anna, new byte[300_000], "отчёт.pdf");
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        var (first, second) = (screen.Rows[0], screen.Rows[1]);
        Assert.Equal((280, 140), (first.PictureWidth, first.PictureHeight));
        Assert.Equal([0xff, 0xd8], first.Placeholder[..2]);
        Assert.NotNull(first.Picture);
        Assert.Null(first.FileName);
        Assert.Equal(("отчёт.pdf", "293 КБ", null), (second.FileName, second.FileInfo, second.Picture));

        List<double> progress = [];
        _ui.Run(() => second.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(second.Progress)) progress.Add(second.Progress); });
        await using (var stream = await _ui.Run(() => screen.OpenFileAsync(second)))
            Assert.Equal(300_000, stream.Length);
        Assert.True(progress.Count >= 3 && progress[^1] == 0 && progress.Max() == 1);
        Telegram.ExpireReferences();
        Telegram.Delete(_anna, photo.Id);
        Assert.Null(await _ui.Run(() => screen.OpenFileAsync(first)));
        Assert.Contains("Файла больше нет", screen.Error);

        await _ui.Run(() => screen.SendFileAsync(new MemoryStream(new byte[100_000]), "фото.jpg", "image/jpeg", true, " подпись "));
        await Until(() => _ui.Run(() => screen.Rows[^1].State == MessageState.Sent));
        Assert.Equal("подпись", screen.Rows[^1].PlainText);
        Assert.NotNull(screen.Rows[^1].Picture);
        await Synced(client);
    }

    [Fact]
    public async Task Header_shows_who_is_typing_and_how_many_members()
    {
        Telegram.Receive(_group, "привет", from: 101);
        Telegram.Receive(_anna, "привет");
        var client = await LogInAsync();
        var group = Open(client, _group);
        Assert.Equal("3 участника", group.Status);
        Telegram.Send(new UpdateChatUserTyping { ChatId = 201, FromId = new PeerUser { UserId = 101 }, Action = new SendMessageTypingAction() });
        await Until(() => group.Status == "Анна печатает…");
        Telegram.Receive(_group, "вот", from: 101);
        await Until(() => group.Status == "3 участника"); // дописал
        _ui.Run(group.Dispose);

        var channel = Open(client, _channel);
        await Until(() => channel.Status == "12 345 участников".Replace(' ', '\u00a0').Replace("\u00a0участников", " участников") || channel.Status == "12 345 участников");
        _ui.Run(channel.Dispose);

        var anna = Open(client, _anna);
        Assert.Equal("был(а) давно", anna.Status);
        Telegram.Send(new UpdateUserStatus { UserId = 101, Status = new UserStatusOnline { Expires = int.MaxValue } });
        await Until(() => anna.Status == "в сети");
        _ui.Run(() => anna.Typed("п"));
        _ui.Run(() => anna.Typed("пр"));
        await Until(() => Server.Locked(() => Telegram.Methods.Count(m => m == MessagesSetTyping.TLId)) == 1); // не чаще раза в пять секунд
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Draft_survives_leaving_the_chat()
    {
        Telegram.Receive(_anna, "привет");
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        _ui.Run(() => screen.SaveDraft("недописан"));
        _ui.Run(screen.Dispose);
        client = await ReopenAsync(client);
        screen = Open(client, _anna);
        Assert.Equal("недописан", screen.Draft);
        await _ui.Run(() => screen.SubmitAsync("недописанное"));
        _ui.Run(screen.Dispose);
        Assert.Equal("", Open(client, _anna).Draft); // отправленное черновиком не остаётся
    }

    [Theory, InlineData(true, "подписаться"), InlineData(false, "вступить")]
    public async Task Open_channel_can_be_joined(bool isBroadcast, string title)
    {
        var news = Telegram.AddPublicChannel(900, "Новости", "news", isBroadcast);
        Telegram.Receive(news, "первая");
        Telegram.Receive(news, "вторая");
        Telegram.Receive(_anna, "привет");
        var client = await LogInAsync();
        await client.ResolveUsernameAsync("news", Token);
        var screen = Open(client, news);
        Assert.Equal(["первая", "вторая"], Shown(screen));
        Assert.Equal((title, null, !isBroadcast), (screen.JoinTitle, screen.Note, screen.CanWrite));
        await Synced(client);
        Assert.Null(client.GetChat(news));

        Telegram.Receive(news, "вышла, пока канал был на экране"); // без подписки сервер об этом не сообщает
        await Task.Delay(100, Token);
        Assert.Equal(2, _ui.Run(() => screen.Rows.Count));
        await _ui.Run(screen.JoinAsync);
        Assert.Equal((null, null, false), (screen.JoinTitle, screen.Error, screen.IsJoining)); // сразу, а не с новым постом
        Telegram.Receive(news, "после подписки");
        string[] expected = ["первая", "вторая", "вышла, пока канал был на экране", .. isBroadcast ? Array.Empty<string>() : ["теперь с нами"], "после подписки"];
        await Until(() => Shown(screen).SequenceEqual(expected));
        Assert.Equal(isBroadcast ? Texts.CannotWrite : null, screen.Note);
        await Synced(client);
        Assert.NotNull(client.GetChat(news));
        Assert.Empty(_ui.Errors);
    }

    [Theory, InlineData(true, true), InlineData(true, false), InlineData(false, true), InlineData(false, false)]
    public async Task Channel_can_be_left(bool isBroadcast, bool isPublic)
    {
        var news = Telegram.AddPublicChannel(900, "Новости", isPublic ? "news" : null, isBroadcast);
        Telegram.Receive(news, "первая");
        Telegram.Receive(_anna, "привет");
        Telegram.Join(news);
        var client = await LogInAsync();
        await Synced(client);
        var screen = Open(client, news);
        var title = isBroadcast ? "отписаться" : "выйти из группы";
        Assert.Equal((title, null), (screen.LeaveTitle, screen.JoinTitle));

        var host = new FakeHost();
        host.Confirm(false);
        Assert.False(await _ui.Run(() => screen.LeaveAsync(host))); // передумал
        Assert.NotNull(client.GetChat(news));
        Assert.DoesNotContain(ChannelsLeaveChannel.TLId, Telegram.Methods);

        host.Confirm();
        Assert.True(await _ui.Run(() => screen.LeaveAsync(host)));
        Assert.Equal((isBroadcast ? "Отписаться от канала?|" : "Выйти из группы?|") + title, host.Log[^1]);
        Assert.Contains(isPublic ? "он открыт для всех" : "только по приглашению", host.Explanation);
        Assert.Null(client.GetChat(news));
        _ui.Run(() => screen.SaveDraft("недописанное"));
        _ui.Run(screen.Dispose);
        await Synced(client);
        Assert.DoesNotContain(MessagesSaveDraft.TLId, Telegram.Methods);
        client = await ReopenAsync(client);
        await Synced(client);
        Assert.Null(client.GetChat(news));
        Assert.Empty(_ui.Errors);
        if (!isPublic)
            return;

        screen = Open(client, news); // передумал и вернулся
        Assert.Null(screen.LeaveTitle);
        await _ui.Run(screen.JoinAsync);
        Assert.Equal((title, null), (screen.LeaveTitle, screen.JoinTitle));
        await Synced(client);
    }

    [Fact]
    public async Task Own_channel_cannot_be_left()
    {
        ((Channel)Telegram.Groups[_channel]).Creator = true;
        Telegram.Receive(_channel, "моё");
        var client = await LogInAsync();
        var screen = Open(client, _channel);
        Assert.Null(screen.LeaveTitle);
        Assert.False(await _ui.Run(() => screen.LeaveAsync(new FakeHost())));
        Assert.Null(Open(client, _anna).LeaveTitle);
    }

    /// <summary>Приглашение пришло в переписке с Анной.</summary>
    async Task<(TelegramClient Client, ChatScreen Screen, FakeHost Host)> Invited()
    {
        Telegram.Receive(_anna, "заходи");
        var client = await LogInAsync();
        return (client, Open(client, _anna), new FakeHost());
    }

    [Theory, InlineData("канал", "подписаться"), InlineData("супергруппа", "вступить"), InlineData("группа", "вступить")]
    public async Task Invite_shows_the_chat_and_lets_in(string kind, string action)
    {
        Telegram.AddPublicChannel(899, "Посторонний", null);
        var place = kind switch
        {
            "канал" => Telegram.AddPublicChannel(900, "Закрытый клуб", null), "супергруппа" => Telegram.AddChannel(900, "Закрытый клуб"), _ => Telegram.AddGroup(900, "Закрытый клуб"),
        };
        if (place.IsChannel)
            Telegram.Receive(place, "до нас");
        Telegram.AddInvite("AbCd", place);
        var (client, screen, host) = await Invited();

        host.Confirm(false);
        Assert.True((await _ui.Run(() => screen.AcceptInviteAsync(host, "AbCd"))).IsEmpty);
        Assert.Equal("Закрытый клуб|" + action, host.Log[^1]);
        Assert.Equal((kind == "канал" ? "Канал, 21 подписчик" : "Группа, 21 участник") + "\n\nО чём здесь говорят", host.Explanation);
        Assert.DoesNotContain(MessagesImportChatInvite.TLId, Telegram.Methods); // посмотреть — ещё не значит вступить

        host.Confirm();
        Assert.Equal(place, await _ui.Run(() => screen.AcceptInviteAsync(host, "AbCd")));
        Assert.Null(screen.Error);
        await Until(() => client.GetChat(place) != null);
        Telegram.Receive(place, "после нас");
        await Synced(client);
        var opened = Open(client, place);
        await Until(() => Shown(opened)[^1] == "после нас");
        Assert.Null(opened.JoinTitle);

        // Второй раз спрашивать не о чем: чат просто открывается.
        var questions = host.Log.Count;
        Assert.Equal(place, await _ui.Run(() => screen.AcceptInviteAsync(host, "AbCd")));
        Assert.Equal(questions, host.Log.Count);
        Assert.True(host.IsDone);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Left_group_can_be_entered_again_by_invite()
    {
        Telegram.Receive(_group, "старое");
        var (client, screen, host) = await Invited();
        var group = Open(client, _group);
        host.Choose("выйти, а переписку оставить");
        await _ui.Run(() => group.LeaveAsync(host));
        Telegram.Invites["back"] = (_group, new ChatInvite { Title = "Группа", Photo = new PhotoEmpty(), ParticipantsCount = 3 });
        host.Confirm();
        Assert.Equal(_group, await _ui.Run(() => screen.AcceptInviteAsync(host, "back")));
        var again = Open(client, _group);
        Assert.Equal(["старое", "вышел", "теперь с нами"], Shown(again));
        Assert.True(again.CanWrite);
        await Synced(client);
    }

    [Fact]
    public async Task Invite_may_be_refused()
    {
        Telegram.AddInvite("ask", Telegram.AddPublicChannel(900, "По заявкам", null), info => info.RequestNeeded = true);
        Telegram.AddInvite("scam", Telegram.AddPublicChannel(901, "Обман", null), info => (info.Scam, info.About, info.ParticipantsCount) = (true, null, 0));
        var (client, screen, host) = await Invited();

        host.Confirm();
        Assert.True((await _ui.Run(() => screen.AcceptInviteAsync(host, "ask"))).IsEmpty);
        Assert.Equal(["По заявкам|подать заявку", Texts.JoinRequested], host.Log);
        Assert.EndsWith("Вступление одобряет администратор.", host.Explanation);

        host.Confirm(false);
        await _ui.Run(() => screen.AcceptInviteAsync(host, "scam"));
        Assert.Equal("Канал\n\nОсторожно: Telegram пометил этот чат как мошеннический.", host.Explanation);

        await _ui.Run(() => screen.AcceptInviteAsync(host, "old"));
        Assert.Equal("Приглашение больше не действует.", screen.Error);

        // Платное приглашение: деньги приложение не тратит и вступить не пробует.
        var price = new TLOpaque([.. BitConverter.GetBytes(0x05416d58), .. BitConverter.GetBytes(2592000), .. BitConverter.GetBytes(100L)]);
        Telegram.AddInvite("paid", Telegram.AddPublicChannel(902, "За деньги", null), info => info.SubscriptionPricing = price);
        var tries = Telegram.Methods.Count(m => m == MessagesImportChatInvite.TLId);
        Assert.True((await _ui.Run(() => screen.AcceptInviteAsync(host, "paid"))).IsEmpty);
        Assert.StartsWith("Это платная подписка", host.Log[^1]);
        Assert.Equal(tries, Telegram.Methods.Count(m => m == MessagesImportChatInvite.TLId));
        Assert.Null(screen.Error);

        // Канал, который разрешено смотреть не вступая.
        Telegram.Override = call => call.Method == MessagesCheckChatInvite.TLId
            ? new ChatInvitePeek { Chat = Telegram.Groups[PeerId.Channel(901)], Expires = 2000000000 } : null;
        host.Confirm(false);
        await _ui.Run(() => screen.AcceptInviteAsync(host, "peek"));
        Assert.Equal(("Обман|подписаться", "Канал"), (host.Log[^1], host.Explanation));
        Assert.True(host.IsDone);
        await Synced(client);
        Assert.Empty(_ui.Errors);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Small_group_can_be_left(bool deletes)
    {
        for (var i = 0; i < 9; i++)
            Telegram.Receive(_group, "сообщение " + i);
        Telegram.Receive(_anna, "привет");
        var twin = Telegram.AddChannel(_group.Id, "Канал с тем же номером");
        Telegram.Receive(twin, "он ни при чём");
        Telegram.HistoryPageSize = 4; // переписку сервер удаляет частями
        var client = await LogInAsync();
        await Synced(client);
        var screen = Open(client, _group);
        Assert.Equal("выйти из группы", screen.LeaveTitle);

        var host = new FakeHost();
        host.Choose(null);
        Assert.False(await _ui.Run(() => screen.LeaveAsync(host)));
        Assert.DoesNotContain(MessagesDeleteChatUser.TLId, Telegram.Methods);

        host.Choose(deletes ? "выйти и удалить переписку у себя" : "выйти, а переписку оставить");
        Assert.Equal(deletes, await _ui.Run(() => screen.LeaveAsync(host)));
        Assert.Null(screen.Error);
        Assert.Equal(deletes, client.GetChat(_group) == null);
        Assert.Equal(deletes, Telegram.Methods.Contains(MessagesDeleteHistory.TLId));
        await Until(() => screen.LeaveTitle == null && !screen.CanWrite);
        Assert.Equal(Texts.CannotWrite, screen.Note);
        if (!deletes)
            await Until(() => Shown(screen)[^1] == "вышел");
        await Synced(client);
        Telegram.Receive(twin, "и работает дальше");
        Telegram.Receive(_anna, "ещё");
        await Synced(client);
        client = await ReopenAsync(client);
        await Synced(client);
        Assert.Equal(deletes, client.GetChat(_group) == null);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Failed_leaving_keeps_the_channel()
    {
        Telegram.Receive(_channel, "новость");
        var client = await LogInAsync();
        var screen = Open(client, _channel);
        Telegram.Override = call => call.Method == ChannelsLeaveChannel.TLId ? new RpcErrorObject(400, "USER_CREATOR") : null;
        var host = new FakeHost();
        host.Confirm();
        Assert.False(await _ui.Run(() => screen.LeaveAsync(host)));
        Assert.StartsWith("Это ваш канал", screen.Error);
        Assert.NotNull(client.GetChat(_channel));
        await Synced(client);
    }

    [Fact]
    public async Task Joining_survives_closing_the_screen()
    {
        var news = Telegram.AddPublicChannel(900, "Новости", "news");
        Telegram.Receive(news, "первая");
        var client = await LogInAsync();
        await client.ResolveUsernameAsync("news", Token);
        var screen = Open(client, news);
        var joining = _ui.Run(() =>
        {
            var task = screen.JoinAsync();
            screen.Dispose(); // нажали и сразу ушли назад
            return task;
        });
        await joining;
        await Until(() => client.GetChat(news) != null);
        await Synced(client);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Channel_joined_from_another_device_fills_the_open_screen()
    {
        var news = Telegram.AddPublicChannel(900, "Новости", "news");
        Telegram.Receive(news, "первая");
        var client = await LogInAsync();
        await client.ResolveUsernameAsync("news", Token);
        var screen = Open(client, news);
        Telegram.Receive(news, "вторая");
        Telegram.Join(news);
        await Until(() => Shown(screen).SequenceEqual(["первая", "вторая"]));
        await Until(() => screen.JoinTitle == null);
        await Synced(client);
    }

    [Fact]
    public async Task Joining_may_need_an_approval_or_fail()
    {
        var news = Telegram.AddPublicChannel(900, "Новости", "news");
        ((Channel)Telegram.Groups[news]).JoinRequest = true;
        Telegram.Receive(news, "первая");
        var client = await LogInAsync();
        await client.ResolveUsernameAsync("news", Token);
        var screen = Open(client, news);
        Assert.Equal("подать заявку", screen.JoinTitle);

        TLObject answer = new RpcErrorObject(400, "CHANNELS_TOO_MUCH");
        Telegram.Override = call => call.Method == ChannelsJoinChannel.TLId ? answer : null;
        await _ui.Run(screen.JoinAsync);
        Assert.StartsWith("Вы уже состоите в стольких", screen.Error);
        Assert.Equal(("подать заявку", null), (screen.JoinTitle, screen.Note));

        answer = new MessagesChatInviteJoinResultWebView { BotId = 1, QueryId = 2, Users = [] };
        await _ui.Run(screen.JoinAsync);
        Assert.Equal((Texts.JoinNeedsCheck, "подать заявку"), (screen.Error, screen.JoinTitle));

        answer = new RpcErrorObject(400, "INVITE_REQUEST_SENT");
        await _ui.Run(screen.JoinAsync);
        Assert.Equal((null, null, Texts.JoinRequested), (screen.Error, screen.JoinTitle, screen.Note));

        Telegram.Join(news); // одобрили
        await Until(() => screen.Note == Texts.CannotWrite);
        Assert.Null(screen.JoinTitle);
        await Synced(client);
    }

    [Fact]
    public async Task Broadcast_channel_cannot_be_written_to()
    {
        Telegram.Receive(_channel, "новость");
        ((Channel)Telegram.Groups[_channel]).Broadcast = true;
        ((Channel)Telegram.Groups[_channel]).Megagroup = false;
        var client = await LogInAsync();
        var screen = Open(client, _channel);
        Assert.False(screen.CanWrite);
        Assert.False(_ui.Run(() => screen.CanReply(screen.Rows[0]) || screen.CanDelete(screen.Rows[0])));
        _ui.Run(screen.Dispose);
        Telegram.Receive(_channel, "ещё");
        await Task.Delay(50, Token);
        Assert.Single(screen.Rows); // закрытый экран не меняется
    }

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
        GC.SuppressFinalize(this);
    }
}
