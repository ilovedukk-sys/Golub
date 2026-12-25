using System.Security.Cryptography;
using System.Text.Json;
using Golub.Media;

namespace Golub.Tests;

/// <summary>Эталоны созданы libwebp: tools/webp-fixtures.py. Совпасть должна каждая точка.</summary>
public class WebPTests
{
    static readonly Dictionary<string, JsonElement> Cases = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "webp.jsonl"))
        .Select(line => JsonDocument.Parse(line).RootElement).ToDictionary(e => e.GetProperty("name").GetString());

    public static TheoryData<string> Names => [.. Cases.Keys];

    static byte[] Data(string name) => Cases[name].GetProperty("data").GetBytesFromBase64();

    [Theory, MemberData(nameof(Names))]
    public void Every_pixel_is_the_same_as_in_libwebp(string name)
    {
        var expected = Cases[name];
        var picture = WebPFile.DecodeStraight(Data(name));
        Assert.Equal((expected.GetProperty("width").GetInt32(), expected.GetProperty("height").GetInt32()), (picture.Width, picture.Height));
        Assert.Equal(expected.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(picture.Pixels)));
    }

    [Fact]
    public void Color_is_multiplied_by_alpha()
    {
        var straight = WebPFile.DecodeStraight(Data("почти стикер")).Pixels;
        var ready = WebPFile.Decode(Data("почти стикер")).Pixels;
        for (var i = 0; i < ready.Length; i++)
            Assert.Equal(i % 4 == 3 ? straight[i] : (straight[i] * straight[i | 3] + 127) / 255, ready[i]);
    }

    [Fact]
    public void Picture_can_be_shrunk()
    {
        var picture = WebPFile.Decode(Data("почти стикер"));
        Assert.Same(picture, picture.Shrink(512));
        var small = picture.Shrink(100);
        Assert.Equal((100, 89, 100 * 89 * 4), (small.Width, small.Height, small.Pixels.Length));
        long Sum(Picture p) => p.Pixels.Sum(b => (long)b) * 1000 / p.Pixels.Length;
        Assert.InRange(Sum(small), Sum(picture) * 97 / 100, Sum(picture) * 103 / 100);
        Assert.Equal((1, 1), (new Picture(1000, 1, new byte[4000]).Shrink(1).Width, new Picture(1000, 1, new byte[4000]).Shrink(1).Height));
    }

    /// <summary>Стикер присылает кто угодно: испорченный файл может дать мусор или ошибку, но не зависание и не падение.</summary>
    [Fact]
    public void Broken_file_is_harmless()
    {
        var random = new Random(5);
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
                    WebPFile.Decode(data);
                }
                catch (FormatException)
                {
                    // Так и должно быть.
                }
            }
        Assert.False(WebPFile.IsWebP([1, 2, 3]));
        Assert.Throws<FormatException>(() => WebPFile.Decode(new byte[100]));
    }

    /// <summary>Файл в несколько байт не должен занимать сотни мегабайт: на телефоне приложению положено 185.</summary>
    [Fact]
    public void Small_file_cannot_take_all_memory()
    {
        foreach (var data in new[] { HostileWebP.ManyMissingGroups(), HostileWebP.ManyRealGroups() })
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Throws<FormatException>(() => WebPFile.Decode(data));
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 64 << 20);
        }
    }

    /// <summary>Переполнение стека нельзя поймать: приложение просто закрылось бы.</summary>
    [Fact]
    public void Nested_frames_do_not_overflow_the_stack() =>
        Assert.Throws<FormatException>(() => WebPFile.Decode(HostileWebP.NestedFrames(100_000)));
}
