using Golub.Client;
using Golub.Screens;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

[Collection(nameof(LanguageCollection))]
public sealed class SettingsTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly UiThread _ui = new();
    readonly FakeHost _host = new();
    readonly PeerId _anna, _boris, _group, _channel;

    public SettingsTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        _boris = Telegram.AddUser(102, "Борис");
        _group = Telegram.AddGroup(201, "Группа");
        _channel = Telegram.AddChannel(301, "Канал");
        ((Channel)Telegram.Groups[_channel]).Broadcast = true;
        foreach (var chat in new[] { _anna, _boris, _group, _channel })
            Telegram.Receive(chat, "привет");
        Telegram.Contacts.AddRange([101, 102]);
    }

    async Task<T> OpenAsync<T>(Func<T> create) where T : SettingsSection
    {
        var section = _ui.Run(create);
        await _ui.Run(section.OpenAsync);
        Assert.Null(section.Error);
        return section;
    }

    SettingItem Find(SettingsSection section, string title) => _ui.Run(() => section.Items.Single(item => item.Title == title));

    async Task Tap(SettingsSection section, string title)
    {
        var item = Find(section, title);
        await _ui.Run(() => section.ActivateAsync(item));
    }

    [Fact]
    public async Task Main_page_leads_everywhere()
    {
        var client = await LogInAsync();
        var main = await OpenAsync(() => new MainSettings(client, _host));
        Assert.Equal("+79990000000", _ui.Run(() => main.Items[0].Value));
        foreach (var title in _ui.Run(() => main.Items.Where(i => i.Kind == SettingKind.Action).Select(i => i.Title).ToList()).Take(8))
        {
            await Tap(main, title);
            Assert.NotNull(_host.Opened);
            await _ui.Run(_host.Opened.OpenAsync);
            Assert.Null(_host.Opened.Error);
            Assert.NotEmpty(_host.Opened.Items);
        }
        _host.Choose("English");
        await Tap(main, "язык");
        Assert.Equal(("en", "English"), (_host.Language, Find(main, "язык").Value));
        await Tap(main, "вопросы о Telegram");
        Assert.Equal("https://telegram.org/faq", _host.Log[^1]);
        Assert.Equal("github.com/ilovedukk-sys/Golub", Find(main, "исходный код и новые версии").Value);
        await Tap(main, "исходный код и новые версии");
        Assert.Equal("https://github.com/ilovedukk-sys/Golub", _host.Log[^1]);
        await Tap(main, "обсуждение на 4PDA");
        Assert.Equal("https://4pda.to/forum/index.php?showtopic=1132572", _host.Log[^1]);
        await Tap(main, "канал разработчика");
        Assert.NotNull(main.Error); // канала с таким именем пока нет
        var channel = Telegram.AddPublicChannel(900, "Новости", "ilvwp81");
        await Tap(main, "канал разработчика");
        Assert.Null(main.Error);
        Assert.Equal("чат " + channel, _host.Log[^1]);
        _host.Confirm(false);
        await Tap(main, "выйти из аккаунта");
        Assert.True(client.IsLoggedIn);
        _host.Confirm();
        await Tap(main, "выйти из аккаунта");
        Assert.False(client.IsLoggedIn);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Name_username_and_bio_are_changed()
    {
        Telegram.Users[102].Username = "borisov";
        var client = await LogInAsync();
        var profile = await OpenAsync(() => new ProfileSettings(client, _host));
        _host.Answer("  Иван ");
        await Tap(profile, "имя");
        _host.Answer("Петров");
        await Tap(profile, "фамилия");
        Assert.Equal(("Иван", "Петров"), (Telegram.Users[100].FirstName, Telegram.Users[100].LastName));
        Assert.Equal(("Иван", "Петров", "Иван Петров"), (Find(profile, "имя").Value, Find(profile, "фамилия").Value, client.GetTitle(PeerId.User(100))));
        _host.Answer("");
        await Tap(profile, "имя"); // без имени нельзя
        Assert.Equal("Иван", Telegram.Users[100].FirstName);
        _host.Answer("");
        await Tap(profile, "фамилия");
        Assert.Equal("не указано", Find(profile, "фамилия").Value);

        _host.Answer("@bo", "borisov", "ivanov");
        await Tap(profile, "имя пользователя");
        Assert.Equal(["имя пользователя|bo|" + Texts.UsernameNote, "имя пользователя|borisov|Это имя уже занято, попробуйте другое."], _host.Log.TakeLast(2));
        Assert.Equal(("ivanov", "@ivanov"), (Telegram.Users[100].Username, Find(profile, "имя пользователя").Value));
        _host.Answer("ivanov");
        await Tap(profile, "имя пользователя");
        Assert.Null(profile.Error);
        _host.Answer("");
        await Tap(profile, "имя пользователя");
        Assert.Null(Telegram.Users[100].Username);

        _host.Answer("Программист");
        await Tap(profile, "о себе");
        Assert.Equal(("Программист", "Программист"), (Telegram.About, Find(profile, "о себе").Value));
        _host.Answer("31.02", "7.3.1999");
        await Tap(profile, "день рождения");
        Assert.Equal("7 марта 1999", Find(profile, "день рождения").Value);
        _host.Answer("");
        await Tap(profile, "день рождения");
        Assert.Null(Telegram.Birthday);
        Assert.True(_host.IsDone);
    }

    [Theory]
    [InlineData("29.2", true)]
    [InlineData("29.2.2023", false)]
    [InlineData("29.02.2024", true)]
    [InlineData("1.1.2030", false)]
    [InlineData("1.1.1800", false)]
    [InlineData("5", false)]
    [InlineData("0.5", false)]
    [InlineData("1.13", false)]
    [InlineData("1 5 2000 7", false)]
    [InlineData("", true)]
    public void Birthday_is_read_strictly(string text, bool isRight) => Assert.Equal(isRight, ProfileSettings.Read(text, new DateTime(2026, 12, 23), out _));

    [Fact]
    public async Task Photo_is_uploaded_and_deleted()
    {
        var client = await LogInAsync();
        var profile = await OpenAsync(() => new ProfileSettings(client, _host));
        Assert.DoesNotContain(profile.Items, i => i.Title == "удалить фото");
        await Tap(profile, "выбрать фото");
        Assert.Equal("фото", _host.Log[^1]);
        var photo = new byte[300_000];
        new Random(1).NextBytes(photo);
        await client.Settings.SetPhotoAsync(new MemoryStream(photo), Token);
        Assert.Equal(photo, Telegram.OwnPhotos[0].Content);
        Assert.NotNull(client.Self.Photo);
        await client.Settings.SetPhotoAsync(new MemoryStream([1]), Token);
        await _ui.Run(profile.OpenAsync);
        _host.Confirm();
        await Tap(profile, "удалить фото");
        Assert.Equal(photo, Assert.Single(Telegram.OwnPhotos).Content); // стало видно предыдущее
        Assert.Equal(Telegram.OwnPhotos[0].Id, ((UserProfilePhoto)client.Self.Photo).PhotoId);
    }

    [Fact]
    public async Task Phone_number_is_changed_with_a_code()
    {
        var client = await LogInAsync();
        var profile = await OpenAsync(() => new ProfileSettings(client, _host));
        _host.Confirm();
        _host.Answer("+7 111", "00000");
        await Tap(profile, "номер телефона");
        Assert.Equal("Неверный код.", profile.Error);
        _host.Confirm();
        _host.Answer("+7111", Telegram.Code);
        await Tap(profile, "номер телефона");
        Assert.Equal((null, "+7111"), (profile.Error, Find(profile, "номер телефона").Value));
    }

    [Fact]
    public async Task Folder_is_created_edited_moved_and_deleted()
    {
        var client = await LogInAsync();
        var list = await OpenAsync(() => new FolderListSettings(client, _host));
        await Tap(list, "новая папка");
        var folder = (FolderSettings)_host.Opened;
        await _ui.Run(folder.OpenAsync);
        _host.Answer("Мои");
        await Tap(folder, "сохранить папку"); // названия не было, и его спросили
        Assert.Equal(("Выберите, какие чаты показывать в папке.", 0), (folder.Error, _host.Closings));
        await Tap(folder, "группы");
        Assert.True(Find(folder, "группы").IsOn);
        _host.ChooseMany("Анна", "Канал");
        await Tap(folder, "выбранные чаты");
        Assert.Equal("Анна, Канал", Find(folder, "выбранные чаты").Value);
        _host.ChooseMany("Группа");
        await Tap(folder, "скрытые чаты");
        await Tap(folder, "прочитанные");
        await Tap(folder, "сохранить папку");
        Assert.Equal((null, 1), (folder.Error, _host.Closings));
        var saved = (DialogFilter)Telegram.Folders.Single(f => f is DialogFilter);
        Assert.Equal((2, "Мои", true, true, false), (saved.Id, saved.Title.Text, saved.Groups, saved.ExcludeRead, saved.Contacts));
        Assert.Equal((2, 1), (saved.IncludePeers.Length, saved.ExcludePeers.Length));
        Assert.Equal([0, 2], client.GetFolders().Select(f => f.Id));

        // Готовая папка: после добавления она больше не предлагается.
        await _ui.Run(list.OpenAsync);
        Assert.Equal("Только люди", Find(list, "+ Личное").Value);
        await Tap(list, "+ Личное");
        Assert.DoesNotContain(list.Items, i => i.Title == "+ Личное");
        Assert.Equal(["Мои", "Личное"], client.GetFolders().Skip(1).Select(f => f.Title));

        // Правка не должна терять то, чего приложение не показывает.
        saved.Emoticon = "🐱";
        saved.Color = 3;
        saved.PinnedPeers = [saved.IncludePeers[0]];
        saved.IncludePeers = [saved.IncludePeers[1]];
        Telegram.SetFolders(Telegram.Folders);
        await Until(() => client.EditFolder(2).Included.Count == 2 && client.GetChats(2).Count > 0);
        await client.GetSuggestedFoldersAsync(Token);
        await Tap(list, "Мои");
        folder = (FolderSettings)_host.Opened;
        await _ui.Run(folder.OpenAsync);
        _host.Answer("Наши");
        await Tap(folder, "название папки");
        await Tap(folder, "сохранить папку");
        saved = (DialogFilter)Telegram.Folders.Single(f => f is DialogFilter { Id: 2 });
        Assert.Equal(("Наши", "🐱", 3, 1, 1), (saved.Title.Text, saved.Emoticon, saved.Color, saved.PinnedPeers.Length, saved.IncludePeers.Length));

        await Tap(folder, "передвинуть правее");
        Assert.Equal(["Личное", "Наши"], client.GetFolders().Skip(1).Select(f => f.Title));
        await Tap(folder, "передвинуть правее"); // дальше некуда
        Assert.Null(folder.Error);
        _host.Confirm();
        await Tap(folder, "удалить папку");
        Assert.Equal(["Личное"], client.GetFolders().Skip(1).Select(f => f.Title));
        Assert.Equal(4, client.GetChats().Count);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Shared_folder_can_only_be_removed_or_moved()
    {
        Telegram.SetFolders(new DialogFilterDefault(), new DialogFilterChatlist { Id = 7, Title = FakeTelegram.Plain("По ссылке"), PinnedPeers = [], IncludePeers = [Telegram.Input(_channel)] });
        var client = await LogInAsync();
        await Until(() => client.GetFolders().Count == 2);
        var folder = await OpenAsync(() => new FolderSettings(client, _host, 7));
        Assert.Equal(["удалить папку"], folder.Items.Where(i => i.Kind == SettingKind.Action).Select(i => i.Title));
    }

    [Fact]
    public async Task Privacy_rules_keep_what_they_do_not_show()
    {
        Telegram.SetPrivacy(new InputPrivacyKeyStatusTimestamp(), new InputPrivacyValueAllowUsers { Users = [new InputUser { UserId = 101, AccessHash = 707 }] },
            new InputPrivacyValueAllowChatParticipants { Chats = [201] }, new InputPrivacyValueAllowContacts(), new InputPrivacyValueDisallowAll());
        var client = await LogInAsync();
        var privacy = await OpenAsync(() => new PrivacySettings(client, _host));
        Assert.Equal(("мои контакты +1", "все", "выключен", "нет", "не удалять", "1 год"),
            (Find(privacy, "время захода").Value, Find(privacy, "номер телефона").Value, Find(privacy, "облачный пароль").Value, Find(privacy, "чёрный список").Value,
                Find(privacy, "удалять сообщения в новых чатах через").Value, Find(privacy, "удалить аккаунт, если я не захожу").Value));

        await Tap(privacy, "время захода");
        var rule = _host.Opened;
        await _ui.Run(rule.OpenAsync);
        Assert.Equal((false, true, "Анна", "нет"), (Find(rule, "все").IsOn, Find(rule, "мои контакты").IsOn, Find(rule, "всегда разрешать").Value, Find(rule, "никогда не разрешать").Value));
        _host.ChooseMany("Анна", "Борис");
        await Tap(rule, "никогда не разрешать");
        Assert.Equal("-101,102 AllowChatParticipants AllowContacts DisallowAll", Telegram.PrivacyOf(new InputPrivacyKeyStatusTimestamp())); // Анна не может быть в обоих списках
        await Tap(rule, "никто");
        Assert.Equal("AllowChatParticipants DisallowAll", Telegram.PrivacyOf(new InputPrivacyKeyStatusTimestamp()));
        await Tap(rule, "все");
        Assert.Equal("AllowChatParticipants AllowAll", Telegram.PrivacyOf(new InputPrivacyKeyStatusTimestamp()));

        await Tap(privacy, "голосовые сообщения");
        rule = _host.Opened;
        await _ui.Run(rule.OpenAsync);
        await Tap(rule, "никто");
        Assert.Equal(("Для этого нужна подписка Telegram Premium.", true), (rule.Error, Find(rule, "все").IsOn));

        await Tap(privacy, "скрывать время прочтения");
        Assert.True(Telegram.GlobalPrivacy.HideReadMarks && Telegram.GlobalPrivacy.KeepArchivedUnmuted);
        _host.Choose("6 месяцев");
        await Tap(privacy, "удалить аккаунт, если я не захожу");
        _host.Choose("1 неделя");
        await Tap(privacy, "удалять сообщения в новых чатах через");
        Assert.Equal((180, 604800, "1 неделя"), (Telegram.AccountDays, Telegram.MessageSeconds, Find(privacy, "удалять сообщения в новых чатах через").Value));
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task People_are_blocked_and_unblocked()
    {
        var client = await LogInAsync();
        var profile = _ui.Run(() => new ProfileScreen(client, _boris));
        await Until(() => _ui.Run(() => profile.About != null));
        Assert.False(profile.IsBlocked);
        await _ui.Run(() => profile.SetBlockedAsync(true));
        Assert.True(profile.IsBlocked);
        Assert.Equal([102], Telegram.Blocked);
        var blocked = await OpenAsync(() => new BlockedSettings(client, _host));
        _host.Confirm();
        await Tap(blocked, "Борис");
        Assert.Empty(Telegram.Blocked);
        Assert.False(_ui.Run(() => new ProfileScreen(client, _group)).CanBlock);
    }

    [Fact]
    public async Task Cloud_password_is_set_changed_and_removed()
    {
        var client = await LogInAsync();
        var password = await OpenAsync(() => new PasswordSettings(client, _host));
        _host.Answer("секрет", "сикрет", "секрет", "секрет"); // подсказка совпала с паролем
        await Tap(password, "поставить пароль");
        Assert.Equal((null, ""), (password.Error, Telegram.PasswordHint));
        Assert.Contains(_host.Log, line => line == "ещё раз новый пароль||Пароли не совпали.");

        _host.Answer("не тот", "другой", "другой", "про кота");
        await Tap(password, "сменить пароль");
        Assert.Equal("Неверный пароль.", password.Error);
        _host.Answer("секрет", "другой", "другой", "про кота");
        await Tap(password, "сменить пароль");
        Assert.Equal((null, "про кота"), (password.Error, Telegram.PasswordHint));

        // Новый пароль годится для входа.
        await client.LogOutAsync(Token);
        await client.Login.SendCodeAsync("+7 (999) 000-00-00", Token);
        Assert.IsType<PasswordStep>(await client.Login.CheckCodeAsync(Telegram.Code, Token));
        Assert.IsType<LoggedInStep>(await client.Login.CheckPasswordAsync("другой", Token));
        password = await OpenAsync(() => new PasswordSettings(client, _host));
        _host.Answer("другой");
        await Tap(password, "убрать пароль");
        Assert.False(Telegram.HasPassword);
        Assert.Contains(password.Items, i => i.Title == "поставить пароль");
    }

    [Fact]
    public async Task Devices_are_listed_and_logged_out()
    {
        var client = await LogInAsync();
        var devices = await OpenAsync(() => new DeviceSettings(client, _host));
        Assert.Equal(["Lumia", "выйти на всех других устройствах", "Планшет", "Компьютер", "завершать неиспользуемые входы через"],
            devices.Items.Where(i => i.Kind == SettingKind.Action).Select(i => i.Title));
        _host.Confirm();
        await Tap(devices, "Планшет");
        Assert.Equal(["Компьютер", "Lumia"], Telegram.Devices.Select(d => d.DeviceModel));
        _host.Choose("1 месяц");
        await Tap(devices, "завершать неиспользуемые входы через");
        Assert.Equal(30, Telegram.DeviceDays);
        _host.Confirm();
        await Tap(devices, "выйти на всех других устройствах");
        Assert.Equal(["Lumia"], Telegram.Devices.Select(d => d.DeviceModel));
        Assert.DoesNotContain(devices.Items, i => i.Title == "выйти на всех других устройствах");
    }

    [Fact]
    public async Task Notifications_are_switched_for_a_whole_kind_of_chats()
    {
        var client = await LogInAsync();
        await Until(() => Server.Locked(() => Telegram.Methods.Count(m => m == AccountGetNotifySettings.TLId)) >= 3);
        var notifications = await OpenAsync(() => new NotificationSettings(client, _host));
        var toggles = _ui.Run(() => notifications.Items.Where(i => i.Title == "уведомлять").ToList());
        Assert.All(toggles, t => Assert.True(t.IsOn));
        await _ui.Run(() => notifications.ActivateAsync(toggles[2]));
        Assert.Equal([true, true, false], toggles.Select(t => t.IsOn));
        Assert.Equal([null, null, int.MaxValue], Telegram.NotifyDefaults.Select(d => d.MuteUntil));
        Assert.True(client.GetChat(_channel).MuteUntil > 0);
        Assert.Equal(0, client.GetChat(_group).MuteUntil);
        var text = _ui.Run(() => notifications.Items.Where(i => i.Title == "показывать текст").ToList());
        await _ui.Run(() => notifications.ActivateAsync(text[0]));
        Assert.False(Telegram.NotifyDefaults[0].ShowPreviews);
        await _ui.Run(() => notifications.ActivateAsync(toggles[2]));
        Assert.Equal(0, client.GetChat(_channel).MuteUntil);

        await Tap(notifications, "контакт появился в Telegram");
        Assert.True(Telegram.IsContactNoticeSilent);
        _host.IsCheckAllowed = false;
        await Tap(notifications, "проверять новое в фоне");
        Assert.False(_host.IsCheckOn);
        Assert.Equal(Texts.CheckDenied, Find(notifications, "проверять новое в фоне").Value);
    }

    [Fact]
    public async Task Stickers_files_and_text_size_are_managed()
    {
        Telegram.AddStickers(5, "Коты", ("😺", [1], false));
        Telegram.AddStickers(6, "Псы", ("🐶", [2], false));
        var message = Telegram.ReceiveDocument(_anna, new byte[2048], "файл");
        var client = await LogInAsync();
        var stickers = await OpenAsync(() => new StickerSettings(client, _host));
        _host.Choose("поставить первым");
        await Tap(stickers, "Псы");
        Assert.Equal(["Псы", "Коты"], stickers.Items.Skip(1).Select(i => i.Title));
        _host.Choose("удалить");
        await Tap(stickers, "Коты");
        Assert.Equal(["Псы"], (await client.GetStickerSetsAsync(Token)).Select(s => s.Title));

        (await client.OpenFileAsync(RemoteFile.Of(message), null, Token)).Dispose();
        var data = await OpenAsync(() => new DataSettings(client, _host));
        Assert.Equal("скачанные файлы: 2 КБ", Find(data, "стереть скачанное").Value);
        await Tap(data, "стереть скачанное");
        Assert.Equal("скачанные файлы: 0 Б", Find(data, "стереть скачанное").Value);
        await Tap(data, "загружать фото и без Wi‑Fi");
        Assert.False(_host.LoadsPhotosAnywhere);

        var chats = await OpenAsync(() => new ChatSettings(client, _host));
        _host.Choose("крупный");
        await Tap(chats, "размер текста сообщений");
        Assert.Equal((2, "крупный"), (_host.TextSize, Find(chats, "размер текста сообщений").Value));
    }

    [Fact]
    public async Task Without_a_connection_phone_settings_still_work()
    {
        var client = await LogInAsync();
        await client.SuspendAsync();
        var notifications = _ui.Run(() => new NotificationSettings(client, _host));
        var opening = _ui.Run(() => { return new[] { notifications.OpenAsync() }; })[0];
        Assert.True(notifications.IsBusy);
        await Tap(notifications, "проверять новое в фоне");
        Assert.Equal((false, true), (Find(notifications, "проверять новое в фоне").IsOn, notifications.IsBusy));
        client.Resume();
        await opening;
        Assert.False(notifications.IsBusy);
    }

    [Fact]
    public async Task Every_section_speaks_english()
    {
        Telegram.Users[100].FirstName = "Me";
        Telegram.AddStickers(5, "Cats", ("😺", [1], false));
        foreach (var device in Telegram.Devices)
            (device.DeviceModel, device.AppName, device.Country) = ("PC", "Golub", "Spain");
        var client = await LogInAsync();
        try
        {
            Texts.IsRussian = false;
            SettingsSection[] sections = _ui.Run(() => new SettingsSection[]
            {
                new MainSettings(client, _host), new ProfileSettings(client, _host), new FolderSettings(client, _host, 0), new PrivacySettings(client, _host), new PasswordSettings(client, _host),
                new BlockedSettings(client, _host), new DeviceSettings(client, _host), new NotificationSettings(client, _host), new DataSettings(client, _host), new ChatSettings(client, _host), new StickerSettings(client, _host),
            });
            Telegram.About = "me";
            foreach (var section in sections)
            {
                await _ui.Run(section.OpenAsync);
                Assert.Null(section.Error);
                Assert.All(section.Items.SelectMany(i => new[] { i.Title, i.Value }).Append(section.Title), text => Assert.DoesNotMatch("[А-Яа-яЁё]", text ?? ""));
            }
            foreach (var kind in Enum.GetValues<PrivacyKind>())
                Assert.DoesNotMatch("[А-Яа-яЁё]", Texts.Name(kind) + Texts.Note(kind));
        }
        finally
        {
            Texts.IsRussian = true;
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
    }
}
