using System.Collections.Concurrent;
using Golub.Client;
using Golub.MTProto;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

public class FileTests : TelegramFixture
{
    const int Part = 128 * 1024, UploadPart = 64 * 1024;

    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly PeerId _anna, _channel;

    public FileTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        _channel = Telegram.AddChannel(301, "Супергруппа");
        Telegram.Receive(_anna, "первое");
        Telegram.Receive(_channel, "пост");
        Timings.FilesIdle = TimeSpan.FromMilliseconds(100);
    }

    int Count(uint method) => Server.Locked(() => Telegram.Methods.Count(m => m == method));

    static byte[] Content(int size, int seed = 1)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    static async Task<byte[]> Read(Task<Stream> opening)
    {
        await using var stream = await opening;
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, Token);
        return copy.ToArray();
    }

    /// <summary>Записывает всё, о чём сообщили.</summary>
    sealed class Progress : IProgress<long>
    {
        public ConcurrentQueue<long> Reports { get; } = [];
        public void Report(long value) => Reports.Enqueue(value);
    }

    #region Скачивание

    [Theory]
    [InlineData(1, 2)]
    [InlineData(Part - 1, 2)]
    [InlineData(Part, 4)]
    [InlineData(Part + 1, 4)]
    [InlineData(5 * Part, 2)]
    [InlineData(3_000_000, 4)]
    public async Task Document_arrives_unchanged(int size, int dc)
    {
        var content = Content(size);
        var message = Telegram.ReceiveDocument(_anna, content, "книга.pdf", dc);
        var client = await LogInAsync();
        var file = RemoteFile.Of(message);
        Assert.Equal(("книга.pdf", (long)size, false), (file.Name, file.Size, client.IsFileLoaded(file)));

        var progress = new Progress();
        Assert.Equal(content, await Read(client.OpenFileAsync(file, progress, Token)));
        Assert.Equal(size, progress.Reports.Last());
        Assert.Equal(progress.Reports.Order(), progress.Reports);
        Assert.Equal((size, true), (Telegram.Downloaded, client.IsFileLoaded(file)));
        Assert.Equal(size, client.FilesSize);

        // Второй раз сеть не нужна, даже после перезапуска.
        client = await ReopenAsync(client);
        Assert.Equal(content, await Read(client.OpenFileAsync(file, null, Token)));
        Assert.Equal(size, Telegram.Downloaded);
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Other_data_center_is_entered_once_and_left_when_idle()
    {
        var files = Enumerable.Range(0, 6).Select(i => (Content: Content(200_000, i), Message: Telegram.ReceiveDocument(_anna, Content(200_000, i), $"{i}", dc: 4))).ToList();
        var client = await LogInAsync();
        await Task.WhenAll(files.Select(async f => Assert.Equal(f.Content, await Read(client.OpenFileAsync(RemoteFile.Of(f.Message), null, Token)))));
        Assert.Equal(1, Telegram.LoginCount);
        await Until(() => Server.ConnectionsTo(4) == 0);
        Assert.Equal(1, Server.ConnectionsTo(2)); // основное соединение осталось

        // Ключ и вход сохранились: новое соединение обходится без них.
        var late = Telegram.ReceiveDocument(_anna, Content(10, 9), "ещё", dc: 4);
        var keys = Server.KeysCreated;
        client = await ReopenAsync(client);
        Assert.Equal(Content(10, 9), await Read(client.OpenFileAsync(RemoteFile.Of(late), null, Token)));
        Assert.Equal((1, keys), (Telegram.LoginCount, Server.KeysCreated));

        // А если сервер их забыл, вход переносится заново.
        Telegram.ForgetImportedLogins();
        var next = Telegram.ReceiveDocument(_anna, Content(20, 8), "и ещё", dc: 4);
        Assert.Equal(Content(20, 8), await Read(client.OpenFileAsync(RemoteFile.Of(next), null, Token)));
        Assert.Equal(2, Telegram.LoginCount);
        Assert.True(client.IsLoggedIn);
    }

    [Fact]
    public async Task Lost_key_of_another_data_center_does_not_end_the_login()
    {
        var first = Telegram.ReceiveDocument(_anna, Content(10), "а", dc: 4);
        var second = Telegram.ReceiveDocument(_anna, Content(20), "б", dc: 4);
        var client = await LogInAsync();
        await Read(client.OpenFileAsync(RemoteFile.Of(first), null, Token));
        Server.ForgetKeys(dc: 4);
        Telegram.ForgetImportedLogins();
        Assert.Equal(Content(20), await Read(client.OpenFileAsync(RemoteFile.Of(second), null, Token)));
        Assert.True(client.IsLoggedIn);
    }

    [Fact]
    public async Task Interrupted_download_continues_after_a_restart()
    {
        Timings.SilenceTimeout = TimeSpan.FromMinutes(1); // на занятой машине клиент иначе решит, что связи нет, и переспросит часть
        var content = Content(20 * Part + 500);
        var file = RemoteFile.Of(Telegram.ReceiveDocument(_anna, content, "фильм"));
        var client = await LogInAsync();
        var answered = 0;
        Telegram.Override = call => call.Method == UploadGetFile.TLId && ++answered > 8 ? new RpcErrorObject(420, "FLOOD_WAIT_100000") : null;
        using var stop = new CancellationTokenSource();
        var progress = new Progress();
        var opening = client.OpenFileAsync(file, progress, stop.Token);
        await Until(() => progress.Reports.LastOrDefault() == 8 * Part);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening);

        client = await ReopenAsync(client);
        Assert.False(client.IsFileLoaded(file));
        Assert.Equal(8 * Part, client.FilesSize);

        // Конец файла не успел попасть на диск: последняя часть скачается заново.
        var name = Assert.Single(Files.Names);
        Files[name] = Files[name][..(7 * Part + 100)];
        Telegram.Override = _ => null;
        progress = new Progress();
        Assert.Equal(content, await Read(client.OpenFileAsync(file, progress, Token)));
        Assert.Equal(8 * Part, progress.Reports.First());
        Assert.Equal(content.Length + Part, Telegram.Downloaded); // остальное дважды не скачивалось
    }

    [Fact]
    public async Task One_download_serves_everyone_who_waits()
    {
        var content = Content(6 * Part);
        var message = Telegram.ReceiveDocument(_anna, content, "общий");
        var client = await LogInAsync();
        using var stop = new CancellationTokenSource();
        var isHeld = true;
        Telegram.Override = call => call.Method == UploadGetFile.TLId && isHeld ? new RpcErrorObject(420, "FLOOD_WAIT_1") : null;
        var impatient = client.OpenFileAsync(RemoteFile.Of(message), null, stop.Token);
        var patient = Enumerable.Range(0, 3).Select(_ => Read(client.OpenFileAsync(RemoteFile.Of(message), null, Token))).ToList();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => impatient);
        Server.Locked(() => isHeld = false);
        foreach (var reading in patient)
            Assert.Equal(content, await reading);
        Assert.Equal(content.Length, Telegram.Downloaded);
    }

    [Fact]
    public async Task Abandoned_download_can_be_started_again_at_once()
    {
        var content = Content(30 * Part);
        var file = RemoteFile.Of(Telegram.ReceiveDocument(_anna, content, "передумал"));
        var client = await LogInAsync();
        Files.WriteTime = TimeSpan.FromMilliseconds(10); // прошлая загрузка ещё дописывает, а новая уже нужна
        for (var i = 1; i <= 8; i++)
        {
            using var stop = new CancellationTokenSource();
            var progress = new Progress();
            var opening = client.OpenFileAsync(file, progress, stop.Token);
            await Until(() => progress.Reports.LastOrDefault() >= i * Part);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening);
        }
        Assert.Equal(content, await Read(client.OpenFileAsync(file, null, Token)));
        Assert.Empty(Errors);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Expired_reference_is_refreshed_from_the_message(bool isChannel)
    {
        var chat = isChannel ? _channel : _anna;
        var content = Content(5 * Part);
        var client = await LogInAsync();
        var message = Telegram.ReceiveDocument(chat, content, "старый");
        await Synced(client);
        Telegram.ExpireReferences();
        Assert.Equal(content, await Read(client.OpenFileAsync(RemoteFile.Of(client.GetChat(chat).LastMessage), null, Token)));
        Assert.Equal(1, Count(MessagesGetMessages.TLId) + Count(ChannelsGetMessages.TLId)); // один раз на все части

        // Свежий пропуск попал и в кэш: после очистки файл скачивается без лишнего запроса.
        await client.ClearFilesAsync();
        Assert.Equal(content, await Read(client.OpenFileAsync(RemoteFile.Of(client.GetCachedHistory(chat, 10).Messages[0]), null, Token)));
        Assert.Equal(1, Count(MessagesGetMessages.TLId) + Count(ChannelsGetMessages.TLId));

        await client.ClearFilesAsync();
        Telegram.ExpireReferences();
        Telegram.Delete(chat, message.Id);
        var error = await Assert.ThrowsAsync<RpcException>(() => client.OpenFileAsync(RemoteFile.Of(message), null, Token));
        Assert.Equal("FILE_REFERENCE_EXPIRED", error.Error);
    }

    [Fact]
    public async Task Moved_file_is_found()
    {
        var content = Content(3 * Part);
        var message = Telegram.ReceiveDocument(_anna, content, "переехал", dc: 2);
        Telegram.MoveFiles(5);
        var client = await LogInAsync();
        Assert.Equal(content, await Read(client.OpenFileAsync(RemoteFile.Of(message), null, Token)));
    }

    [Fact]
    public async Task Photos_and_previews_have_several_sizes()
    {
        byte[] small = Content(5_000), medium = Content(50_000), large = Content(400_000);
        var message = Telegram.ReceivePhoto(_anna, new() { ["m"] = small, ["x"] = medium, ["y"] = large });
        Telegram.SetPhoto(_anna, Content(700), Content(9_000), dc: 5);
        Telegram.SetPhoto(_channel, Content(800), Content(8_000));
        var client = await LogInAsync();
        var file = RemoteFile.Of(message);
        Assert.Equal((800, 400, "image/jpeg"), (file.Width, file.Height, file.MimeType));
        Assert.Equal(large, await Read(client.OpenFileAsync(file, null, Token)));
        Assert.Equal(small, await Read(client.OpenFileAsync(RemoteFile.PreviewOf(message, 100), null, Token)));
        Assert.Equal(medium, await Read(client.OpenFileAsync(RemoteFile.PreviewOf(message, 201), null, Token)));
        Assert.Equal(large, await Read(client.OpenFileAsync(RemoteFile.PreviewOf(message, 5000), null, Token)));
        Assert.Equal(Content(700), await Read(client.OpenFileAsync(RemoteFile.PhotoOf(client.GetUser(101), false), null, Token)));
        Assert.Equal(Content(9_000), await Read(client.OpenFileAsync(RemoteFile.PhotoOf(client.GetUser(101), true), null, Token)));
        Assert.Equal(Content(8_000), await Read(client.OpenFileAsync(RemoteFile.PhotoOf(client.GetGroup(_channel), true), null, Token)));

        var placeholder = RemoteFile.PlaceholderOf(message);
        Assert.Equal([0xff, 0xd8], placeholder[..2]);
        Assert.Equal([5, 6, 7, 0xff, 0xd9], placeholder[^5..]);
        Assert.Equal((30, 40), (placeholder[164], placeholder[166]));

        var text = Telegram.Receive(_anna, "без файла");
        Assert.Null(RemoteFile.Of(text));
        Assert.Null(RemoteFile.PreviewOf(text, 100));
        Assert.Null(RemoteFile.PlaceholderOf(text));
        Assert.Null(RemoteFile.PhotoOf(client.Self, true));
        Assert.Null(RemoteFile.PhotoOf(new Chat { Id = 1, Photo = new ChatPhotoEmpty() }, true));
    }

    [Fact]
    public async Task Old_files_make_room_for_new_ones()
    {
        MaxFilesSize = 1_000_000;
        var messages = Enumerable.Range(0, 5).Select(i => Telegram.ReceiveDocument(_anna, Content(300_000, i), i.ToString())).ToList();
        var client = await LogInAsync();
        foreach (var message in messages.Take(3))
            await Read(client.OpenFileAsync(RemoteFile.Of(message), null, Token));
        await Task.Delay(5, Token);
        await Read(client.OpenFileAsync(RemoteFile.Of(messages[0]), null, Token)); // им воспользовались снова
        await Read(client.OpenFileAsync(RemoteFile.Of(messages[3]), null, Token));
        Assert.Equal([true, false, true, true, false], messages.Select(m => client.IsFileLoaded(RemoteFile.Of(m))));
        Assert.Equal((900_000, 900_000), (client.FilesSize, Files.Size));

        // Файл больше всего кэша всё равно можно открыть, пока не понадобится другой.
        var huge = Telegram.ReceiveDocument(_anna, Content(1_500_000, 7), "огромный");
        Assert.Equal(Content(1_500_000, 7), await Read(client.OpenFileAsync(RemoteFile.Of(huge), null, Token)));
        Assert.Equal(1_500_000, client.FilesSize);
        Assert.Equal(Content(300_000, 4), await Read(client.OpenFileAsync(RemoteFile.Of(messages[4]), null, Token)));
        Assert.Equal((300_000, 300_000), (client.FilesSize, Files.Size));

        await client.ClearFilesAsync();
        Assert.Equal((0, 0), (client.FilesSize, Files.Size));
    }

    [Fact]
    public async Task File_erased_or_damaged_by_someone_else_is_downloaded_again()
    {
        var file = RemoteFile.Of(Telegram.ReceiveDocument(_anna, Content(300_000), "стёртый"));
        var client = await LogInAsync();
        await Read(client.OpenFileAsync(file, null, Token));
        var name = Assert.Single(Files.Names);
        Files[name] = [];
        Assert.Equal(Content(300_000), await Read(client.OpenFileAsync(file, null, Token)));
        Files[name] = Content(1000);
        Assert.Equal(Content(300_000), await Read(client.OpenFileAsync(file, null, Token)));
    }

    [Fact]
    public async Task Logout_erases_the_files()
    {
        var file = RemoteFile.Of(Telegram.ReceiveDocument(_anna, Content(300_000), "личное"));
        var client = await LogInAsync();
        await Read(client.OpenFileAsync(file, null, Token));
        Telegram.Override = call => call.Method is UploadGetFile.TLId or UploadSaveFilePart.TLId ? new RpcErrorObject(420, "FLOOD_WAIT_100000") : null;
        var unfinished = client.OpenFileAsync(RemoteFile.Of(Telegram.ReceiveDocument(_anna, Content(300_000, 2), "в пути")), null, Token);
        await client.SendFileAsync(_anna, new MemoryStream(Content(100)), "неотправленное", "text/plain", false, cancellation: Token);
        await Until(() => Files.Names.Length == 3);
        await client.LogOutAsync(Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => unfinished);
        await Until(() => Files.Names.Length == 0);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.OpenFileAsync(file, null, Token));
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Unknown_files_are_removed_at_start()
    {
        var file = RemoteFile.Of(Telegram.ReceiveDocument(_anna, Content(1000), "нужный"));
        var client = await LogInAsync();
        await Read(client.OpenFileAsync(file, null, Token));
        await client.CloseAsync();
        Files["o123"] = Content(5);
        Files["мусор"] = Content(5);
        client = await OpenAsync();
        await Until(() => Files.Names.Length == 1);
        Assert.True(client.IsFileLoaded(file));
    }

    [Fact]
    public async Task Failures_are_reported_and_do_not_spoil_the_file()
    {
        var content = Content(6 * Part);
        var file = RemoteFile.Of(Telegram.ReceiveDocument(_anna, content, "трудный"));
        var client = await LogInAsync();
        Files.FreeSpace = 3 * Part;
        await Assert.ThrowsAsync<IOException>(() => client.OpenFileAsync(file, null, Token));
        Files.FreeSpace = null;

        Telegram.RedirectToCdn = true;
        await Assert.ThrowsAsync<NotSupportedException>(() => client.OpenFileAsync(file, null, Token));
        Telegram.RedirectToCdn = false;

        // Временные ошибки пережидаются сами.
        var refusals = new ConcurrentQueue<RpcErrorObject>([new(420, "FLOOD_WAIT_2"), new(500, "INTERNAL"), new(420, "FLOOD_PREMIUM_WAIT_1"), new(-503, "Timeout")]);
        Telegram.Override = call => call.Method == UploadGetFile.TLId && refusals.TryDequeue(out var refusal) ? refusal : null;
        Assert.Equal(content, await Read(client.OpenFileAsync(file, null, Token)));
        Assert.Empty(refusals);

        // Документ короче заявленного — не то, что отправляли.
        var cut = RemoteFile.Of(Telegram.ReceiveDocument(_anna, content, "урезанный"));
        Telegram.OnAnswer = answer => answer is UploadFile part ? new UploadFile { Type = part.Type, Bytes = part.Bytes[..^1] } : answer;
        await Assert.ThrowsAsync<IOException>(() => client.OpenFileAsync(cut, null, Token));
        Telegram.OnAnswer = answer => answer;
        Assert.Equal(content, await Read(client.OpenFileAsync(cut, null, Token)));
    }

    #endregion

    #region Отправка

    [Theory]
    [InlineData(1)]
    [InlineData(UploadPart)]
    [InlineData(UploadPart + 1)]
    [InlineData(1_000_000)]
    [InlineData(10 * 1024 * 1024)]
    [InlineData(10 * 1024 * 1024 + 1)]
    public async Task Document_is_sent_unchanged(int size)
    {
        var content = Content(size);
        var client = await LogInAsync();
        var progress = new ConcurrentQueue<long>();
        client.Events.OutgoingChanged += m => progress.Enqueue(m.File.Uploaded);
        var outgoing = await client.SendFileAsync(_anna, new MemoryStream(content), "отчёт.txt", "text/plain", false, "подпись", cancellation: Token);
        Assert.Equal((size, "отчёт.txt", "подпись"), (outgoing.File.Size, outgoing.File.Name, outgoing.Text));
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        await Synced(client);
        var sent = client.GetChat(_anna).LastMessage;
        Assert.Equal(content, Telegram.ContentOf(_anna, sent.Id()));
        Assert.Equal("подпись", ((Message)sent).MessageValue);
        await Until(() => progress.LastOrDefault() == size);

        // Своя копия остаётся в кэше: скачивать отправленное не нужно.
        var file = RemoteFile.Of(sent);
        await Until(() => client.IsFileLoaded(file));
        Assert.Equal(content, await Read(client.OpenFileAsync(file, null, Token)));
        Assert.Equal(0, Telegram.Downloaded);
        Assert.Equal((size, size), (client.FilesSize, Files.Size));
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Photo_is_sent_and_downloaded()
    {
        var content = Content(500_000);
        var client = await LogInAsync();
        await client.SendFileAsync(_channel, new MemoryStream(content), "фото.jpg", "image/jpeg", true, replyTo: 1, cancellation: Token);
        await Until(() => client.GetOutgoing(_channel).Count == 0);
        await Synced(client);
        var sent = (Message)client.GetChat(_channel).LastMessage;
        Assert.IsType<MessageMediaPhoto>(sent.Media);
        Assert.Equal(1, ((MessageReplyHeader)sent.ReplyTo).ReplyToMsgId);
        Assert.Equal(content, await Read(client.OpenFileAsync(RemoteFile.Of(sent), null, Token)));
        Assert.Equal(content.Length, Telegram.Downloaded); // сервер мог изменить фото, поэтому своя копия не годится
        await Until(() => Files.Names.Length == 1);
    }

    [Fact]
    public async Task Upload_continues_after_a_restart()
    {
        var content = Content(20 * UploadPart + 7);
        var client = await LogInAsync();
        var saved = 0;
        Telegram.Override = call => call.Method == UploadSaveFilePart.TLId && ++saved > 8 ? new RpcErrorObject(420, "FLOOD_WAIT_100000") : null;
        var outgoing = await client.SendFileAsync(_anna, new MemoryStream(content), "долгий", "text/plain", false, cancellation: Token);
        await Until(() => outgoing.File.Uploaded == 8 * UploadPart);
        client = await ReopenAsync(client);
        outgoing = Assert.Single(client.GetOutgoing(_anna));
        Assert.Equal((8 * UploadPart, "долгий"), (outgoing.File.Uploaded, outgoing.File.Name));
        var before = Server.Calls.Count;
        Telegram.Override = _ => null;
        client = await ReopenAsync(client);
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        Assert.Equal(content, Telegram.ContentOf(_anna, client.GetChat(_anna).LastMessage.Id()));
        Assert.All(Server.Calls.Skip(before).Where(c => c.Method == UploadSaveFilePart.TLId),
            c => Assert.InRange(UploadSaveFilePart.ReadBody(c.Body).FilePart, 8, 20)); // загруженное раньше не повторялось
        await Synced(client);
    }

    [Fact]
    public async Task Text_overtakes_a_file_but_files_keep_their_order()
    {
        var client = await LogInAsync();
        var isHeld = true;
        Telegram.Override = call => isHeld && call.Method == UploadSaveFilePart.TLId && UploadSaveFilePart.ReadBody(call.Body).Bytes.Length > 1000
            ? new RpcErrorObject(420, "FLOOD_WAIT_1") : null;
        await client.SendFileAsync(_anna, new MemoryStream(Content(5000)), "большой", "text/plain", false, "1", cancellation: Token);
        await client.SendFileAsync(_anna, new MemoryStream(Content(50)), "маленький", "text/plain", false, "2", cancellation: Token);
        client.SendMessage(_anna, "текст");
        await Until(() => client.GetChat(_anna).LastMessage is Message { MessageValue: "текст" });
        await Until(() => client.GetOutgoing(_anna).Count == 2 && client.GetOutgoing(_anna)[1].File.IsUploaded);
        await Task.Delay(50, Token);
        Assert.Equal(2, client.GetOutgoing(_anna).Count);
        Server.Locked(() => isHeld = false);
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        await Synced(client);
        Assert.Equal(["первое", "текст", "1", "2"], Server.Locked(() => Telegram[_anna].Messages.Values.Select(m => ((Message)m).MessageValue).ToArray()));
    }

    [Fact]
    public async Task Cancelled_and_refused_files_leave_nothing_behind()
    {
        var client = await LogInAsync();
        Telegram.Override = call => call.Method == UploadSaveFilePart.TLId ? new RpcErrorObject(420, "FLOOD_WAIT_100000") : null;
        var outgoing = await client.SendFileAsync(_anna, new MemoryStream(Content(1000)), "передумал", "text/plain", false, cancellation: Token);
        await Until(() => Count(UploadSaveFilePart.TLId) == 1);
        client.Cancel(outgoing);
        await Until(() => Files.Names.Length == 0);

        Telegram.Override = call => call.Method == MessagesSendMedia.TLId ? new RpcErrorObject(403, "CHAT_SEND_DOCS_FORBIDDEN") : null;
        outgoing = await client.SendFileAsync(_anna, new MemoryStream(Content(1000)), "нельзя", "text/plain", false, cancellation: Token);
        await Until(() => outgoing.Error == "CHAT_SEND_DOCS_FORBIDDEN");
        Telegram.Override = _ => null;
        client.Resend(outgoing);
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        Assert.Equal(1 + 1, Count(UploadSaveFilePart.TLId)); // второй раз загружать не пришлось

        await Assert.ThrowsAsync<ArgumentException>(() => client.SendFileAsync(_anna, new MemoryStream(), "пустой", "text/plain", false, cancellation: Token));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.SendFileAsync(_anna, new MemoryStream(new byte[10 * 1024 * 1024 + 1]), "огромное.jpg", "image/jpeg", true, cancellation: Token));
        Files.FreeSpace = 10;
        await Assert.ThrowsAsync<IOException>(() => client.SendFileAsync(_anna, new MemoryStream(Content(1000)), "не влез", "text/plain", false, cancellation: Token));
        await Until(() => Files.Names.Length == 1); // только копия доставленного
        await Synced(client);
    }

    [Fact]
    public async Task Parts_lost_by_the_server_are_uploaded_again()
    {
        var content = Content(300_000);
        var client = await LogInAsync();
        var losses = 2;
        Telegram.Override = call =>
        {
            if (call.Method == MessagesSendMedia.TLId && losses-- > 0)
                Telegram.ForgetUploads();
            return null;
        };
        await client.SendFileAsync(_anna, new MemoryStream(content), "потерянный", "text/plain", false, cancellation: Token);
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        Assert.Equal(content, Telegram.ContentOf(_anna, client.GetChat(_anna).LastMessage.Id()));

        losses = 100;
        var outgoing = await client.SendFileAsync(_anna, new MemoryStream(content), "безнадёжный", "text/plain", false, cancellation: Token);
        await Until(() => outgoing.Error == "FILE_PART_0_MISSING");
        losses = 2;
        client.Resend(outgoing); // попытки считаются заново
        await Until(() => client.GetOutgoing(_anna).Count == 0);

        losses = 100;
        outgoing = await client.SendFileAsync(_anna, new MemoryStream(content), "ещё один", "text/plain", false, cancellation: Token);
        await Until(() => outgoing.Error == "FILE_PART_0_MISSING");
        losses = 0;
        client = await ReopenAsync(client);
        outgoing = Assert.Single(client.GetOutgoing(_anna));
        Assert.Equal("FILE_PART_0_MISSING", outgoing.Error);
        client.Resend(outgoing);
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        await Synced(client);
    }

    #endregion

    [Theory, InlineData(1), InlineData(2), InlineData(3), InlineData(4)]
    public async Task Files_survive_a_connection_that_keeps_breaking(int seed)
    {
        var random = new Random(seed + int.Parse(Environment.GetEnvironmentVariable("GOLUB_CHAOS") ?? "0"));
        var received = Enumerable.Range(0, 6).Select(i => Content(random.Next(1, 900_000), i)).ToList();
        var messages = received.Select((content, i) => Telegram.ReceiveDocument(_anna, content, $"{i}", dc: random.Next(2) == 0 ? 2 : 4)).ToList();
        var client = await LogInAsync();
        var sent = Enumerable.Range(0, 4).Select(i => Content(random.Next(1, 900_000), 100 + i)).ToList();
        var isOver = false;
        var breaker = Task.Run(async () =>
        {
            while (!Volatile.Read(ref isOver))
            {
                await Task.Delay(random.Next(50, 400));
                Server.DropConnections();
            }
        }, Token);
        for (var i = 0; i < sent.Count; i++)
            await client.SendFileAsync(_channel, new MemoryStream(sent[i]), $"{i}", "text/plain", false, $"{i}", cancellation: Token);
        var reading = messages.Select(m => Read(client.OpenFileAsync(RemoteFile.Of(m), null, Token))).ToList();
        var texts = Enumerable.Range(0, 10).Select(i => client.SendMessage(_anna, $"текст {i}")).ToList();
        for (var i = 0; i < received.Count; i++)
            Assert.Equal(received[i], await reading[i]);
        await Until(() => client.GetOutgoing(_channel).Count == 0 && client.GetOutgoing(_anna).Count == 0);
        Volatile.Write(ref isOver, true);
        await breaker;
        await Synced(client);
        var delivered = Server.Locked(() => Telegram[_channel].Messages.Values.Cast<Message>().Skip(1).Select(m => m.Id).ToList());
        Assert.Equal(sent, delivered.Select(id => Telegram.ContentOf(_channel, id)));
        await Until(() => Files.Names.Length == received.Count + sent.Count);
        var unexpected = Errors.FirstOrDefault(e => e is not (IOException or MtpTransportException));
        Assert.True(unexpected == null, unexpected?.ToString());
    }
}
