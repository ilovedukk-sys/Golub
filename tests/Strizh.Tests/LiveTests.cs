using Golub.Tls;
using Golub.Tls.Tests;
using Strizh.Media;
using Strizh.YouTube;

namespace Strizh.Tests;

/// <summary>
/// Настоящий YouTube. Запускаются, только если задать STRIZH_LIVE=1; со STRIZH_LIVE=tls соединение идёт через Golub.Tls, как на
/// телефоне. Из облака YouTube иногда просит подтвердить, что вы не бот: это не ошибка приложения.
/// </summary>
public class LiveTests
{
    const string Known = "aqz-KE-bpKQ"; // Big Buck Bunny, свободная лицензия

    static readonly string? Mode = Environment.GetEnvironmentVariable("STRIZH_LIVE");

    readonly HttpClient _http;
    readonly YouTubeClient _client;

    public LiveTests()
    {
        Assert.SkipWhen(string.IsNullOrEmpty(Mode), "Нужна сеть: STRIZH_LIVE=1");
        _http = new HttpClient(Mode == "tls" ? new TlsHttpHandler(new PcPlatform())
            : new HttpClientHandler { UseCookies = false, AutomaticDecompression = System.Net.DecompressionMethods.GZip });
        _client = new YouTubeClient(_http, new YouTubeSession(), "ru", "RU");
    }

    static CancellationToken Token => TestContext.Current.CancellationToken;

    static void Log(string text) => TestContext.Current.TestOutputHelper?.WriteLine(text);

    static void Log(Feed feed)
    {
        Log($"{feed.Items.Count} видео, продолжение: {feed.Next != null}");
        foreach (var item in feed.Items.Take(5))
            Log($"  {item.Id} {item.Length} | {item.Title} | {item.Author} | {item.Details}");
    }

    [Fact]
    public async Task Search_finds_videos_and_continues()
    {
        var first = await _client.SearchAsync("windows phone", null, Token);
        Log(first);
        Assert.True(first.Items.Count > 5);
        Assert.All(first.Items, item => Assert.True(item.Title != "" && item.Author != null));
        var second = await _client.SearchAsync("windows phone", first.Next, Token);
        Log(second);
        Assert.True(second.Items.Count > 5);
        Assert.NotEqual(first.Items[0].Id, second.Items[0].Id);
    }

