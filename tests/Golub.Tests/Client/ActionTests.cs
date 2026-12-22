using Golub.Client;
using Golub.MTProto;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

/// <summary>Правка, удаление, пересылка, поиск и сведения о людях.</summary>
public class ActionTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly PeerId _anna, _group, _channel;

    public ActionTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        _group = Telegram.AddGroup(201, "Группа");
        _channel = Telegram.AddChannel(301, "Супергруппа");
        foreach (var chat in new[] { _anna, _group, _channel })
        {
            Telegram.Receive(chat, "чужое");
            Telegram.Receive(chat, "своё", from: FakeTelegram.SelfId);
        }
    }

    PeerId ChatOf(string name) => name switch { "личный" => _anna, "группа" => _group, _ => _channel };

    [Theory, InlineData("личный"), InlineData("группа"), InlineData("канал")]
    public async Task Own_message_can_be_edited_and_deleted(string kind)
    {
        var chat = ChatOf(kind);
        var client = await LogInAsync();
        await client.GetHistoryAsync(chat, 0, 10, Token);
        var own = client.GetChat(chat).LastMessage.Id();
        await client.EditMessageAsync(chat, own, "исправлено", Token);
        Assert.Equal("исправлено", ((Message)client.GetChat(chat).LastMessage).MessageValue);
        await client.EditMessageAsync(chat, own, "исправлено", Token); // то же самое — не ошибка
        await Synced(client);

        await client.DeleteMessagesAsync(chat, [own], true, Token);
        Assert.Equal("чужое", ((Message)client.GetCachedHistory(chat, 1).Messages[0]).MessageValue);
        await client.DeleteMessagesAsync(chat, [own], true, Token); // уже удалено
        await Synced(client);
        var error = await Assert.ThrowsAsync<RpcException>(() => client.EditMessageAsync(chat, own, "поздно", Token));
        Assert.Equal("MESSAGE_ID_INVALID", error.Error);
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Deletion_waits_for_the_updates_before_it()
    {
        var client = await LogInAsync();
        var own = client.GetChat(_anna).LastMessage.Id();
        Telegram.HoldUpdates = true;
        Telegram.Receive(_group, "ещё в пути");
        await client.DeleteMessagesAsync(_anna, [own], false, Token);
        Telegram.Release(count => Enumerable.Range(0, count));
        await Synced(client);
    }

    [Theory, InlineData("личный", "канал"), InlineData("канал", "группа"), InlineData("группа", "личный")]
    public async Task Messages_are_forwarded(string from, string to)
    {
        var client = await LogInAsync();
        var ids = Server.Locked(() => Telegram[ChatOf(from)].Messages.Keys.Reverse().ToArray());
        await client.ForwardMessagesAsync(ChatOf(from), ids, ChatOf(to), Token);
        var texts = client.GetCachedHistory(ChatOf(to), 2).Messages.Select(m => ((Message)m).MessageValue);
        Assert.Equal(["своё", "чужое"], texts); // порядок прежний, новые впереди
        Assert.All(client.GetCachedHistory(ChatOf(to), 2).Messages, m => Assert.NotNull(((Message)m).FwdFrom));
        await Synced(client);
    }

    [Fact]
    public async Task Typing_is_sent_only_while_connected()
    {
        var client = await LogInAsync();
        int Count() => Server.Locked(() => Telegram.Methods.Count(m => m == MessagesSetTyping.TLId));
        client.SendTyping(_anna);
        client.SendTyping(_channel);
        await Until(() => Count() == 2);
        await client.SuspendAsync();
        await Until(() => !client.IsConnected);
        client.SendTyping(_anna);
        client.Resume();
        await Synced(client);
        Assert.Equal(2, Count());
    }

    [Fact]
    public async Task Messages_are_found_page_by_page()
    {
        for (var i = 0; i < 4; i++)
            Telegram.Receive(i % 2 == 0 ? _anna : _channel, $"Иголка {i}");
        var client = await LogInAsync();
        foreach (var (where, expected) in new[] { (default(PeerId), new[] { "Иголка 3", "Иголка 2", "Иголка 1", "Иголка 0" }), (_channel, ["Иголка 3", "Иголка 1"]) })
        {
            List<string> found = [];
            FoundMessages page = null;
            do
            {
                page = await client.FindMessagesAsync(where, "иголка", page, Token);
                found.AddRange(page.Messages.Select(m => ((Message)m).MessageValue));
            }
            while (page.HasMore);
            Assert.Equal(expected, found);
        }
        await Synced(client);
    }

    [Fact]
    public async Task People_contacts_and_profiles_are_found()
    {
        var annet = Telegram.AddUser(105, "Аннет");
        Telegram.AddUser(106, "Борис");
        Telegram.Contacts.AddRange([106, 101]);
        var client = await LogInAsync();
        var found = await client.FindPeersAsync("анн", Token);
        Assert.Equal([_anna], found.Known);
        Assert.Equal([annet], found.Others);
        Assert.Equal("Аннет", client.GetTitle(annet));
        client.SendMessage(annet, "привет"); // найденному можно сразу написать
        await Until(() => client.GetOutgoing(annet).Count == 0);
        Assert.Equal([_anna, PeerId.User(106)], await client.GetContactsAsync(Token));

        var person = await client.GetProfileAsync(_anna, Token);
        Assert.Equal(("о себе", 2, null), (person.About, person.CommonChatsCount, person.MembersCount));
        Assert.Equal("о себе", (await client.GetProfileAsync(PeerId.User(FakeTelegram.SelfId), Token)).About);
        var group = await client.GetProfileAsync(_group, Token);
        Assert.Equal(("о группе", 2), (group.About, group.MembersCount));
        var channel = await client.GetProfileAsync(_channel, Token);
        Assert.Equal(("о канале", 12345), (channel.About, channel.MembersCount));
        await Synced(client);
    }
}
