using Golub.Client;
using Golub.Screens;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

[Collection(nameof(LanguageCollection))]
public sealed class StickerTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly UiThread _ui = new();
    readonly PeerId _anna;

    public StickerTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        Telegram.Receive(_anna, "привет");
        Telegram.AddStickers(5, "Коты", ("😺", [1, 1], false), ("😿", [2, 2], false));
        Telegram.AddStickers(6, "Движущиеся", ("🐸", [3, 3], true));
    }

    async Task<byte[]> Read(TelegramClient client, RemoteFile file)
    {
        await using var stream = await client.OpenFileAsync(file, null, Token);
        var content = new MemoryStream();
        await stream.CopyToAsync(content, Token);
        return content.ToArray();
    }

    int Count(uint method) => Server.Locked(() => Telegram.Methods.Count(m => m == method));

    [Fact]
    public async Task Received_sticker_is_a_picture_without_a_frame()
    {
        var still = Telegram.ReceiveSticker(_anna, 5, 1);
        var moving = Telegram.ReceiveSticker(_anna, 6, 0);
        var client = await LogInAsync();
        var screen = _ui.Run(() => new ChatScreen(client, _anna));
        await _ui.Run(screen.OpenAsync);
        var rows = _ui.Run(() => screen.Rows.TakeLast(2).ToArray());
        Assert.All(rows, row => Assert.Equal((true, 0, null, null), (row.IsSticker, row.Text.Length, row.File, row.FileName)));
        Assert.Equal((180, 90), (rows[0].PictureWidth, rows[0].PictureHeight));
        Assert.Equal([2, 2], await Read(client, rows[0].Picture));
        Assert.Equal([3, 3], await Read(client, rows[1].Picture)); // сам он телефону не по силам, зато есть картинка
        Assert.Equal("стикер 🐸", Texts.Describe(client, moving));
        Assert.Equal("стикер 😿", Texts.Describe(client, still));
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Sticker_is_chosen_and_sent()
    {
        var client = await LogInAsync();
        var screen = _ui.Run(() => new StickersScreen(client));
        await _ui.Run(screen.LoadAsync);
        Assert.Equal(["недавние", "Коты", "Движущиеся"], screen.Tabs.Select(t => t.Title));
        Assert.Equal("Здесь пока пусто.", screen.Note);
        await _ui.Run(() => screen.SelectAsync(screen.Tabs[1]));
        Assert.Equal((null, 2), (screen.Note, screen.Stickers.Count));
        Assert.Equal([1, 1], await Read(client, screen.Stickers[0].Picture));

        var chat = _ui.Run(() => new ChatScreen(client, _anna));
        await _ui.Run(chat.OpenAsync);
        _ui.Run(() => chat.Reply(chat.Rows[0]));
        _ui.Run(() => chat.SendSticker(screen.Stickers[1]));
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        await Synced(client);
        await Until(() => _ui.Run(() => chat.Rows[^1].IsSticker));
        var sent = (Message)Telegram[_anna].Top;
        Assert.Equal(chat.Rows[0].Id, ((MessageReplyHeader)sent.ReplyTo).ReplyToMsgId);
        Assert.Equal([2, 2], await Read(client, chat.Rows[^1].Picture));

        var again = _ui.Run(() => new StickersScreen(client)); // отправленный сразу среди недавних
        await _ui.Run(again.LoadAsync);
        Assert.Equal(["😿"], again.Stickers.Select(s => s.Emoji));
        Assert.Equal(1, Count(MessagesGetAllStickers.TLId)); // наборы второй раз не загружаются
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Queued_sticker_survives_a_restart_and_an_expired_reference()
    {
        var client = await LogInAsync();
        var stickers = await client.GetStickersAsync((await client.GetStickerSetsAsync(Token))[0], Token);
        await client.SuspendAsync();
        client.SendSticker(_anna, stickers[0]);
        client.SendMessage(_anna, "и текст");
        Assert.Equal("😺", client.GetOutgoing(_anna)[0].Sticker.Emoji);
        await client.CloseAsync();
        Telegram.ExpireReferences();
        client = await OpenAsync();
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        await Synced(client);
        var last = Telegram[_anna].Messages.Values.TakeLast(2).Cast<Message>().ToArray();
        Assert.IsType<MessageMediaDocument>(last[0].Media);
        Assert.Equal("и текст", last[1].MessageValue); // порядок прежний
        Assert.Equal(2, Count(MessagesGetStickerSet.TLId));
    }

    [Fact]
    public async Task Failure_is_explained_and_can_be_retried()
    {
        var client = await LogInAsync();
        Telegram.Override = call => call.Method == MessagesGetStickerSet.TLId ? new RpcErrorObject(400, "STICKERSET_INVALID") : null;
        var screen = _ui.Run(() => new StickersScreen(client));
        await _ui.Run(screen.LoadAsync);
        await _ui.Run(() => screen.SelectAsync(screen.Tabs[1]));
        Assert.Equal("Ошибка сервера: STICKERSET_INVALID", screen.Note);
        Telegram.Override = _ => null;
        await _ui.Run(() => screen.SelectAsync(screen.Tabs[1]));
        Assert.Equal((null, 2, false), (screen.Note, screen.Stickers.Count, screen.IsLoading));
    }

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
    }
}
