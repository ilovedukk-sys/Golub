using System.Buffers.Binary;

namespace Golub.Media.Tests;

/// <summary>Записи созданы libopus: tools/voice-fixtures.sh. В них по секунде звука трёх частот.</summary>
public class OggOpusTests
{
    static readonly int[] Tones = [300, 800, 1500];

    static CancellationToken Token => TestContext.Current.CancellationToken;

    static byte[] Data(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", $"voice-{name}.ogg"));

    static OggOpusReader Open(string name) => new(new MemoryStream(Data(name)));

    static short[] ReadAll(OggOpusReader reader)
    {
        var all = new List<short>();
        while (reader.Read() is { } part)
            all.AddRange(part);
        return [.. all];
    }

    static MediaError ErrorOf(byte[] data, OggOpusOptions? options = null) =>
        Assert.Throws<MediaFormatException>(() => OggOpusDecoder.Decode(data, options, Token)).Error;

    static short[] Channel(PcmSound sound, int channel) => [.. sound.Samples.Where((_, i) => i % sound.Channels == channel)];

    /// <summary>Какая из частот звучит сильнее всех и какова её доля в громкости.</summary>
    static (int Tone, double Share) Loudest(short[] samples, double from, double length)
    {
        const int rate = OggOpusReader.Rate;
        var part = samples.Skip((int)(from * rate)).Take((int)(length * rate)).Select(s => (double)s).ToArray();
        var total = part.Sum(s => s * s) * part.Length / 2;
        return Tones.Select(tone =>
        {
            double sin = 0, cos = 0;
            for (var i = 0; i < part.Length; i++)
            {
                sin += part[i] * Math.Sin(2 * Math.PI * tone * i / rate);
                cos += part[i] * Math.Cos(2 * Math.PI * tone * i / rate);
            }
            return (tone, (sin * sin + cos * cos) / total);
        }).MaxBy(t => t.Item2);
    }

    /// <summary>Страницы файла Ogg. Каждую можно изменить и собрать файл заново, с верными контрольными суммами.</summary>
    static List<byte[]> Pages(byte[] data)
    {
        var pages = new List<byte[]>();
        for (var at = 0; at < data.Length; at += pages[^1].Length)
        {
            var parts = data[at + 26];
            pages.Add(data[at..(at + 27 + parts + data.Skip(at + 27).Take(parts).Sum(p => p))]);
        }
        return pages;
    }

    static byte[] Join(IEnumerable<byte[]> pages)
    {
        var file = new MemoryStream();
        foreach (var page in pages)
        {
            var copy = page.ToArray();
            copy.AsSpan(22, 4).Clear();
            var check = 0u;
            foreach (var value in copy)
            {
                check ^= (uint)value << 24;
                for (var bit = 0; bit < 8; bit++)
                    check = (check & 0x80000000) != 0 ? check << 1 ^ 0x04C11DB7 : check << 1;
            }
            BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(22), check);
            file.Write(copy);
        }
        return file.ToArray();
    }

    static byte[] WithHead(string name, Action<byte[]> change)
    {
        var pages = Pages(Data(name));
        change(pages[0]); // сам заголовок начинается с 28-го байта страницы
        return Join(pages);
    }

    [Theory, InlineData("usual", 1), InlineData("long-packets", 1), InlineData("short-packets", 1), InlineData("stereo", 2)]
    public async Task Recording_is_decoded(string name, int channels)
    {
        var sound = await OggOpusDecoder.DecodeAsync(Data(name), null, Token);
        Assert.Equal((48000, channels, TimeSpan.FromSeconds(3)), (sound.Rate, sound.Channels, sound.Duration));
        for (var channel = 0; channel < channels; channel++)
            for (var i = 0; i < 3; i++)
            {
                var (tone, share) = Loudest(Channel(sound, channel), i + 0.1, 0.8);
                Assert.Equal(Tones[i], tone);
                Assert.InRange(share, 0.9, 1.01);
            }
        // По частям получается то же самое.
        var reader = Open(name);
        Assert.Equal(channels, reader.Channels);
        Assert.Equal(sound.Samples, ReadAll(reader));
        Assert.Equal(sound.Duration, reader.Position);
    }

    [Fact]
    public void Channels_are_not_mixed_unless_asked()
    {
        var stereo = OggOpusDecoder.Decode(Data("two-channels"), null, Token);
        Assert.Equal((2, 96000 * 2), (stereo.Channels, stereo.Samples.Length));
        foreach (var (channel, expected) in new[] { (0, 300), (1, 1500) })
        {
            var (tone, share) = Loudest(Channel(stereo, channel), 0.1, 1.8);
            Assert.Equal(expected, tone);
            Assert.InRange(share, 0.95, 1.01);
        }
        var mono = OggOpusDecoder.Decode(Data("two-channels"), new OggOpusOptions { Mono = true }, Token);
        Assert.Equal((1, 96000), (mono.Channels, mono.Samples.Length));
        Assert.InRange(Loudest(mono.Samples, 0.1, 1.8).Share, 0.4, 0.6);
    }

