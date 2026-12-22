using System.Collections.Concurrent;
using Golub.Client;
using Golub.Screens;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

public class ScreenTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly UiThread _ui = new();
    readonly ConcurrentQueue<string> _changes = [];
    int _steps, _loggedIn;

    LoginScreen Open(TelegramClient client) => _ui.Run(() =>
    {
        var screen = new LoginScreen(client);
        screen.PropertyChanged += (_, e) =>
        {
            Assert.Same(_ui, SynchronizationContext.Current);
            _changes.Enqueue(e.PropertyName);
        };
        screen.StepChanged += () => _steps++;
        screen.LoggedIn += () => _loggedIn++;
        return screen;
    });

    Task Submit(LoginScreen screen, string answer) => _ui.Run(() => screen.SubmitAsync(answer));

    [Fact]
    public async Task Phone_code_and_password_lead_to_the_chats()
    {
        Telegram.Password = " секрет ";
        var client = await OpenAsync();
        var screen = Open(client);
        Assert.Equal(("номер телефона", LoginInput.Phone, "+"), (screen.Title, screen.Input, screen.InitialAnswer));
        await Until(() => client.IsConnected); // ключ создаётся, пока человек вводит номер

        await Submit(screen, "  ");
        Assert.Equal("Заполните поле.", screen.Error);
        await Submit(screen, "+7 (999) 000-00-00");
        Assert.Equal((LoginInput.Digits, false, null), (screen.Input, screen.IsBusy, screen.Error));
        Assert.Contains("+79990000000. Код отправлен в Telegram на другом устройстве, цифр: 5.", screen.Explanation);
        Assert.Equal("не пришёл? прислать по SMS", screen.Alternative);

        await Submit(screen, "11111");
        Assert.Equal(("Неверный код.", LoginInput.Digits), (screen.Error, screen.Input));
        await _ui.Run(() => screen.TypedAsync("1234"));
        Assert.Equal(LoginInput.Digits, screen.Input);
        await _ui.Run(() => screen.TypedAsync("12 345")); // последняя цифра отправляет код сама
        Assert.Equal(("облачный пароль", LoginInput.Password), (screen.Title, screen.Input));
        Assert.Contains("Подсказка: подсказка", screen.Explanation);

        await Submit(screen, "секрет"); // пробелы в пароле важны
        Assert.Equal("Неверный пароль.", screen.Error);
        Assert.Equal(0, _loggedIn);
        await Submit(screen, " секрет ");
        Assert.Equal((1, true, false), (_loggedIn, client.IsLoggedIn, screen.IsBusy));
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Number_can_be_corrected()
    {
        var client = await OpenAsync();
        var screen = Open(client);
        Assert.False(_ui.Run(screen.GoBack)); // с первого шага «Назад» закрывает приложение
        await Submit(screen, "79990000000");
        Assert.True(_ui.Run(screen.GoBack));
        Assert.Equal((LoginInput.Phone, "+79990000000"), (screen.Input, screen.InitialAnswer));
        await Until(() => Server.Locked(() => Telegram.Methods.Contains(AuthCancelCode.TLId)));

        // Ответ на брошенный запрос уже ничего не меняет.
        Telegram.Override = call => call.Method == AuthSendCode.TLId ? new RpcErrorObject(420, "FLOOD_WAIT_1") : null;
        var sending = Submit(screen, "79990000000");
        Assert.True(screen.IsBusy);
        Assert.True(_ui.Run(screen.GoBack));
        Telegram.Override = _ => null;
        await sending;
        Assert.Equal((LoginInput.Phone, false, null), (screen.Input, screen.IsBusy, screen.Error));

        // Устаревший код возвращает к началу и объясняет почему.
        await Submit(screen, "79990000000");
        Telegram.Override = call => call.Method == AuthSignIn.TLId ? new RpcErrorObject(400, "PHONE_CODE_EXPIRED") : null;
        await Submit(screen, "12345");
        Assert.Equal((LoginInput.Phone, "Код устарел. Начните вход сначала."), (screen.Input, screen.Error));
        Telegram.Override = _ => null;

        Telegram.IsRegistered = false;
        await Submit(screen, "79990000000");
        await Submit(screen, "12345");
        Assert.Equal(LoginInput.Phone, screen.Input);
        Assert.Contains("регистрации нет", screen.Error);
    }

    [Fact]
    public async Task Code_can_come_another_way()
    {
        Telegram.CodeType = new AuthSentCodeTypeFirebaseSms { Length = 5 }; // способ для официальных приложений пропускается сам
        var client = await OpenAsync();
        var screen = Open(client);
        await Submit(screen, "79990000000");
        Assert.Contains("Код отправлен в SMS", screen.Explanation);
        Assert.Null(screen.Alternative);
        await _ui.Run(screen.TakeAlternativeAsync); // нажимать нечего

        Telegram.CodeType = new AuthSentCodeTypeApp { Length = 5 };
        _ui.Run(screen.GoBack);
        await Submit(screen, "79990000000");
        await _ui.Run(screen.TakeAlternativeAsync);
        Assert.Contains("Код отправлен в SMS", screen.Explanation);
        await Submit(screen, "12345");
        Assert.Equal(1, _loggedIn);
    }

    [Fact]
    public async Task Qr_code_is_shown_until_it_is_scanned_or_abandoned()
    {
        var client = await OpenAsync();
        var screen = Open(client);
        var scanning = _ui.Run(screen.TakeAlternativeAsync);
        await Until(() => screen.QrLink != null);
        var first = screen.QrLink;
        Assert.Equal((LoginInput.None, false), (screen.Input, screen.IsBusy));
        await Until(() => screen.QrLink != first); // код обновился
        await _ui.Run(screen.TakeAlternativeAsync);
        Assert.Equal((LoginInput.Phone, null), (screen.Input, screen.QrLink));
        await scanning;

        scanning = _ui.Run(screen.TakeAlternativeAsync);
        await Until(() => screen.QrLink != null);
        Server.Locked(() => Telegram.IsQrScanned = true);
        Server.SendUpdate(new UpdateShort { Update = new UpdateLoginToken() });
        await scanning;
        Assert.Equal((1, true), (_loggedIn, client.IsLoggedIn));
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Closed_screen_stops_working()
    {
        var client = await OpenAsync();
        var screen = Open(client);
        var scanning = _ui.Run(screen.TakeAlternativeAsync);
        await Until(() => screen.QrLink != null);
        _ui.Run(screen.Dispose);
        _ui.Run(screen.Dispose);
        await scanning;
        Assert.Equal(0, _loggedIn);
    }

    [Fact]
    public async Task Status_tells_about_the_connection()
    {
        var client = await LogInAsync();
        var status = _ui.Run(() => new ConnectionStatus(client));
        await Until(() => status.Text == null);
        await client.SuspendAsync();
        await Until(() => status.Text == "соединение…");
        client.Resume();
        await Until(() => status.Text == null);
        _ui.Run(status.Dispose);
        await client.SuspendAsync();
        await Task.Delay(50, Token);
        Assert.Null(status.Text);
    }

    [Fact]
    public async Task Chat_list_follows_the_changes()
    {
        var anna = Telegram.AddUser(101, "Анна");
        var group = Telegram.AddGroup(201, "Группа");
        Telegram.AddUser(102, "");
        var channel = Telegram.AddChannel(301, "Супергруппа");
        Telegram.Receive(anna, "привет\nкак дела?");
        Telegram.Receive(group, "всем привет", from: 101);
        Telegram.Receive(channel, "своё", from: FakeTelegram.SelfId);
        var client = await LogInAsync();
        var screen = _ui.Run(() => new ChatListScreen(client, ChatListScreen.All, TimeSpan.FromMilliseconds(10)));
        string[] Rows() => _ui.Run(() => screen.Rows.Select(r => $"{r.Title}|{r.Preview}|{r.Unread}").ToArray());
        Assert.Equal(["Супергруппа|Вы: своё|", "Группа|Анна: всем привет|1", "Анна|привет как дела?|1"], Rows());
        Assert.Equal(DateTime.Now.ToString("HH:mm"), _ui.Run(() => Texts.Moment((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), DateTime.Now)));

        var row = _ui.Run(() => screen.Rows[2]);
        Telegram.ReceiveDocument(anna, [1, 2, 3], "файл.txt");
        Telegram.Receive(PeerId.User(102), "кто я?");
        await Until(() => Rows().SequenceEqual(["Удалённый аккаунт|кто я?|1", "Анна|файл.txt|2", "Супергруппа|Вы: своё|", "Группа|Анна: всем привет|1"]));
        Assert.Same(row, _ui.Run(() => screen.Rows[1])); // строка переехала, а не создана заново
        Telegram.Leave(channel);
        Telegram.ReadInbox(anna, 100);
        await Until(() => Rows().SequenceEqual(["Удалённый аккаунт|кто я?|1", "Анна|файл.txt|", "Группа|Анна: всем привет|1"]));
        await _ui.Run(screen.LoadMoreAsync);
        Assert.Null(screen.Error);

        Assert.Equal(("А", 3), (screen.Rows[1].Initials, screen.Rows[1].Color));
        await client.LogOutAsync(Token);
        Assert.False(client.IsLoggedIn);
        _ui.Run(screen.Dispose);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Archive_is_a_separate_list()
    {
        var anna = Telegram.AddUser(101, "Анна Петрова");
        Telegram.AddUser(102, "Борис");
        Telegram.Receive(anna, "старое");
        Telegram.Receive(PeerId.User(102), "новое");
        var client = await LogInAsync();
        var screen = _ui.Run(() => new ChatListScreen(client, ChatListScreen.All, TimeSpan.FromMilliseconds(10)));
        var archive = _ui.Run(() => new ChatListScreen(client, ChatListScreen.Archive, TimeSpan.FromMilliseconds(10)));
        await _ui.Run(archive.LoadMoreAsync);
        Assert.Equal("Чатов пока нет.", archive.Note);
        Assert.Equal("АП", screen.Rows[1].Initials);
        Telegram.Archive(anna);
        await Until(() => _ui.Run(() => archive.Rows.Count == 1 && screen.Rows.Count == 1));
        Assert.Equal(("Анна Петрова", "Борис"), (archive.Rows[0].Title, screen.Rows[0].Title));

        client = await ReopenAsync(client);
        archive = _ui.Run(() => new ChatListScreen(client, ChatListScreen.Archive, TimeSpan.FromMilliseconds(10)));
        await _ui.Run(archive.LoadMoreAsync);
        Assert.Equal(("Анна Петрова", null), (archive.Rows.Single().Title, archive.Note));
    }

    [Fact]
    public async Task Profile_shows_the_details_and_mutes()
    {
        var anna = Telegram.AddUser(101, "Анна");
        Telegram.Users[101].Phone = "79991112233";
        Telegram.Users[101].Username = "anna";
        Telegram.SetPhoto(anna, [1], [1, 2]);
        var channel = Telegram.AddChannel(301, "Супергруппа");
        Telegram.Receive(anna, "привет");
        Telegram.Receive(channel, "привет");
        var client = await LogInAsync();
        var profile = _ui.Run(() => new ProfileScreen(client, anna));
        await Until(() => profile.About == "о себе");
        Assert.Equal(("Анна", "+79991112233", "@anna", false), (profile.Header.Title, profile.Phone, profile.Username, profile.IsMuted));
        Assert.NotNull(profile.Photo);
        await _ui.Run(() => profile.SetMutedAsync(true));
        Assert.True(profile.IsMuted);
        await Until(() => client.GetChat(anna).MuteUntil == int.MaxValue);
        Telegram.Pin(anna, true);
        var list = _ui.Run(() => new ChatListScreen(client, ChatListScreen.All, TimeSpan.FromMilliseconds(10)));
        await Until(() => _ui.Run(() => list.Rows[0].Time.StartsWith("🔇 📌 ")));
        Assert.DoesNotContain(" ", list.Rows[1].Time);
        _ui.Run(list.Dispose);
        await _ui.Run(() => profile.SetMutedAsync(false));
        Assert.Equal(0, client.GetChat(anna).MuteUntil);
        Telegram.Override = call => call.Method == AccountUpdateNotifySettings.TLId ? new RpcErrorObject(400, "PEER_ID_INVALID") : null;
        await _ui.Run(() => profile.SetMutedAsync(true));
        Assert.Equal((false, "Ошибка сервера: PEER_ID_INVALID"), (profile.IsMuted, profile.Error));
        Telegram.Override = _ => null;

        var group = _ui.Run(() => new ProfileScreen(client, channel));
        await Until(() => group.Status?.EndsWith("участников") == true);
        Assert.Equal(("о канале", null, null), (group.About, group.Phone, group.Username));
        _ui.Run(group.Dispose);
        _ui.Run(profile.Dispose);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Search_waits_for_the_end_of_typing()
    {
        var anna = Telegram.AddUser(101, "Анна");
        Telegram.AddUser(105, "Аннет");
        for (var i = 0; i < 5; i++)
            Telegram.Receive(anna, $"анналы {i}");
        var client = await LogInAsync();
        var screen = _ui.Run(() => new SearchScreen(client, default, TimeSpan.FromMilliseconds(50)));
        await _ui.Run(() => screen.TypedAsync("а")); // слишком коротко
        var typing = new[] { "ан", "анн", "анна" }.Select(q => _ui.Run(() => screen.TypedAsync(q))).ToArray();
        await Task.WhenAll(typing);
        Assert.Equal(1, Server.Locked(() => Telegram.Methods.Count(m => m == ContactsSearch.TLId)));
        Assert.Equal(["Анна"], screen.Peers.Select(p => p.Title));
        Assert.Equal(["анналы 4", "анналы 3", "анналы 2"], screen.Messages.Select(m => m.Text));
        await _ui.Run(screen.LoadMoreAsync);
        await _ui.Run(screen.LoadMoreAsync);
        await _ui.Run(screen.LoadMoreAsync); // дальше ничего нет
        Assert.Equal(5, screen.Messages.Count);
        Assert.Equal((anna, "Анна"), (screen.Messages[0].Id, screen.Messages[0].Title));

        await _ui.Run(() => screen.TypedAsync("такого нет"));
        Assert.Equal("Ничего не найдено.", screen.Note);
        Telegram.Override = call => call.Method == MessagesSearch.TLId ? new RpcErrorObject(400, "SEARCH_QUERY_EMPTY") : null;
        var inside = _ui.Run(() => new SearchScreen(client, anna, TimeSpan.Zero));
        await _ui.Run(() => inside.TypedAsync("анналы"));
        Assert.Equal(("Ошибка сервера: SEARCH_QUERY_EMPTY", false), (inside.Note, inside.IsLoading));
        Telegram.Override = _ => null;
        await _ui.Run(() => inside.TypedAsync("анналы 1"));
        Assert.Equal((1, 0, null), (inside.Messages.Count, inside.Peers.Count, inside.Note));

        // Найденное сообщение показывается на своём месте в переписке.
        var chat = _ui.Run(() => new ChatScreen(client, anna));
        var row = await _ui.Run(() => chat.FindAsync(inside.Messages[0].MessageId));
        Assert.Equal("анналы 1", row.PlainText);
        Assert.Null(await _ui.Run(() => chat.FindAsync(100500)));
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Contacts_and_settings_are_shown()
    {
        Telegram.AddUser(101, "Яна");
        Telegram.AddUser(102, "Борис");
        var message = Telegram.ReceiveDocument(PeerId.User(101), new byte[2048], "файл");
        var client = await LogInAsync();
        var contacts = _ui.Run(() => new ContactsScreen(client));
        await _ui.Run(contacts.LoadAsync);
        Assert.Equal("Контактов пока нет.", contacts.Note);
        Telegram.Contacts.AddRange([101, 102]);
        await _ui.Run(contacts.LoadAsync);
        Assert.Equal((null, "Борис", "был(а) давно"), (contacts.Note, contacts.Rows[0].Title, contacts.Rows[0].Subtitle));

        (await client.OpenFileAsync(RemoteFile.Of(message), null, Token)).Dispose();
        var settings = _ui.Run(() => new SettingsScreen(client));
        Assert.Equal("2 КБ", settings.FilesSize);
        await _ui.Run(settings.ClearFilesAsync);
        Assert.Equal("0 Б", settings.FilesSize);
        await _ui.Run(settings.LogOutAsync);
        Assert.False(client.IsLoggedIn);
        Assert.Empty(_ui.Errors);
    }

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
        GC.SuppressFinalize(this);
    }
}