    /// <summary>
    /// Сервера видео, картинок и входа Google. Что они ответят, неважно: проверяется, что с ними можно установить соединение и что
    /// их сертификатам есть чему доверять.
    /// </summary>
    [Theory]
    [InlineData("https://redirector.googlevideo.com/")]
    [InlineData("https://i.ytimg.com/vi/aqz-KE-bpKQ/mqdefault.jpg")]
    [InlineData("https://yt3.ggpht.com/")]
    [InlineData("https://s.youtube.com/")]
    [InlineData("https://oauth2.googleapis.com/")]
    [InlineData("https://www.googleapis.com/")]
    public async Task Other_servers_are_reachable(string address)
    {
        using var response = await _http.GetAsync(address, Token);
        var tls = Mode == "tls" ? TlsHttpHandler.ConnectionOf(response) : null;
        Log($"{(int)response.StatusCode} {response.Content.Headers.ContentType}, {tls?.Version} {tls?.CipherSuite}");
        if (address.EndsWith(".jpg"))
            Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>Видео раскодирует не этот тест, а ffmpeg: папку для дорожек задаёт STRIZH_DUMP.</summary>
    [Fact]
    public async Task Video_is_loaded_with_seeking()
    {
        var video = await _client.OpenAsync(Known, null, Token);
        Log($"{video.Title}, {video.Length}, клиент {video.Client}: " + string.Join(", ", video.Formats.Select(f => $"{f.Itag} {f.Width}x{f.Height}@{f.FramesPerSecond}")));
        using var streams = new VideoStreams(_http, _client, video, 480);
        await streams.OpenAsync(Token);
        Log($"дорожки {streams.Picture.Format.Itag} и {streams.Sound.Format.Itag}, длина {streams.Length}, сдвиг {streams.Picture.Track.Shift}, {streams.Sound.Track.Shift}");
        var dump = Environment.GetEnvironmentVariable("STRIZH_DUMP");
        foreach (var place in new[] { 0, 300 })
        {
            var start = streams.Seek(TimeSpan.FromSeconds(place));
            Assert.InRange(start.TotalSeconds, place - 10, place);
            using var picture = new MemoryStream();
            using var sound = new MemoryStream();
            TimeSpan pictureEnd = default, soundEnd = default;
            MediaPacket packet;
            for (var i = 0; (packet = await streams.Picture.ReadAsync(Token)).Time < start + TimeSpan.FromSeconds(12); i++)
            {
                Assert.True(i > 0 || (packet.IsKey && Math.Abs((packet.Time - start).TotalSeconds) < 0.2), $"{packet.Time} после {start}");
                picture.Write(packet.Data, packet.Offset, packet.Count);
                pictureEnd = packet.Time;
            }
            while ((packet = await streams.Sound.ReadAsync(Token)).Time < start + TimeSpan.FromSeconds(12))
            {
                sound.Write(packet.ToAdts(streams.Sound.Track));
                soundEnd = packet.Time;
            }
            Log($"с {start}: {picture.Length} байтов видео до {pictureEnd}, {sound.Length} байтов звука до {soundEnd}, {streams.Picture.Speed / 1024:0} КБ/с");
            if (dump != null)
            {
                await File.WriteAllBytesAsync(Path.Combine(dump, $"{place}.h264"), picture.ToArray(), Token);
                await File.WriteAllBytesAsync(Path.Combine(dump, $"{place}.aac"), sound.ToArray(), Token);
            }
        }
        Assert.Equal((0, 0), (streams.Picture.Failures, streams.Sound.Failures));
    }

    /// <summary>Десять минут подряд, как в пробе на телефоне: ни один кадр и ни один кусочек звука не теряется и не повторяется.</summary>
    [Fact]
    public async Task Whole_video_is_read_without_gaps()
    {
        var video = await _client.OpenAsync(Known, null, Token);
        using var streams = new VideoStreams(_http, _client, video, 360);
        await streams.OpenAsync(Token);
        streams.Seek(TimeSpan.Zero);
        async Task<int> CheckAsync(TrackReader reader)
        {
            var packets = new List<(TimeSpan Time, TimeSpan Duration)>();
            while (await reader.ReadAsync(Token) is { } packet)
                packets.Add((packet.Time, packet.Duration));
            packets.Sort();
            for (var i = 1; i < packets.Count; i++)
                Assert.Equal((packets[i - 1].Time + packets[i - 1].Duration).TotalMilliseconds, packets[i].Time.TotalMilliseconds, 0.01);
            Assert.InRange((reader.Length - packets[^1].Time).TotalSeconds, 0, 0.2);
            return packets.Count;
        }
        var counts = await Task.WhenAll(CheckAsync(streams.Picture), CheckAsync(streams.Sound));
        Log($"{streams.Length}: кадров {counts[0]}, кусочков звука {counts[1]}, сбоев {streams.Picture.Failures + streams.Sound.Failures}, "
            + $"новых ссылок {streams.Picture.Renewals + streams.Sound.Renewals}");
    }

    /// <summary>Другой клиент даёт те же файлы, иначе после отказа видео пришлось бы начинать заново.</summary>
    [Fact]
    public async Task Clients_give_the_same_files()
    {
        var first = await _client.OpenAsync(Known, null, Token);
        var second = await _client.OpenAsync(Known, first.Client, Token);
        Log($"{first.Client} и {second.Client}");
        Assert.SkipWhen(first.Client == second.Client, "Второй клиент сейчас недоступен");
        foreach (var format in first.Formats.Where(f => f.IsVideo || f.IsMain))
        {
            var other = second.Find(format.Itag, format.Version);
            Log($"{format.Itag}: {format.Size} и {other?.Size}, {format.Version} и {other?.Version}");
            Assert.Equal((format.Size, format.Version, format.HeaderSize), (other?.Size, other?.Version, other?.HeaderSize ?? 0));
        }
    }

    /// <summary>
    /// Новый сеанс без ленты; после просмотра лента появляется. Видео здесь действительно загружается, а сообщается ровно о том,
    /// что загружено.
    /// </summary>
    [Fact]
    public async Task Feed_appears_after_watching()
    {
        var before = await _client.GetHomeAsync(null, Token);
        Log(before);
        Assert.Empty(before.Items);
        var found = await _client.SearchAsync("chess lesson endgame", null, Token);
        foreach (var item in found.Items.Take(3))
        {
            var video = await _client.OpenAsync(item.Id, null, Token);
            using var streams = new VideoStreams(_http, _client, video, 144);
            await streams.OpenAsync(Token);
            streams.Seek(TimeSpan.Zero);
            var reporter = new WatchReporter(_client, video);
            var next = TimeSpan.Zero;
            while (await streams.Sound.ReadAsync(Token) is { } packet && packet.Time < TimeSpan.FromSeconds(95))
                if (packet.Time >= next)
                {
                    reporter.Show(packet.Time);
                    next += TimeSpan.FromSeconds(1);
                }
            await reporter.FinishAsync();
            Log($"{item.Title}: {video.Client}, сообщений {reporter.Sent}, новых ссылок {streams.Sound.Renewals}");
        }
        await Task.Delay(3000, Token);
        var after = await _client.GetHomeAsync(null, Token);
        Log(after);
        Assert.NotEmpty(after.Items);
        if (after.Next != null)
            Log(await _client.GetHomeAsync(after.Next, Token));
        var restored = new YouTubeClient(_http, YouTubeSession.Load(_client.Session.Save()), "ru", "RU");
        Assert.NotEmpty((await restored.GetHomeAsync(null, Token)).Items); // лента переживает перезапуск
    }
}