    [Fact]
    public void Playback_can_start_from_any_place()
    {
        var reader = Open("usual");
        var whole = ReadAll(reader);
        foreach (var second in new[] { 2.2, 0.0, 1.35, 0.05 })
        {
            reader.Seek(TimeSpan.FromSeconds(second));
            Assert.Equal(second, reader.Position.TotalSeconds, 0.001);
            var rest = ReadAll(reader);
            Assert.Equal(whole.Length - (int)(second * OggOpusReader.Rate), rest.Length);
            Assert.Equal(Tones[(int)second], Loudest(rest, 0.05, 0.5).Tone);
            // После короткого разгона звук тот же, что и при прослушивании подряд.
            var same = whole.Skip(whole.Length - rest.Length + 9600).Zip(rest.Skip(9600), (a, b) => Math.Abs(a - b)).Take(9600).Average();
            Assert.InRange(same, 0, 300);
        }
        reader.Seek(TimeSpan.FromSeconds(100));
        Assert.Null(reader.Read());
    }

    /// <summary>Файл может лежать и посреди чужого потока.</summary>
    [Fact]
    public void Recording_may_start_in_the_middle_of_a_stream()
    {
        var stream = new MemoryStream([1, 2, 3, .. Data("usual")]) { Position = 3 };
        var reader = new OggOpusReader(stream);
        var whole = ReadAll(reader);
        reader.Seek(TimeSpan.Zero);
        Assert.Equal(whole, ReadAll(reader));
    }

    [Fact]
    public void Volume_from_the_header_is_used()
    {
        double Volume(byte[] data) => OggOpusDecoder.Decode(data, null, Token).Samples.Skip(4800).Take(38400).Average(s => Math.Abs((double)s));
        var quiet = WithHead("usual", head => BinaryPrimitives.WriteInt16LittleEndian(head.AsSpan(28 + 16), -6 * 256));
        Assert.Equal(Math.Pow(10, -6 / 20.0), Volume(quiet) / Volume(Data("usual")), 0.01);
        // Перемотка громкость не сбрасывает.
        var reader = new OggOpusReader(new MemoryStream(quiet));
        reader.Seek(TimeSpan.Zero);
        Assert.Equal(OggOpusDecoder.Decode(quiet, null, Token).Samples, ReadAll(reader));
    }

