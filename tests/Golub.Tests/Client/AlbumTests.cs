using Golub.Client;
using Golub.Screens;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

/// <summary>Альбомы и кружки.</summary>
public class AlbumTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly UiThread _ui = new();
    readonly PeerId _anna, _channel;

    public AlbumTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        _channel = Telegram.AddChannel(301, "Супергруппа");
    }

    ChatScreen Open(TelegramClient client, PeerId chat)
    {
        var screen = _ui.Run(() => new ChatScreen(client, chat));
        _ui.Run(screen.OpenAsync).GetAwaiter().GetResult();
        return screen;
    }

    /// <summary>То, что видит человек: сколько картинок и подпись.</summary>
    string[] Shown(ChatScreen screen) => _ui.Run(() => screen.Rows.Where(row => !row.IsHidden)
        .Select(row => (row.Author == null ? "" : row.Author + ": ") + (row.Album == null ? "" : $"[{row.Album.Length}] ") + string.Concat(row.Caption.Select(part => part.Text))).ToArray());

    async Task Expect(ChatScreen screen, params string[] rows)
    {
        for (var i = 0; i < 300 && !Shown(screen).SequenceEqual(rows); i++)
            await Task.Delay(10, Token);
        Assert.Equal(rows, Shown(screen));
        Assert.Empty(_ui.Errors);
    }

    MessageRow AlbumOf(ChatScreen screen) => _ui.Run(() => screen.Rows.First(row => row.Album != null));

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
    }

    [Fact]
    public async Task Album_is_one_message()
    {
        Telegram.Receive(_channel, "до");
        Telegram.ReceiveAlbum(_channel, (800, 600, 0, "Отпуск"), (600, 800, 0, null), (1280, 720, 75, null));
        Telegram.Receive(_channel, "после");
        var client = await LogInAsync();
        var screen = Open(client, _channel);
        await Expect(screen, "Анна: до", "[3] Отпуск", "после");
        Assert.Equal(5, screen.Rows.Count); // сами сообщения на месте: от них зависят прокрутка и отметка о прочтении
        var album = AlbumOf(screen);
        Assert.Equal([null, null, "1:15"], album.Album.Select(tile => tile.Row.VideoLength));
        Assert.Equal("Отпуск", album.CaptionText);

        // Новый альбом приходит по одному сообщению и собирается на глазах.
        Telegram.ReceiveAlbum(_channel, (100, 100, 0, null), (100, 100, 0, null));
        await Expect(screen, "Анна: до", "[3] Отпуск", "после", "[2] ");
        Telegram.ReceiveAlbum(_channel, (100, 100, 0, "другой"), (100, 100, 0, null)); // соседний альбом с ним не слипается
        await Expect(screen, "Анна: до", "[3] Отпуск", "после", "[2] ", "[2] другой");
        await Synced(client);
        client = await ReopenAsync(client);
        await Expect(Open(client, _channel), "Анна: до", "[3] Отпуск", "после", "[2] ", "[2] другой");
    }

    [Fact]
    public async Task Album_is_joined_across_pages()
    {
        Telegram.HistoryPageSize = 3;
        Telegram.Receive(_anna, "самое старое");
        Telegram.ReceiveAlbum(_anna, [.. Enumerable.Range(0, 8).Select(i => (100 + i * 10, 100, 0, i == 0 ? "Подпись" : null))]);
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        for (var i = 0; i < 10 && _ui.Run(() => screen.HasMore); i++)
            await _ui.Run(screen.LoadOlderAsync);
        await Expect(screen, "самое старое", "[8] Подпись");
        Assert.NotNull(_ui.Run(() => screen.Rows[0].Day));
        await Synced(client);
    }

    [Fact]
    public async Task Actions_apply_to_the_whole_album()
    {
        Telegram.AddReactionIcon("👍", [1]);
        var album = Telegram.ReceiveAlbum(_anna, (100, 100, 0, null), (100, 100, 0, "Подпись"), (100, 100, 0, null));
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        await Expect(screen, "[3] Подпись");
        var row = AlbumOf(screen);

        Assert.True(await _ui.Run(() => screen.ForwardAsync(row, _channel)));
        Assert.Equal(3, Telegram[_channel].Messages.Count);
        _ui.Run(() => screen.Reply(row));
        Assert.True(await _ui.Run(() => screen.SubmitAsync("красиво")));
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        Assert.Equal(album[0].Id, ((MessageReplyHeader)((Message)Telegram[_anna].Top).ReplyTo).ReplyToMsgId);

        // К сообщению из середины альбома прокрутка приводит туда, где он показан.
        Assert.Same(row, await _ui.Run(() => screen.FindAsync(album[1].Id)));

        var icons = await _ui.Run(screen.GetReactionsAsync);
        Assert.True(await _ui.Run(() => screen.ReactAsync(row, icons[0])));
        Assert.Equal("👍", Assert.Single(row.ShownReactions).Emoji);
        Assert.NotNull(((Message)Telegram[_anna].Messages[album[0].Id]).Reactions); // у альбома они на первом сообщении
        Assert.True(await _ui.Run(() => screen.DeleteAsync(row, true)));
        await Expect(screen, "красиво");
        await Synced(client);
    }

    [Fact]
    public async Task Album_changes_when_its_messages_do()
    {
        var album = Telegram.ReceiveAlbum(_anna, (100, 100, 0, "Раз"), (100, 100, 0, null), (100, 100, 0, "Три"));
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        await Expect(screen, "[3] Раз\nТри"); // подписи бывают и у нескольких картинок
        var changes = 0;
        var leader = AlbumOf(screen);
        leader.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(MessageRow.Album) ? 1 : 0;
        Telegram.Edit(_anna, album[0].Id, "Один");
        await Expect(screen, "[3] Один\nТри");
        Assert.True(changes > 0); // видимая строка узнала о правке скрытой
        Telegram.Delete(_anna, album[2].Id); // исчезла та, что показывала альбом
        await Expect(screen, "[2] Один");
        Telegram.Delete(_anna, album[0].Id);
        await Expect(screen, "");
        Assert.Null(screen.Rows.Single().Album); // осталось одно фото — это уже не альбом
        await Synced(client);
    }

    [Fact]
    public async Task Own_album_is_edited_where_its_caption_is()
    {
        var album = Telegram.ReceiveAlbum(_anna, (100, 100, 0, null), (100, 100, 0, "Подпись"));
        foreach (var message in album)
            message.Out = true;
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        await Expect(screen, "[2] Подпись");
        var row = AlbumOf(screen);
        Assert.True(screen.CanEdit(row));
        _ui.Run(() => screen.Edit(row));
        Assert.True(await _ui.Run(() => screen.SubmitAsync("Новая")));
        await Expect(screen, "[2] Новая");
        Assert.Equal("Новая", ((Message)Telegram[_anna].Messages[album[1].Id]).MessageValue);
        await Synced(client);
    }

    [Fact]
    public async Task Unread_line_stands_above_the_album()
    {
        var old = Telegram.Receive(_anna, "прочитано");
        Telegram.ReadInbox(_anna, old.Id);
        Telegram.ReceiveAlbum(_anna, (100, 100, 0, "Новое"), (100, 100, 0, null));
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        await Expect(screen, "прочитано", "[2] Новое");
        Assert.True(AlbumOf(screen).StartsUnread);
        Assert.Same(AlbumOf(screen), screen.FirstUnread);
        _ui.Run(() => screen.Seen(screen.Rows[^1]));
        await Until(() => Telegram[_anna].Unread == 0);
        await Synced(client);
    }

    [Fact]
    public async Task Files_stay_separate()
    {
        Telegram.ReceiveFiles(_anna, "отчёт.pdf", "смета.pdf");
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        Assert.Equal(["отчёт.pdf", "смета.pdf"], screen.Rows.Select(row => row.FileName));
        Assert.All(screen.Rows, row => Assert.True(!row.IsHidden && row.Album == null));
    }

    [Fact]
    public void Layout_fills_the_width_and_keeps_the_order()
    {
        var random = new Random(3);
        for (var n = 0; n < 2000; n++)
        {
            var ratios = Enumerable.Range(0, random.Next(2, 11)).Select(_ => random.Next(20) == 0 ? double.NaN : Math.Pow(4, random.NextDouble() * 2 - 1)).ToArray();
            var places = AlbumLayout.Place(ratios, 280, 130);
            Assert.Equal(ratios.Length, places.Length);
            var rows = places.GroupBy(p => p[1]).ToList();
            Assert.Equal(places, rows.SelectMany(row => row)); // порядок прежний
            double bottom = 0;
            foreach (var row in rows)
            {
                Assert.InRange(row.Count(), 1, 3);
                Assert.True(row.Key >= bottom);
                Assert.Single(row.Select(p => p[3]).Distinct());
                Assert.Equal(0, row.First()[0]);
                Assert.Equal(280, row.Last()[0] + row.Last()[2]);
                double right = -3;
                foreach (var place in row)
                {
                    Assert.Equal(right + 3, place[0]);
                    Assert.InRange(place[2], 40, 280);
                    right = place[0] + place[2];
                }
                bottom = row.Key + row.First()[3];
            }
            Assert.InRange(bottom, 60, 1200);
        }
    }

    [Fact]
    public async Task Round_video_is_played_in_place()
    {
        var content = new byte[5000];
        var message = Telegram.ReceiveRound(_anna, content, 15);
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        var row = screen.Rows.Single();
        Assert.Equal((true, true, 200, 200, "0:15"), (row.IsRound, row.IsUnheard, row.PictureWidth, row.PictureHeight, row.RoundLeft));
        Assert.Equal((null, null, 0), (row.FileName, row.VideoLength, row.Text.Length)); // это не файл, и подписывать его нечем
        await using (var stream = await _ui.Run(() => screen.OpenFileAsync(row)))
            Assert.Equal(content.Length, stream.Length);
        _ui.Run(() => screen.Listened(row));
        Assert.False(row.IsUnheard);
        await Until(() => !((Message)Telegram[_anna].Messages[message.Id]).MediaUnread);
        row.Played = 0.6;
        Assert.Equal("0:06", row.RoundLeft);
        await Synced(client);
        Assert.Empty(_ui.Errors);
    }
}
