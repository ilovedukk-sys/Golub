using Golub.Media;
using Golub.Screens;

namespace Golub.Tests;

/// <summary>Запись голосовых. То, что получилось, раскодирует Golub.Media, а её саму сверяют с libopus отдельные тесты.</summary>
public class VoiceWriterTests
{
    static readonly int[] Tones = [300, 800, 1500];

    static short[] ReadAll(OggOpusReader reader)
    {
        var all = new List<short>();
        while (reader.Read() is { } part)
            all.AddRange(part);
        return [.. all];
    }

    /// <summary>Какая из частот звучит сильнее всех и какова её доля в громкости.</summary>
    static (int Tone, double Share) Loudest(short[] samples, int rate, double from, double length)
    {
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

    static byte[] Wave(short[] samples, int rate, int channels = 1)
    {
        var wave = new MemoryStream();
        var w = new BinaryWriter(wave);
        w.Write("RIFF"u8);
        w.Write(0);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)channels);
        w.Write(rate);
        w.Write(rate * 2 * channels);
        w.Write((short)(2 * channels));
        w.Write((short)16);
        w.Write("LIST"u8); // лишняя часть нечётной длины
        w.Write(3);
        w.Write(new byte[4]);
        w.Write("data"u8);
        w.Write(-1); // длина неизвестна: запись прервали
        foreach (var sample in samples)
            for (var i = 0; i < channels; i++)
                w.Write(sample);
        return wave.ToArray();
    }

    static short[] ThreeTones(int rate) =>
        [.. Enumerable.Range(0, rate * 3).Select(i => (short)(12000 * Math.Sin(2 * Math.PI * Tones[i / rate] * i / rate)))];

    [Theory, InlineData(16000, 1), InlineData(48000, 1), InlineData(44100, 2), InlineData(8000, 1)]
    public void Own_recording_can_be_played(int rate, int channels)
    {
        var recording = VoiceWriter.Encode(Wave(ThreeTones(rate), rate, channels), TestContext.Current.CancellationToken);
        Assert.Equal(3, recording.Seconds);
        Assert.InRange(recording.Content.Length, 3000, 20000);
        var samples = ReadAll(new OggOpusReader(new MemoryStream(recording.Content)));
        Assert.InRange(samples.Length / (double)OggOpusReader.Rate, 3, 3.05);
        for (var i = 0; i < 3; i++)
        {
            var (tone, share) = Loudest(samples, OggOpusReader.Rate, i + 0.1, 0.8);
            Assert.Equal(Tones[i], tone);
            Assert.InRange(share, 0.9, 1.01);
        }
        Assert.Equal(100, Waveform.Unpack(recording.Waveform).Length);
    }

    [Fact]
    public void Pages_have_right_checks_and_order()
    {
        var data = VoiceWriter.Encode(Wave(ThreeTones(16000), 16000), TestContext.Current.CancellationToken).Content;
        var types = new List<byte>();
        for (var at = 0; at < data.Length;)
        {
            var parts = data[at + 26];
            var length = 27 + parts + data.Skip(at + 27).Take(parts).Sum(p => p);
            var page = data[at..(at + length)];
            var check = BitConverter.ToUInt32(page, 22);
            Array.Clear(page, 22, 4);
            Assert.Equal(OggWriter.CheckOf(page), check);
            Assert.Equal(types.Count, BitConverter.ToInt32(page, 18));
            types.Add(page[5]);
            at += length;
        }
        Assert.Equal((2, 4), (types[0], types[^1]));
        Assert.All(types[1..^1], type => Assert.Equal(0, type));
    }

    [Fact]
    public void Waveform_follows_the_loudness()
    {
        short[] samples = [.. Enumerable.Range(0, 16000).Select(i => (short)(i % 2 == 0 ? i : -i))];
        var values = Waveform.Unpack(Waveform.Of(samples));
        Assert.Equal(values.Order(), values);
        Assert.Equal((0, 31), (values[0], values[^1]));
        Assert.All(Waveform.Unpack(Waveform.Of(new short[1000])), v => Assert.Equal(0, v));
        byte[] any = [.. Enumerable.Range(0, 100).Select(i => (byte)(i * 7 % 32))];
        Assert.Equal(any, Waveform.Unpack(Waveform.Pack(any)));
        Assert.Equal(63, Waveform.Pack(any).Length);
        Assert.Empty(Waveform.Unpack(null));
    }

    [Fact]
    public void Wrong_recording_is_an_error()
    {
        Assert.Throws<FormatException>(() => VoiceWriter.Encode([1, 2, 3], TestContext.Current.CancellationToken));
        Assert.Throws<FormatException>(() => VoiceWriter.Encode(Wave([], 16000), TestContext.Current.CancellationToken));
    }
}
