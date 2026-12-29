using Golub.Client;
using Golub.Screens;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

/// <summary>Отправка альбомов и кружков.</summary>
public class SendAlbumTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly UiThread _ui = new();
    readonly PeerId _anna;

    public SendAlbumTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        Telegram.Receive(_anna, "пришли фото");
    }

    static byte[] Photo(int number, int size = 3000) => [.. Enumerable.Range(0, size).Select(i => (byte)(i * 7 + number))];

    static Func<Task<Stream>>[] Photos(int count) => [.. Enumerable.Range(0, count).Select(i => (Func<Task<Stream>>)(() => Task.FromResult<Stream>(new MemoryStream(Photo(i)))))];

    Message[] Sent => Server.Locked(() => Telegram[_anna].Messages.Values.OfType<Message>().Where(m => m.Out).ToArray());

    int Count(uint method) => Server.Locked(() => Telegram.Methods.Count(m => m == method));

    async Task Delivered(TelegramClient client)
    {
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        await Synced(client);
        await Until(() => !Files.Names.Any(name => name.StartsWith('o'))); // копии доставленных удаляются следом
    }

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
    }

    [Fact]
    public async Task Photos_go_as_one_message()
    {
        var question = ((Message)Telegram[_anna].Top).Id;
        var client = await LogInAsync();
        var screen = _ui.Run(() => new ChatScreen(client, _anna));
        await _ui.Run(screen.OpenAsync);
        _ui.Run(() => screen.Reply(screen.Rows[0]));
        Assert.True(await _ui.Run(() => screen.SendPhotosAsync(Photos(3), " Отпуск ")));
        await Delivered(client);
        var sent = Sent;
        Assert.Equal(["Отпуск", "", ""], sent.Select(m => m.MessageValue));
        Assert.Single(sent.Select(m => m.GroupedId).Distinct());
        Assert.NotNull(sent[0].GroupedId);
        Assert.All(sent, (m, i) => Assert.Equal(Photo(i), Telegram.ContentOf(_anna, m.Id))); // порядок и содержимое прежние
        Assert.Equal(question, ((MessageReplyHeader)sent[0].ReplyTo).ReplyToMsgId);
        Assert.Equal(1, Count(MessagesSendMultiMedia.TLId));
        await Until(() => _ui.Run(() => screen.Rows[^1].Album?.Length == 3 && screen.Rows[^1].CaptionText == "Отпуск"));
        Assert.Empty(_ui.Errors);
        Assert.Empty(Errors);
    }

    [Theory]
    [InlineData(1, new[] { 1 })]
    [InlineData(2, new[] { 2 })]
    [InlineData(10, new[] { 10 })]
    [InlineData(11, new[] { 10, 1 })]
    [InlineData(13, new[] { 10, 3 })]
    public async Task Long_album_is_split(int count, int[] albums)
    {
        var client = await LogInAsync();
        var messages = await client.SendPhotosAsync(_anna, Photos(count), "все", null, Token);
        Assert.Equal(count, messages.Count);
        await Delivered(client);
        var sent = Sent;
        Assert.All(sent, (m, i) => Assert.Equal(Photo(i), Telegram.ContentOf(_anna, m.Id)));
        Assert.Equal(albums, sent.GroupBy(m => m.GroupedId ?? m.Id).Select(g => g.Count()));
        Assert.All(sent.GroupBy(m => m.GroupedId ?? m.Id).Where(g => g.Count() == 1), g => Assert.Null(g.Single().GroupedId));
    }

    [Fact]
    public async Task Text_written_later_does_not_wait_for_the_album()
    {
        var client = await LogInAsync();
        Telegram.Override = call => call.Method == UploadSaveFilePart.TLId ? new RpcErrorObject(420, "FLOOD_WAIT_1") : null;
        await client.SendPhotosAsync(_anna, Photos(2), "", null, Token);
        client.SendMessage(_anna, "сейчас пришлю");
        await Until(() => Sent.Length == 1);
        Telegram.Override = _ => null;
        await Delivered(client);
        Assert.Equal(["сейчас пришлю", "", ""], Sent.Select(m => m.MessageValue));
    }

    [Fact]
    public async Task Album_survives_failures_and_a_restart()
    {
        var client = await LogInAsync();
        // Второе фото сохранено на сервере, а альбом отправить не успели.
        var saved = 0;
        Telegram.Override = call => call.Method == MessagesUploadMedia.TLId && ++saved > 2 || call.Method == MessagesSendMultiMedia.TLId ? new RpcErrorObject(420, "FLOOD_WAIT_1000") : null;
        await client.SendPhotosAsync(_anna, Photos(3), "Отпуск", null, Token);
        await Until(() => Server.Locked(() => saved) > 2);
        Telegram.Override = _ => null;
        client = await ReopenAsync(client);
        await Delivered(client);
        Assert.Equal(3, Sent.Length);
        Assert.Single(Sent.Select(m => m.GroupedId).Distinct());
        Assert.All(Sent, (m, i) => Assert.Equal(Photo(i), Telegram.ContentOf(_anna, m.Id)));

        // Пропуска к сохранённым фото устарели, а потом ответ на отправку потерялся.
        var steps = 0;
        Telegram.Override = call =>
        {
            if (call.Method != MessagesSendMultiMedia.TLId)
                return null;
            return ++steps switch { 1 => new RpcErrorObject(400, "FILE_REFERENCE_0_EXPIRED"), 2 => new RpcErrorObject(500, "INTERNAL"), _ => null };
        };
        await client.SendPhotosAsync(_anna, Photos(2), "ещё", null, Token);
        await Delivered(client);
        Assert.Equal(5, Sent.Length);
        Assert.Equal(2, Sent.Select(m => m.GroupedId).Distinct().Count());
    }

    [Fact]
    public async Task Bad_photo_does_not_stop_the_others()
    {
        var client = await LogInAsync();
        var saved = 0;
        Telegram.Override = call => call.Method == MessagesUploadMedia.TLId && ++saved == 2 ? new RpcErrorObject(400, "PHOTO_INVALID_DIMENSIONS") : null;
        var messages = await client.SendPhotosAsync(_anna, Photos(3), "Отпуск", null, Token);
        await Until(() => client.GetOutgoing(_anna).Count == 1);
        Assert.Same(messages[1], client.GetOutgoing(_anna)[0]);
        Assert.Equal("PHOTO_INVALID_DIMENSIONS", messages[1].Error);
        Assert.Equal(["Отпуск", ""], Sent.Select(m => m.MessageValue));
        Telegram.Override = _ => null;
        client.Resend(messages[1]);
        await Delivered(client);
        Assert.Equal(3, Sent.Length);
    }

    [Fact]
    public async Task Refused_album_is_sent_again_whole()
    {
        var client = await LogInAsync();
        Telegram.Override = call => call.Method == MessagesSendMultiMedia.TLId ? new RpcErrorObject(400, "CHAT_SEND_PHOTOS_FORBIDDEN") : null;
        var messages = await client.SendPhotosAsync(_anna, Photos(3), "Отпуск", null, Token);
        await Until(() => messages.All(m => m.Error != null));
        Telegram.Override = _ => null;
        client.Resend(messages[2]); // нажали на одно из них
        await Delivered(client);
        Assert.Single(Sent.Select(m => m.GroupedId).Distinct());
        Assert.Equal(["Отпуск", "", ""], Sent.Select(m => m.MessageValue));
    }

    [Fact]
    public async Task Cancelled_photo_releases_the_others()
    {
        var client = await LogInAsync();
        var isStuck = true;
        long stuck = 0;
        Telegram.Override = call =>
        {
            if (call.Method != UploadSaveFilePart.TLId || !isStuck)
                return null;
            var part = UploadSaveFilePart.ReadBody(call.Body);
            if (part.Bytes[0] == Photo(1)[0])
                stuck = part.FileId;
            return part.FileId == stuck ? new RpcErrorObject(420, "FLOOD_WAIT_1000") : null; // одно фото никак не загрузится
        };
        var messages = await client.SendPhotosAsync(_anna, Photos(3), "", null, Token);
        await Until(() => messages[0].File.IsUploaded && messages[2].File.IsUploaded);
        await Task.Delay(50, Token);
        Assert.Empty(Sent);
        client.Cancel(messages[1]);
        await Delivered(client);
        Assert.Equal([Photo(0), Photo(2)], Sent.Select(m => Telegram.ContentOf(_anna, m.Id)));
        isStuck = false;
    }

    [Fact]
    public async Task Round_video_is_sent()
    {
        var file = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "camera-usual.mp4"));
        var video = SquareVideo.Create(file);
        var client = await LogInAsync();
        var screen = _ui.Run(() => new ChatScreen(client, _anna));
        await _ui.Run(screen.OpenAsync);
        var isHeld = true;
        Telegram.Override = call => call.Method == UploadSaveFilePart.TLId && isHeld ? new RpcErrorObject(420, "FLOOD_WAIT_1") : null;
        Assert.True(await _ui.Run(() => screen.SendRoundAsync(video)));
        await Until(() => _ui.Run(() => screen.Rows.Count == 2));
        Assert.Equal("видеосообщение 0:01", _ui.Run(() => screen.Rows[1].FileName));
        client = await ReopenAsync(client); // и после перезапуска это всё ещё кружок
        isHeld = false;
        await Delivered(client);
        var sent = Assert.Single(Sent);
        var attribute = (DocumentAttributeVideo)Assert.Single(((Document)((MessageMediaDocument)sent.Media).Document).Attributes);
        Assert.Equal((true, 480, 480, 1.0), (attribute.RoundMessage, attribute.W, attribute.H, Math.Round(attribute.Duration, 1)));
        Assert.Equal(video.Content, Telegram.ContentOf(_anna, sent.Id));
        screen = _ui.Run(() => new ChatScreen(client, _anna));
        Assert.True(_ui.Run(() => screen.Rows[^1].IsRound));
    }

    [Fact]
    public void Queue_of_the_previous_version_is_still_read()
    {
        var file = new OutgoingFile("photo.jpg", "image/jpeg", 100, true);
        var bytes = new OutgoingMessage(5, 1, _anna, "подпись", file, null, 7, 1000).ToBytes()[..^8]; // в прошлой версии альбомов не было
        bytes[0] = 3;
        var message = OutgoingMessage.Read(new TLReader(bytes), 5);
        Assert.Equal(("подпись", 0L, 7, "photo.jpg"), (message.Text, message.AlbumId, message.ReplyTo, message.File.Name));
    }
}
