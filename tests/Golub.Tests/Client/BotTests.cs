using Golub.Client;
using Golub.Screens;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

/// <summary>Кнопки ботов и их запуск.</summary>
public class BotTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly UiThread _ui = new();
    readonly FakeHost _host = new();
    readonly PeerId _bot, _group;

    public BotTests()
    {
        _bot = Telegram.AddBot(700, "Почтальон", "postbot");
        _group = Telegram.AddGroup(201, "Группа");
        Telegram.Receive(Telegram.AddUser(101, "Анна"), "привет");
    }

    ChatScreen Open(TelegramClient client, PeerId chat, string start = null)
    {
        var screen = _ui.Run(() => new ChatScreen(client, chat, start));
        _ui.Run(screen.OpenAsync).GetAwaiter().GetResult();
        return screen;
    }

    Task<TextPart> Press(ChatScreen screen, MessageRow row, string text) =>
        _ui.Run(() => screen.PressAsync(_host, row, (row?.Buttons ?? screen.Keyboard).SelectMany(r => r).Single(b => b.Text == text)));

    static string[] Labels(BotButton[][] rows) => rows == null ? null : [.. rows.Select(row => string.Join("|", row.Select(b => b.Text)))];

    string[] Shown(ChatScreen screen) => _ui.Run(() => screen.Rows.Select(row => string.Concat(row.Text.Select(part => part.Text))).ToArray());

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
    }

    [Fact]
    public async Task Press_reaches_the_bot_and_its_answer_is_shown()
    {
        var offer = Telegram.Offer(_bot, "Выбирайте", FakeTelegram.Inline(("Да", FakeTelegram.Callback("yes")), ("Нет", FakeTelegram.Callback("no")), ("Ещё", FakeTelegram.Callback("more")), ("Сайт", FakeTelegram.Callback("site"))));
        Telegram.OnPress = data => data switch
        {
            "yes" => new MessagesBotCallbackAnswer { Message = "принято" },
            "no" => new MessagesBotCallbackAnswer { Message = "нельзя", Alert = true },
            "more" => new MessagesBotCallbackAnswer { Message = new string('ы', 100) },
            _ => new MessagesBotCallbackAnswer { Url = "https://example.com/x" },
        };
        var client = await LogInAsync();
        var screen = Open(client, _bot);
        var row = screen.Rows[0];
        Assert.Equal(["Да|Нет|Ещё|Сайт"], Labels(row.Buttons));

        Assert.Null(await Press(screen, row, "Да"));
        Assert.Equal("принято", screen.Status);
        Assert.Empty(_host.Log); // короткий ответ не прерывает
        await Press(screen, row, "Нет");
        await Press(screen, row, "Ещё");
        Assert.Equal(["нельзя", new string('ы', 100)], _host.Log);
        var link = await Press(screen, row, "Сайт");
        Assert.Equal("https://example.com/x", link.Link.AbsoluteUri);
        Assert.True(AdRow.NeedsQuestion(link));
        Assert.Equal(["yes", "no", "more", "site"], Telegram.Presses);

        // Бот меняет текст, а кнопки — нет: они остаются теми же объектами. Потом меняет и их.
        var before = row.Buttons;
        Telegram.Edit(_bot, offer.Id, "Спасибо");
        await Until(() => Shown(screen)[0] == "Спасибо");
        Assert.Same(before, row.Buttons);
        Assert.Null(screen.Error);
        Assert.Empty(_ui.Errors);
        await Synced(client);
    }

    [Theory, InlineData(400, "BOT_RESPONSE_TIMEOUT"), InlineData(-503, "Timeout")]
    public async Task Silent_bot_is_not_pressed_twice(int code, string error)
    {
        Telegram.Offer(_bot, "Купить?", FakeTelegram.Inline(("Купить", FakeTelegram.Callback("buy"))));
        Telegram.OnPress = _ => new RpcErrorObject(code, error);
        var client = await LogInAsync();
        var screen = Open(client, _bot);
        await Press(screen, screen.Rows[0], "Купить");
        await Task.Delay(300, Token);
        Assert.Equal(["buy"], Telegram.Presses); // запрос сам не повторяется
        Assert.Equal(("бот не отвечает", null, false), (screen.Status, screen.Error, screen.Rows[0].Buttons[0][0].IsBusy));
    }

    [Fact]
    public async Task Button_waits_for_its_answer()
    {
        Telegram.Offer(_bot, "Долго", FakeTelegram.Inline(("Ждать", FakeTelegram.Callback("wait"))));
        var gate = new ManualResetEventSlim();
        Telegram.OnPress = _ => { gate.Wait(5000); return new MessagesBotCallbackAnswer(); };
        var client = await LogInAsync();
        var screen = Open(client, _bot);
        var button = screen.Rows[0].Buttons[0][0];
        var first = Press(screen, screen.Rows[0], "Ждать");
        Assert.True(button.IsBusy);
        Assert.Null(await Press(screen, screen.Rows[0], "Ждать")); // второе нажатие, пока бот думает
        gate.Set();
        await first;
        Assert.False(button.IsBusy);
        Assert.Single(Telegram.Presses);
    }

    [Fact]
    public async Task Every_kind_of_button_does_something_sensible()
    {
        Telegram.Offer(_bot, "Разное", FakeTelegram.Inline(
            ("сайт", new InlineButtonTypeUrl { Url = "https://example.com/" }),
            ("чат", new InlineButtonTypeUrl { Url = "https://t.me/postbot?start=ref_1" }),
            ("внутри", new InlineButtonTypeUrl { Url = "tg://resolve?domain=postbot&start=x" }),
            ("вход", new InlineButtonTypeUrlAuth { Url = "https://login.example/", ButtonId = 5 }),
            ("опасно", new InlineButtonTypeUrl { Url = "ms-settings:lock" }),
            ("человек", new InlineButtonTypeUserProfile { UserId = 101 }),
            ("код", new InlineButtonTypeCopy { CopyText = "ABC-123" }),
            ("пароль", new InlineButtonTypeCallback { Data = [1], RequiresPassword = true }),
            ("оплата", new InlineButtonTypeOpaque(BitConverter.GetBytes(0x48bad7a5))),
            ("надпись", new InlineButtonTypeDisabled())));
        var client = await LogInAsync();
        var screen = Open(client, _bot);
        var row = screen.Rows[0];
        Assert.Equal("https://example.com/", (await Press(screen, row, "сайт")).Link.AbsoluteUri);
        var chat = await Press(screen, row, "чат");
        Assert.Equal(("postbot", "ref_1"), (chat.Username, chat.Start));
        chat = await Press(screen, row, "внутри");
        Assert.Equal(("postbot", "x"), (chat.Username, chat.Start));
        Assert.Equal("https://login.example/", (await Press(screen, row, "вход")).Link.AbsoluteUri);
        Assert.Equal(PeerId.User(101), (await Press(screen, row, "человек")).Person);
        Assert.Empty(_host.Log);
        Assert.Null(await Press(screen, row, "опасно"));
        Assert.Null(await Press(screen, row, "код"));
        Assert.Null(await Press(screen, row, "пароль"));
        Assert.Null(await Press(screen, row, "оплата"));
        Assert.Null(await Press(screen, row, "надпись"));
        Assert.Equal([Texts.ButtonIsUseless, "текст: ABC-123", Texts.ButtonNeedsPassword, Texts.ButtonIsUseless], _host.Log);
        Assert.Empty(Telegram.Presses);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Keyboard_follows_the_last_word_of_the_bot()
    {
        Telegram.Offer(_bot, "Меню", FakeTelegram.Keys("Погода", "Курс"));
        Telegram.Receive(_bot, "просто сообщение");
        var client = await LogInAsync();
        var screen = Open(client, _bot);
        Assert.Equal(["Погода|Курс"], Labels(screen.Keyboard));
        await Press(screen, null, "Погода");
        await Until(() => Shown(screen)[^1] == "Погода");
        Assert.Equal(0, screen.Rows[^1].ReplyToId);
        Assert.NotNull(screen.Keyboard); // не одноразовая

        var once = FakeTelegram.Keys("Да", "Нет");
        once.SingleUse = true;
        Telegram.Offer(_bot, "Точно?", once);
        await Until(() => Labels(screen.Keyboard)?[0] == "Да|Нет");
        await Press(screen, null, "Да");
        Assert.Null(screen.Keyboard);
        await Until(() => client.GetOutgoing(_bot).Count == 0);
        await Synced(client);
        Assert.Null(screen.Keyboard);
        Assert.Null(Open(client, _bot).Keyboard); // и при следующем открытии её нет

        // Ответить можно и своими словами, а не кнопкой.
        Telegram.Offer(_bot, "Уверены?", once);
        await Until(() => screen.Keyboard != null);
        await _ui.Run(() => screen.SubmitAsync("не знаю"));
        Assert.Null(screen.Keyboard);

        Telegram.Offer(_bot, "Ещё раз", FakeTelegram.Keys("Снова"));
        await Until(() => screen.Keyboard != null);
        Telegram.Offer(_bot, "Всё", new ReplyKeyboardHide());
        await Until(() => screen.Keyboard == null);
        Telegram.Offer(_bot, "Как вас зовут?", new ReplyKeyboardForceReply());
        await Until(() => screen.Target != null);
        Assert.Equal("Как вас зовут?", screen.TargetText);
        Assert.Empty(_ui.Errors);
        await Synced(client);
    }

    [Fact]
    public async Task Next_question_may_come_before_the_answer_is_sent()
    {
        var once = FakeTelegram.Keys("Да", "Нет");
        once.SingleUse = true;
        Telegram.Offer(_bot, "Первый?", once);
        var client = await LogInAsync();
        var screen = Open(client, _bot);
        Telegram.Override = call => call.Method == MessagesSendMessage.TLId ? new RpcErrorObject(500, "INTERNAL") : null; // связь плохая
        await Press(screen, null, "Да");
        Assert.Null(screen.Keyboard);
        Telegram.Receive(_bot, "просто сообщение");
        await Until(() => Shown(screen).Contains("просто сообщение"));
        Assert.Null(screen.Keyboard); // на первый вопрос ответ уже дан, хоть и не ушёл

        var second = FakeTelegram.Keys("Ещё", "Хватит");
        second.SingleUse = true;
        Telegram.Offer(_bot, "Второй?", second);
        await Until(() => Labels(screen.Keyboard)?[0] == "Ещё|Хватит");
        Telegram.Override = _ => null;
        await Until(() => client.GetOutgoing(_bot).Count == 0);
        await Synced(client);
        Assert.Equal(["Первый?", "просто сообщение", "Второй?", "Да"], Shown(screen)); // дошёл позже второго вопроса, но отвечал на первый
        await Task.Delay(50, Token);
        await Press(screen, null, "Хватит");
        Assert.Null(screen.Keyboard);
        await Synced(client);
        Assert.Null(screen.Keyboard);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Group_keyboard_is_only_for_those_it_is_meant_for()
    {
        Telegram.Offer(_group, "Кому?", new ReplyKeyboardMarkup { Selective = true, Rows = FakeTelegram.Keys("Мне").Rows }, from: 700);
        var client = await LogInAsync();
        var screen = Open(client, _group);
        Assert.Null(screen.Keyboard);
        var mine = Telegram.Offer(_group, "Вам", new ReplyKeyboardMarkup { Selective = true, Rows = FakeTelegram.Keys("Мне").Rows }, from: 700, mentioned: true);
        await Until(() => screen.Keyboard != null);
        await Press(screen, null, "Мне");
        await Until(() => Shown(screen)[^1] == "Мне");
        Assert.Equal(mine.Id, screen.Rows[^1].ReplyToId); // в группе бот иначе не поймёт, кому отвечают
        await Synced(client);
    }

    [Fact]
    public async Task Phone_number_is_shared_only_after_a_question()
    {
        Telegram.Offer(_bot, "Ваш номер?", new ReplyKeyboardMarkup
        {
            SingleUse = true, Rows = [new() { Buttons = [new() { Text = "Сообщить", Type = new ButtonTypeRequestPhone() }, new() { Text = "Опрос", Type = new ButtonTypeOpaque([.. BitConverter.GetBytes(0xaacfff84), 0, 0, 0, 0]) }] }],
        });
        var client = await LogInAsync();
        var screen = Open(client, _bot);
        await Press(screen, null, "Опрос");
        Assert.Equal(Texts.ButtonIsUseless, _host.Log[^1]);
        _host.Confirm(false);
        await Press(screen, null, "Сообщить");
        Assert.Equal(("Сообщить боту свой номер?|сообщить", "+79990000000"), (_host.Log[^1], _host.Explanation));
        Assert.DoesNotContain(MessagesSendMedia.TLId, Telegram.Methods);
        Assert.NotNull(screen.Keyboard);
        _host.Confirm();
        await Press(screen, null, "Сообщить");
        await Until(() => screen.Rows.Count == 2);
        Assert.Contains("+79990000000", Shown(screen)[1]);
        Assert.Null(screen.Keyboard);
        await Synced(client);
    }

    [Fact]
    public async Task Bot_replaces_buttons_in_a_shown_message()
    {
        // Так устроены меню почти всех ботов: сообщение одно, а кнопки в нём сменяются.
        var menu = Telegram.Offer(_bot, "Меню", FakeTelegram.Inline(("Настройки", FakeTelegram.Callback("settings"))));
        Telegram.OnPress = data =>
        {
            Telegram.ChangeOffer(_bot, menu.Id, data == "settings" ? "Настройки" : "Меню",
                data == "settings" ? FakeTelegram.Inline(("Звук", FakeTelegram.Callback("sound")), ("Назад", FakeTelegram.Callback("back"))) : null);
            return new MessagesBotCallbackAnswer();
        };
        var client = await LogInAsync();
        var screen = Open(client, _bot);
        await Press(screen, screen.Rows[0], "Настройки");
        await Until(() => Labels(screen.Rows[0].Buttons)?[0] == "Звук|Назад");
        Assert.Equal(["Настройки"], Shown(screen));
        await Press(screen, screen.Rows[0], "Назад");
        await Until(() => screen.Rows[0].Buttons == null);
        Assert.Equal(["Меню"], Shown(screen));
        await Synced(client);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Commands_are_listed_and_pressed_in_the_text()
    {
        Telegram.Describe(700, "Приношу письма", ("start", "Начать"), ("help", "Помощь"));
        Telegram.Command(_bot, "Наберите /help или просто пишите", 9, 5);
        var client = await LogInAsync();
        var screen = Open(client, _bot);
        await Until(() => screen.Commands.Count == 2);
        Assert.Equal([("/start", "Начать", "/start"), ("/help", "Помощь", "/help")], screen.Commands.Select(c => (c.Name, c.Description, c.Full)));
        var link = screen.Rows[0].Text.Single(part => part.IsLink);
        Assert.Equal(("/help", "/help"), (link.Text, link.Command));
        _ui.Run(() => screen.SendCommand(link.Command));
        await Until(() => Shown(screen)[^1] == "/help");
        await Until(() => client.GetOutgoing(_bot).Count == 0);
        await Synced(client);

        // В группе команда уходит с именем бота, если понятно, чья она.
        Telegram.AddBot(701, "Второй", "second");
        Telegram.Describe(701, "", ("help", "Тоже помощь"), ("play", "Играть"));
        Telegram.Command(_group, "/play", 0, 5, from: 701);
        Telegram.Command(_group, "/help", 0, 5, from: 700);
        screen = Open(client, _group);
        await Until(() => screen.Commands.Count == 4);
        Assert.Equal(["/start@postbot", "/help@postbot", "/help@second", "/play@second"], screen.Commands.Select(c => c.Full));
        foreach (var command in new[] { "/play", "/help", "/play@other" })
            _ui.Run(() => screen.SendCommand(command));
        await Until(() => Shown(screen) is [.., "/play@second", "/help", "/play@other"]);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Command_does_nothing_where_one_cannot_write()
    {
        var channel = Telegram.AddPublicChannel(900, "Новости", "news");
        Telegram.Join(channel);
        Telegram.Command(channel, "/start", 0, 6);
        var client = await LogInAsync();
        var screen = Open(client, channel);
        _ui.Run(() => screen.SendCommand("/start"));
        Assert.Empty(client.GetOutgoing(channel));
        Assert.Empty(screen.Commands);
        await Synced(client);
    }

    [Fact]
    public async Task Place_is_shared_only_after_a_question()
    {
        Telegram.Offer(_bot, "Где вы?", new ReplyKeyboardMarkup { Rows = [new() { Buttons = [new() { Text = "Здесь", Type = new ButtonTypeRequestGeoLocation() }] }] });
        var client = await LogInAsync();
        var screen = Open(client, _bot);
        _host.Confirm(false);
        await Press(screen, null, "Здесь");
        Assert.Equal("Сообщить боту, где вы?|сообщить", _host.Log[^1]);
        _host.Confirm(); // а телефон место не определил
        await Press(screen, null, "Здесь");
        Assert.Equal(Texts.NoPlace, _host.Log[^1]);
        Assert.DoesNotContain(MessagesSendMedia.TLId, Telegram.Methods);
        _host.Place = new Place(55.75, 37.62);
        _host.Confirm();
        await Press(screen, null, "Здесь");
        await Until(() => screen.Rows.Count == 2);
        var sent = (GeoPoint)((MessageMediaGeo)((Message)Telegram[_bot].Top).Media).Geo;
        Assert.Equal((55.75, 37.62), (sent.Lat, sent.Long));
        await Synced(client);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task New_bot_is_started_by_a_button()
    {
        Telegram.Describe(700, "Приношу письма");
        var client = await LogInAsync();
        await client.ResolveUsernameAsync("postbot", Token);
        var screen = Open(client, _bot);
        Assert.Equal("запустить", screen.JoinTitle);
        await Until(() => screen.Note == "Приношу письма"); // видно, что за бот, ещё до запуска
        await _ui.Run(screen.JoinAsync);
        Assert.Equal((null, null), (screen.JoinTitle, screen.Note));
        await Until(() => Shown(screen) is ["/start"]);
        await Synced(client);
        Assert.Null(Open(client, _bot).JoinTitle);

        // Ссылка с параметром предлагает запуск и там, где переписка уже есть.
        screen = Open(client, _bot, "ref_1");
        Assert.Equal("запустить", screen.JoinTitle);
        Telegram.Override = call => call.Method == MessagesStartBot.TLId ? new RpcErrorObject(400, "YOU_BLOCKED_USER") : null;
        await _ui.Run(screen.JoinAsync);
        Assert.StartsWith("Вы заблокировали", screen.Error);
        Assert.Equal("запустить", screen.JoinTitle);
        Telegram.Override = _ => null;
        await _ui.Run(screen.JoinAsync);
        await Until(() => Shown(screen)[^1] == "/start ref_1");
        Assert.Equal((null, null), (screen.JoinTitle, screen.Error));
        await Synced(client);
        Assert.Null(Open(client, PeerId.User(101)).JoinTitle); // человека не запускают
        Assert.Empty(_ui.Errors);
    }
}
