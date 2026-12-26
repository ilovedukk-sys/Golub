using System.Net;
using Strizh.Media;

namespace Strizh.Tests;

/// <summary>Загрузка с запасом: сбои сети, отказ ссылки и перемотка не должны терять или повторять кадры.</summary>
public class TrackReaderTests
{
    static readonly byte[] File = System.IO.File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "video.mp4"));

    static CancellationToken Token => TestContext.Current.CancellationToken;

    int _renewals;

    static MediaFormat Format(string url = "https://video/1", string version = "1") =>
        new() { Itag = 135, Url = url, Size = File.Length, HeaderSize = Mp4Tests.HeaderSize(File), IsVideo = true, Version = version };

    TrackReader Create(Func<HttpRequestMessage, HttpResponseMessage> answer, Func<MediaFormat>? renew = null) =>
        new(new HttpClient(new FakeServer((request, _) => answer(request))), Format(), (_, _) =>
        {
            _renewals++;
            return Task.FromResult((renew ?? (() => Format()))());
        }, _ => TimeSpan.Zero);

    static async Task<List<TimeSpan>> ReadAllAsync(TrackReader reader)
    {
        var times = new List<TimeSpan>();
        while (await reader.ReadAsync(Token) is { } packet)
            times.Add(packet.Time);
        return times;
    }

    static async Task<List<TimeSpan>> ExpectedAsync(TimeSpan from = default)
    {
        using var reader = new TrackReader(new HttpClient(new FakeServer((request, _) => FakeServer.Part(File, request))), Format(), null);
        await reader.OpenAsync(Token);
        reader.Seek(from, false);
        return await ReadAllAsync(reader);
    }

    [Fact]
    public async Task Everything_is_read_in_order()
    {
        var times = await ExpectedAsync();
        Assert.Equal(150, times.Count);
        Assert.Equal(Enumerable.Range(0, 150).Select(i => i / 30.0), times.Order().Select(t => t.TotalSeconds), (a, b) => Math.Abs(a - b) < 0.001);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Failures_do_not_lose_frames(int seed)
    {
        var random = new Random(seed);
        var last = "";
        using var reader = Create(request =>
        {
            var url = request.RequestUri!.ToString();
            var isRepeated = last == request.Headers.GetValues("Range").Single();
            last = request.Headers.GetValues("Range").Single();
            if (!isRepeated)
                switch (random.Next(5))
                {
                    case 0: throw new HttpRequestException("нет сети");
                    case 1: return new(HttpStatusCode.Forbidden);
                    case 2: return new(HttpStatusCode.InternalServerError);
                    case 3: // обрыв посреди куска
                        var part = FakeServer.RangeOf(request);
                        return new(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(File[(int)part.From..(int)((part.From + part.To) / 2)]) };
                }
            return FakeServer.Part(File, request);
        });
        await reader.OpenAsync(Token);
        reader.Seek(TimeSpan.Zero, false);
        Assert.Equal(await ExpectedAsync(), await ReadAllAsync(reader));
        Assert.True(reader.Failures + reader.Renewals > 0);
        Assert.Equal(_renewals, reader.Renewals);
    }

    [Fact]
    public async Task Refused_link_is_replaced()
    {
        using var reader = Create(request => request.RequestUri!.AbsolutePath == "/2" || FakeServer.RangeOf(request).From == 0
            ? FakeServer.Part(File, request) : new(HttpStatusCode.Forbidden), () => Format("https://video/2"));
        await reader.OpenAsync(Token);
        reader.Seek(TimeSpan.Zero, false);
        Assert.Equal(await ExpectedAsync(), await ReadAllAsync(reader));
        Assert.Equal(1, reader.Renewals);
        Assert.Equal(0, reader.Failures);
    }

    [Fact]
    public async Task Constant_refusal_is_reported()
    {
        using var reader = Create(request => FakeServer.RangeOf(request).From == 0 ? FakeServer.Part(File, request) : new(HttpStatusCode.Forbidden));
        await reader.OpenAsync(Token);
        reader.Seek(TimeSpan.Zero, false);
        await Assert.ThrowsAsync<LinkRefusedException>(() => reader.ReadAsync(Token));
        Assert.Equal(3, reader.Renewals);
    }

    [Fact]
    public async Task Replaced_video_is_reported()
    {
        using var reader = Create(request => FakeServer.RangeOf(request).From == 0 ? FakeServer.Part(File, request) : new(HttpStatusCode.Forbidden),
            () => Format("https://video/2", "2"));
        await reader.OpenAsync(Token);
        reader.Seek(TimeSpan.Zero, false);
        await Assert.ThrowsAsync<FormatException>(() => reader.ReadAsync(Token));
    }

    [Fact]
    public async Task Lost_network_is_reported()
    {
        var isOnline = true;
        using var reader = Create(request => isOnline ? FakeServer.Part(File, request) : throw new HttpRequestException("нет сети"));
        await reader.OpenAsync(Token);
        isOnline = false;
        reader.Seek(TimeSpan.Zero, false);
        await Assert.ThrowsAsync<HttpRequestException>(() => reader.ReadAsync(Token));
        isOnline = true;
        reader.Seek(TimeSpan.FromSeconds(2.5), false); // «повторить» после ошибки
        Assert.Equal(await ExpectedAsync(TimeSpan.FromSeconds(2.5)), await ReadAllAsync(reader));
    }

    [Fact]
    public async Task Seeking_starts_from_a_key_frame()
    {
        using var reader = Create(request => FakeServer.Part(File, request));
        await reader.OpenAsync(Token);
        Assert.Equal(5, reader.Length.TotalSeconds, 0.01);
        var random = new Random(1);
        for (var i = 0; i < 200; i++)
        {
            var place = TimeSpan.FromSeconds(random.NextDouble() * 6); // бывает и за концом
            var start = reader.Seek(place, false);
            Assert.InRange(start, place - TimeSpan.FromSeconds(place.TotalSeconds > 5 ? 2.1 : 1.001), place);
            for (var j = random.Next(40); j >= 0; j--)
            {
                var packet = await reader.ReadAsync(Token);
                if (j == 0 || packet == null)
                    break;
                Assert.True(packet.Time >= start, $"{packet.Time} раньше {start}");
            }
        }
        var last = reader.Seek(TimeSpan.FromSeconds(3.2), false);
        var first = await reader.ReadAsync(Token);
        Assert.True(first.IsKey);
        Assert.Equal(last, first.Time);
    }

    [Fact]
    public async Task Exact_seeking_skips_earlier_packets()
    {
        using var reader = Create(request => FakeServer.Part(File, request));
        await reader.OpenAsync(Token);
        Assert.Equal(TimeSpan.FromSeconds(2.5), reader.Seek(TimeSpan.FromSeconds(2.5), true));
        Assert.All(await ReadAllAsync(reader), time => Assert.True(time > TimeSpan.FromSeconds(2.46)));
    }

    [Fact]
    public async Task Waiting_can_be_canceled()
    {
        using var reader = Create(request => FakeServer.RangeOf(request).From == 0 ? FakeServer.Part(File, request) : throw new HttpRequestException("нет сети"));
        await reader.OpenAsync(Token);
        using var cancel = new CancellationTokenSource();
        var reading = reader.ReadAsync(cancel.Token); // Seek ещё не было, данных нет
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
        reader.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => reader.ReadAsync(Token));
    }
}
