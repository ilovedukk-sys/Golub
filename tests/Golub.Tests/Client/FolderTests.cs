using Golub.Client;
using Golub.Screens;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

[Collection(nameof(LanguageCollection))]
public sealed class FolderTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly UiThread _ui = new();
    readonly PeerId _friend, _stranger, _bot, _group, _channel;

    public FolderTests()
    {
        _friend = Telegram.AddUser(101, "Друг");
        Telegram.Users[101].Contact = true;
        _stranger = Telegram.AddUser(102, "Незнакомец");
        _bot = Telegram.AddUser(103, "Бот");
        (Telegram.Users[103].Bot, Telegram.Users[103].BotInfoVersion) = (true, 1);
        _group = Telegram.AddGroup(201, "Группа");
        _channel = Telegram.AddChannel(301, "Канал");
        ((Channel)Telegram.Groups[_channel]).Megagroup = false;
        ((Channel)Telegram.Groups[_channel]).Broadcast = true;
        foreach (var chat in new[] { _friend, _stranger, _bot, _group, _channel })
            Telegram.Receive(chat, "привет");
    }

    static DialogFilter Folder(int id, string title) => new() { Id = id, Title = new TextWithEntities { Text = title, Entities = [] }, PinnedPeers = [], IncludePeers = [], ExcludePeers = [] };

    static string[] Titles(TelegramClient client, int folder) => [.. client.GetChats(folder).Select(c => c.Title)];

    int Count(uint method) => Server.Locked(() => Telegram.Methods.Count(m => m == method));

    async Task<string[]> Show(TelegramClient client, DialogFilterBase folder)
    {
        Telegram.SetFolders(folder);
        var id = (folder as DialogFilter)?.Id ?? ((DialogFilterChatlist)folder).Id;
        var before = client.GetFolders();
        await Until(() => !ReferenceEquals(client.GetFolders(), before) && client.GetFolders().Any(f => f.Id == id));
        while (await client.LoadMoreChatsAsync(id, Token)) { }
        return Titles(client, id);
    }

    [Fact]
    public async Task Rules_choose_the_chats()
    {
        var client = await LogInAsync();
        var folder = Folder(2, "Папка");
        folder.Contacts = true;
        Assert.Equal(["Друг"], await Show(client, folder));
        folder.Contacts = false;
        folder.NonContacts = folder.Bots = true;
        Assert.Equal(["Бот", "Незнакомец"], await Show(client, folder));
        folder.NonContacts = folder.Bots = false;
        folder.Groups = folder.Broadcasts = true;
        Assert.Equal(["Канал", "Группа"], await Show(client, folder));

        folder.ExcludePeers = [Telegram.Input(_channel)];
        folder.IncludePeers = [Telegram.Input(_friend)];
        folder.PinnedPeers = [Telegram.Input(_bot)];
        Assert.Equal(["Бот", "Группа", "Друг"], await Show(client, folder));
        Assert.Equal([true, false, false], client.GetChats(2).Select(c => c.IsPinned));

        folder.ExcludeMuted = folder.ExcludeRead = true;
        folder.ExcludePeers = [];
        await client.SetMutedAsync(_group, true, Token);
        client.MarkRead(_channel, Telegram[_channel].Top.Id());
        client.MarkRead(_friend, Telegram[_friend].Top.Id()); // добавлен вручную, поэтому остаётся
        Assert.Equal(["Бот", "Друг"], await Show(client, folder));
        Telegram.Receive(_group, "Вас зовут", mentioned: true); // упоминание важнее
        Telegram.Receive(_channel, "новости");
        await Until(() => Titles(client, 2) is ["Бот", "Канал", "Группа", "Друг"]);

        var shared = new DialogFilterChatlist { Id = 3, Title = new TextWithEntities { Text = "По ссылке", Entities = [] }, PinnedPeers = [], IncludePeers = [Telegram.Input(_channel), Telegram.Input(_group)] };
        Assert.Equal(["Канал", "Группа"], await Show(client, shared));
        Assert.Empty(client.GetChats(2)); // такой папки больше нет
        Assert.False(await client.LoadMoreChatsAsync(2, Token));
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Archived_chats_are_shown_unless_excluded()
    {
        var client = await LogInAsync();
        Telegram.Archive(_group);
        await Until(() => client.GetChats().Count == 4);
        var folder = Folder(2, "Папка");
        folder.Groups = folder.Contacts = true;
        Assert.Equal(["Группа", "Друг"], await Show(client, folder));
        folder.ExcludeArchived = true;
        Assert.Equal(["Друг"], await Show(client, folder));
    }

    [Fact]
    public async Task Long_list_is_loaded_until_enough_chats_are_found()
    {
        var pals = new List<PeerId>();
        for (var i = 0; i < 700; i++)
        {
            var id = i % 20 == 0 ? Telegram.AddUser(5000 + i, $"Приятель {i}") : Telegram.AddGroup(5000 + i, $"Группа {i}");
            Telegram.Receive(id, "текст");
            if (i % 20 != 0)
                continue;
            Telegram.Users[5000 + i].Contact = true;
            pals.Insert(0, id);
        }
        pals.Add(_friend);
        var folder = Folder(2, "Приятели");
        folder.Contacts = folder.ExcludeArchived = true;
        folder.IncludePeers = [Telegram.Input(_channel)]; // в самом конце общего списка
        folder.PinnedPeers = [Telegram.Input(_stranger)];
        Telegram.SetFolders(folder);

        var client = await OpenAsync();
        await client.Login.SendCodeAsync("79990000000", Token);
        await client.Login.CheckCodeAsync("12345", Token);
        await Until(() => client.GetFolders().Count == 2 && client.GetChats().Count == 20);
        Assert.Equal([pals[0]], client.GetChats(2).Select(c => c.Id));
        Assert.True(await client.LoadMoreChatsAsync(2, Token));
        var shown = client.GetChats(2).Select(c => c.Id).ToList();
        Assert.InRange(shown.Count, 16, 30);
        Assert.Equal(pals.Take(shown.Count - 1).Prepend(_stranger), shown); // без пропусков, а канал ждёт своей очереди
        Assert.True(client.GetChats().Count < 500);

        while (await client.LoadMoreChatsAsync(2, Token)) { }
        Assert.Equal([_stranger, .. pals[..^1], _channel, _friend], client.GetChats(2).Select(c => c.Id));
        Assert.Equal(1, Count(MessagesGetPeerDialogs.TLId));

        client = await ReopenAsync(client);
        Assert.Equal(38, client.GetChats(2).Count); // без ожидания сервера
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Folder_of_chosen_chats_does_not_need_the_whole_list()
    {
        for (var i = 0; i < 300; i++)
            Telegram.Receive(Telegram.AddGroup(5000 + i, $"Группа {i}"), "текст");
        var left = Telegram.AddChannel(302, "Закрытый канал");
        Telegram.Receive(left, "текст");
        Telegram.Leave(left);
        var folder = Folder(2, "Избранное");
        folder.IncludePeers = [Telegram.Input(_friend), Telegram.Input(left), Telegram.Input(_channel)];
        Telegram.SetFolders(folder);
        var client = await OpenAsync();
        await client.Login.SendCodeAsync("79990000000", Token);
        await client.Login.CheckCodeAsync("12345", Token);
        await Until(() => client.GetFolders().Count == 2);
        Assert.False(await client.LoadMoreChatsAsync(2, Token));
        Assert.Equal(["Канал", "Друг"], Titles(client, 2)); // один недоступный чат остальным не мешает
        Assert.True(client.GetChats().Count < 30);
        var asked = Count(MessagesGetPeerDialogs.TLId);
        Assert.False(await client.LoadMoreChatsAsync(2, Token));
        Assert.Equal(asked, Count(MessagesGetPeerDialogs.TLId)); // о недоступном больше не спрашивает
    }

    [Fact]
    public async Task Tabs_follow_the_changes()
    {
        var client = await LogInAsync();
        var screen = _ui.Run(() => new FoldersScreen(client, TimeSpan.FromMilliseconds(10)));
        string[] Tabs() => _ui.Run(() => screen.Tabs.Select(t => t.Title).ToArray());
        Assert.Equal(["чаты"], Tabs());

        var friends = Folder(2, "Друзья");
        friends.Contacts = true;
        var news = Folder(3, "Новости");
        news.Broadcasts = true;
        Telegram.SetFolders(new DialogFilterDefault(), friends, news);
        await Until(() => Tabs() is ["все 5", "Друзья 1", "Новости 1"]);
        var tab = _ui.Run(() => screen.Tabs[2]);
        client.MarkRead(_channel, Telegram[_channel].Top.Id());
        await Until(() => Tabs() is ["все 4", "Друзья 1", "Новости"]);

        _ui.Run(() => screen.IsHidden = true);
        Telegram.Receive(_channel, "новости");
        await Synced(client);
        await Task.Delay(100, Token);
        Assert.Equal(["все 4", "Друзья 1", "Новости"], Tabs());
        _ui.Run(() => screen.IsHidden = false);
        Assert.Equal(["все 5", "Друзья 1", "Новости 1"], Tabs());
        client.MarkRead(_channel, Telegram[_channel].Top.Id());
        await Until(() => Tabs() is ["все 4", "Друзья 1", "Новости"]);

        Telegram.SetFolders(news, new DialogFilterDefault());
        await Until(() => Tabs() is ["Новости", "все 4"]);
        Assert.Same(tab, _ui.Run(() => screen.Tabs[0]));

        client = await ReopenAsync(client);
        Assert.Equal(["Новости", null], client.GetFolders().Select(f => f.Title));
        _ui.Run(screen.Dispose);
        Telegram.SetFolders();
        await Until(() => client.GetFolders().Count == 1);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Open_folder_shows_the_chats_added_to_it()
    {
        for (var i = 0; i < 40; i++)
            Telegram.Receive(Telegram.AddGroup(5000 + i, $"Группа {i}"), "текст");
        var folder = Folder(2, "Избранное");
        folder.IncludePeers = [Telegram.Input(_friend)];
        Telegram.SetFolders(folder);
        var client = await OpenAsync();
        await client.Login.SendCodeAsync("79990000000", Token);
        await client.Login.CheckCodeAsync("12345", Token);
        await Until(() => client.GetFolders().Count == 2);
        var screen = _ui.Run(() => new ChatListScreen(client, 2, TimeSpan.FromMilliseconds(10)));
        await _ui.Run(screen.LoadMoreAsync);
        string[] Rows() => _ui.Run(() => screen.Rows.Select(r => r.Title).ToArray());
        Assert.Equal(["Друг"], Rows());
        folder.IncludePeers = [Telegram.Input(_friend), Telegram.Input(_channel)];
        Telegram.SetFolders(folder);
        await Until(() => Rows() is ["Канал", "Друг"]);
        _ui.Run(screen.Dispose);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Hidden_list_catches_up_when_shown()
    {
        var client = await LogInAsync();
        var screen = _ui.Run(() => new ChatListScreen(client, ChatListScreen.All, TimeSpan.FromMilliseconds(10)));
        _ui.Run(() => screen.IsHidden = true);
        Telegram.Receive(_friend, "новое");
        await Synced(client);
        await Task.Delay(100, Token);
        Assert.Equal("Канал", _ui.Run(() => screen.Rows[0].Title));
        _ui.Run(() => screen.IsHidden = false);
        Assert.Equal(("Друг", "новое"), _ui.Run(() => (screen.Rows[0].Title, screen.Rows[0].Preview)));
        Assert.Empty(_ui.Errors);
    }

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
    }
}