    [Fact]
    public void Too_long_recording_is_refused_before_it_takes_memory()
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(MediaError.TooLarge, ErrorOf(Data("stereo"), new OggOpusOptions { MaxDuration = TimeSpan.FromSeconds(2.99) }));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 400_000); // сам звук занял бы 576 КБ
        Assert.Equal(3, OggOpusDecoder.Decode(Data("stereo"), new OggOpusOptions { MaxDuration = TimeSpan.FromSeconds(3) }, Token).Duration.TotalSeconds);
        // Восемь часов тишины в маленьком файле: столько не поместится ни в какой массив, даже если предела нет.
        var pages = Pages(Data("usual"));
        var silence = new byte[27 + 250 + 250 * 2];
        pages[2].AsSpan(0, 27).CopyTo(silence);
        silence[5] = 0;
        silence[26] = 250;
        silence.AsSpan(27, 250).Fill(2);
        for (var i = 0; i < 250; i++)
            (silence[277 + i * 2], silence[278 + i * 2]) = (0x1B, 0x02); // два кадра по 60 мс, оба пустые
        var endless = Join([pages[0], pages[1], .. Enumerable.Repeat(silence, 8 * 3600 / 30)]);
        Assert.InRange(endless.Length, 0, 800_000);
        Assert.Equal(MediaError.TooLarge, ErrorOf(endless, new OggOpusOptions { MaxDuration = TimeSpan.MaxValue }));
        // Читать по частям можно запись любой длины.
        Assert.Equal(288000, ReadAll(new OggOpusReader(new MemoryStream(Data("stereo")), new OggOpusOptions { MaxDuration = TimeSpan.Zero })).Length);
    }

    [Fact]
    public void Error_tells_the_reason()
    {
        Assert.Equal(MediaError.WrongFormat, ErrorOf([]));
        Assert.Equal(MediaError.WrongFormat, ErrorOf([1, 2, 3]));
        Assert.Equal(MediaError.WrongFormat, ErrorOf(new byte[1000]));
        Assert.Equal(MediaError.WrongFormat, ErrorOf(WithHead("usual", head => head[28] = (byte)'X'))); // Ogg, но не Opus
        Assert.Equal(MediaError.Unsupported, ErrorOf(WithHead("usual", head => head[28 + 8] = 0x10))); // следующая версия формата
        Assert.Equal(MediaError.Unsupported, ErrorOf(WithHead("usual", head => head[28 + 18] = 1))); // объёмный звук
        Assert.Equal(MediaError.Corrupt, ErrorOf(WithHead("usual", head => head[28 + 9] = 0)));
        Assert.Throws<ArgumentNullException>(() => OggOpusDecoder.Decode(null, null, Token));
        Assert.Throws<ArgumentNullException>(() => new OggOpusReader(null));
    }

    /// <summary>Повреждение — ошибка, но по желанию можно послушать то, что уцелело.</summary>
    [Fact]
    public void Damaged_recording_is_an_error_unless_accepted()
    {
        var accept = new OggOpusOptions { AcceptDamaged = true };
        var data = Data("short-packets");
        var cut = data[..(data.Length / 2)];
        Assert.Equal(MediaError.Corrupt, ErrorOf(cut));
        var half = OggOpusDecoder.Decode(cut, accept, Token);
        Assert.InRange(half.Duration.TotalSeconds, 0.8, 2);
        Assert.Equal(300, Loudest(half.Samples, 0.1, 0.6).Tone);

        var spoiled = data.ToArray();
        spoiled[data.Length / 2] ^= 0x55;
        Assert.Equal(MediaError.Corrupt, ErrorOf(spoiled)); // страницу выдаёт контрольная сумма
        Assert.Equal(3, OggOpusDecoder.Decode(spoiled, accept, Token).Duration.TotalSeconds);

        // Пропала страница, на которой пакет начинался: его остаток не играем, остальное — да.
        var pages = Pages(data);
        pages[3][5] |= 1;
        Assert.Equal(MediaError.Corrupt, ErrorOf(Join(pages)));
        Assert.Equal(2.9975, OggOpusDecoder.Decode(Join(pages), accept, Token).Duration.TotalSeconds, 0.0001);

        // Остался один заголовок.
        var head = Join(Pages(data).Take(1));
        Assert.Equal(MediaError.Corrupt, ErrorOf(head));
        Assert.Empty(OggOpusDecoder.Decode(head, accept, Token).Samples);
    }

    /// <summary>В одном файле бывает и другой поток, например с картинкой или видео.</summary>
    [Fact]
    public void Other_streams_in_the_file_are_skipped()
    {
        var pages = Pages(Data("short-packets"));
        var expected = OggOpusDecoder.Decode(Data("short-packets"), null, Token).Samples;
        var mixed = pages.SelectMany(page =>
        {
            var other = page.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(other.AsSpan(14), 12345);
            return new[] { page, other };
        });
        Assert.Equal(expected, OggOpusDecoder.Decode(Join(mixed), null, Token).Samples);
        // Вторая запись, приставленная к первой, не читается.
        Assert.Equal(expected, OggOpusDecoder.Decode([.. Data("short-packets"), .. Data("usual")], null, Token).Samples);
    }

    /// <summary>Пакет может тянуться через весь файл: копить его в памяти незачем.</summary>
    [Fact]
    public void Endless_packet_does_not_take_memory()
    {
        var pages = Pages(Data("usual")).Take(2).ToList();
        var endless = new byte[27 + 255 + 255 * 255];
        "OggS"u8.CopyTo(endless);
        pages[0].AsSpan(14, 4).CopyTo(endless.AsSpan(14));
        endless.AsSpan(6, 8).Fill(255);
        endless[26] = 255;
        endless.AsSpan(27, 255).Fill(255);
        for (var i = 0; i < 200; i++)
        {
            pages.Add(endless.ToArray());
            pages[^1][5] = (byte)(i == 0 ? 0 : 1);
        }
        var data = Join(pages); // 13 МБ
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(MediaError.Corrupt, ErrorOf(data));
        Assert.Empty(OggOpusDecoder.Decode(data, new OggOpusOptions { AcceptDamaged = true }, Token).Samples);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 2 << 20);
    }

    [Fact]
    public async Task Decoding_can_be_cancelled()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OggOpusDecoder.DecodeAsync(Data("usual"), null, new CancellationToken(true)));
        // И посреди работы: десять минут звука раскодируются намного дольше.
        var pages = Pages(Data("usual"));
        var sound = pages.Skip(2).Select(page => page.ToArray()).ToList();
        sound.ForEach(page => page[5] = 0); // метка последней страницы
        var data = Join([.. pages.Take(2), .. Enumerable.Repeat(sound, 200).SelectMany(p => p)]);
        using var stop = new CancellationTokenSource(200);
        Assert.Throws<OperationCanceledException>(() => OggOpusDecoder.Decode(data, new OggOpusOptions { MaxDuration = TimeSpan.FromHours(1) }, stop.Token));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Broken_recording_is_harmless(bool acceptDamaged)
    {
        var random = new Random(3);
        var options = new OggOpusOptions { AcceptDamaged = acceptDamaged };
        for (var i = 0; i < 60; i++)
        {
            var data = Data(i % 2 == 0 ? "stereo" : "long-packets");
            if (i % 3 == 0)
                data = data[..random.Next(data.Length)];
            else
                for (var n = random.Next(1, 20); n > 0; n--)
                    data[random.Next(data.Length)] = (byte)random.Next(256);
            if (i % 3 == 2)
                try
                {
                    data = Join(Pages(data)); // контрольные суммы верны, испорчены сами пакеты
                }
                catch (ArgumentOutOfRangeException)
                {
                    // Испортились длины страниц: такой файл проверяется как есть.
                }
            try
            {
                OggOpusDecoder.Decode(data, options, Token);
            }
            catch (MediaFormatException)
            {
                // Так и должно быть.
            }
        }
    }
}
