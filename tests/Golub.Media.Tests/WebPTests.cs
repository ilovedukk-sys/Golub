using System.Security.Cryptography;
using System.Text.Json;

namespace Golub.Media.Tests;

/// <summary>Эталоны созданы libwebp: tools/webp-fixtures.py. Совпасть должна каждая точка.</summary>
public class WebPTests
{
    static readonly Dictionary<string, JsonElement> Cases = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "webp.jsonl"))
        .Select(line => JsonDocument.Parse(line).RootElement).ToDictionary(e => e.GetProperty("name").GetString()!);

    public static TheoryData<string> Names => [.. Cases.Keys];

    static CancellationToken Token => TestContext.Current.CancellationToken;

    static byte[] Data(string name) => Cases[name].GetProperty("data").GetBytesFromBase64();

    static MediaError ErrorOf(byte[] data, WebPOptions? options = null) =>
        Assert.Throws<MediaFormatException>(() => WebPDecoder.Decode(data, options, Token)).Error;

    [Theory, MemberData(nameof(Names))]
    public void Every_pixel_is_the_same_as_in_libwebp(string name)
    {
        var expected = Cases[name];
        var picture = WebPDecoder.DecodeStraight(Data(name), new WebPOptions(), Token);
        Assert.Equal((expected.GetProperty("width").GetInt32(), expected.GetProperty("height").GetInt32()), (picture.Width, picture.Height));
        Assert.Equal(expected.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(picture.Pixels)));
    }

    [Fact]
    public async Task Color_is_multiplied_by_alpha()
    {
        var straight = WebPDecoder.DecodeStraight(Data("почти стикер"), new WebPOptions(), Token).Pixels;
        var ready = (await WebPDecoder.DecodeAsync(Data("почти стикер"), null, Token)).Pixels;
        for (var i = 0; i < ready.Length; i++)
            Assert.Equal(i % 4 == 3 ? straight[i] : (straight[i] * straight[i | 3] + 127) / 255, ready[i]);
    }

    [Fact]
    public void Picture_can_be_shrunk()
    {
        Picture Decode(int width) => WebPDecoder.Decode(Data("почти стикер"), new WebPOptions { DecodePixelWidth = width }, Token);
        var picture = Decode(0);
        Assert.Equal((512, 460), (picture.Width, picture.Height));
        Assert.Equal((512, 460), (Decode(1000).Width, Decode(1000).Height));
        var small = Decode(100);
        Assert.Equal((100, 89, 100 * 89 * 4), (small.Width, small.Height, small.Pixels.Length));
        long Sum(Picture p) => p.Pixels.Sum(b => (long)b) * 1000 / p.Pixels.Length;
        Assert.InRange(Sum(small), Sum(picture) * 97 / 100, Sum(picture) * 103 / 100);
        Assert.Equal((1, 1), (new Picture(1000, 1, new byte[4000]).Shrink(1).Width, new Picture(1000, 1, new byte[4000]).Shrink(1).Height));
    }

    [Fact]
    public void Too_large_picture_is_refused_before_it_takes_memory()
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(MediaError.TooLarge, ErrorOf(HostileWebP.Blank(16384, 16384)));
        Assert.Equal(MediaError.TooLarge, ErrorOf(HostileWebP.Blank(2049, 2048)));
        Assert.Equal(MediaError.TooLarge, ErrorOf(Data("качество 50"), new WebPOptions { MaxPixels = 120 * 90 - 1 }));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1 << 20);

        Assert.Equal(120, WebPDecoder.Decode(Data("качество 50"), new WebPOptions { MaxPixels = 120 * 90 }, Token).Width);
        var largest = WebPDecoder.Decode(HostileWebP.Blank(2048, 2048), null, Token);
        Assert.Equal((2048, 2048), (largest.Width, largest.Height));
    }

    [Fact]
    public void Error_tells_the_reason()
    {
        Assert.Equal(MediaError.WrongFormat, ErrorOf([1, 2, 3]));
        Assert.Equal(MediaError.WrongFormat, ErrorOf(new byte[100]));
        Assert.Equal(MediaError.Corrupt, ErrorOf(HostileWebP.File(("EXIF", new byte[10]))));
        Assert.Equal(MediaError.Corrupt, ErrorOf(HostileWebP.File(("VP8 ", new byte[100]))));
        Assert.Equal(MediaError.Corrupt, ErrorOf(HostileWebP.File(("VP8L", new byte[100]))));
        Assert.Throws<ArgumentNullException>(() => WebPDecoder.Decode(null, null, Token));
        Assert.False(WebPDecoder.IsWebP([1, 2, 3]));
        Assert.False(WebPDecoder.IsWebP(null));
        Assert.True(WebPDecoder.IsWebP(Data("качество 50")[..16]));
    }

    /// <summary>Оборванный файл — ошибка, но по желанию можно увидеть то, что уцелело.</summary>
    [Theory, MemberData(nameof(Names))]
    public void Truncated_file_is_an_error(string name)
    {
        var data = Data(name);
        if (name == "движущаяся")
            return; // от неё нужен только первый кадр, и обрыв дальше не важен
        foreach (var share in new[] { 0.3, 0.6, 0.9 })
            Assert.Equal(MediaError.Corrupt, ErrorOf(data[..Math.Max(16, (int)(data.Length * share))]));
    }

    [Fact]
    public void Truncated_picture_can_be_shown_if_asked()
    {
        var data = Data("качество 90");
        var half = WebPDecoder.Decode(data[..(data.Length / 2)], new WebPOptions { AcceptDamaged = true }, Token);
        var whole = WebPDecoder.Decode(data, null, Token);
        Assert.Equal(whole.Pixels.Length, half.Pixels.Length);
        Assert.Equal(whole.Pixels.Take(120 * 4 * 16), half.Pixels.Take(120 * 4 * 16)); // верх картинки цел
        Assert.NotEqual(whole.Pixels, half.Pixels);
    }

    [Fact]
    public async Task Decoding_can_be_cancelled()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WebPDecoder.DecodeAsync(Data("качество 50"), null, new CancellationToken(true)));
        // И посреди работы: вся картинка раскодируется намного дольше.
        using var stop = new CancellationTokenSource(20);
        Assert.Throws<OperationCanceledException>(() =>
            WebPDecoder.Decode(HostileWebP.Blank(4096, 4096), new WebPOptions { MaxPixels = int.MaxValue }, stop.Token));
    }

    /// <summary>Картинку присылает кто угодно: испорченный файл может дать мусор или ошибку, но не зависание и не падение.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void Broken_file_is_harmless(bool acceptDamaged)
    {
        var random = new Random(5);
        var options = new WebPOptions { AcceptDamaged = acceptDamaged };
        foreach (var name in Cases.Keys.Where(n => n != "почти стикер"))
            for (var i = 0; i < 30; i++)
            {
                var data = Data(name);
                if (i % 3 == 0)
                    data = data[..random.Next(data.Length)];
                else
                    for (var n = random.Next(1, 6); n > 0; n--)
                        data[random.Next(12, data.Length)] = (byte)random.Next(256);
                try
                {
                    WebPDecoder.Decode(data, options, Token);
                }
                catch (MediaFormatException)
                {
                    // Так и должно быть.
                }
            }
    }

    /// <summary>Файл в несколько байт не должен занимать сотни мегабайт: на телефоне приложению положено 185.</summary>
    [Fact]
    public void Small_file_cannot_take_all_memory()
    {
        foreach (var (data, error) in new[] { (HostileWebP.ManyMissingGroups(), MediaError.Corrupt), (HostileWebP.ManyRealGroups(), MediaError.TooLarge) })
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal(error, ErrorOf(data));
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 64 << 20);
        }
    }

    /// <summary>Переполнение стека нельзя поймать: приложение просто закрылось бы.</summary>
    [Fact]
    public void Nested_frames_do_not_overflow_the_stack() => Assert.Equal(MediaError.Corrupt, ErrorOf(HostileWebP.NestedFrames(100_000)));
}
