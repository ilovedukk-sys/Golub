using System.Globalization;
using Strizh.Media;

namespace Strizh.Tests;

/// <summary>Разбор MP4 сверяется с ffprobe: эталоны создаёт tools/strizh/media-fixtures.sh.</summary>
public class Mp4Tests
{
    record Expected(double Time, double? Duration, int Size, int Position, bool IsKey);

    static byte[] File(string name) => System.IO.File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    static List<Expected> Packets(string name) =>
        [.. System.IO.File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)).Where(line => line != "").Select(line =>
        {
            var parts = line.Split(',');
            return new Expected(double.Parse(parts[0], CultureInfo.InvariantCulture), parts[1] == "N/A" ? null : double.Parse(parts[1], CultureInfo.InvariantCulture),
                int.Parse(parts[2]), int.Parse(parts[3]), parts[4].StartsWith('K'));
        })];

    static (Track Track, Segment[] Segments, List<MediaPacket> Packets) Read(byte[] file)
    {
        var track = Mp4.ReadHeader(file[..HeaderSize(file)], out var segments);
        var packets = new List<MediaPacket>();
        foreach (var segment in segments)
            packets.AddRange(Mp4.ReadSegment(track, file[(int)segment.Offset..(int)(segment.Offset + segment.Size)]));
        return (track, segments, packets);
    }

    /// <summary>Начало файла — всё до первого moof.</summary>
    internal static int HeaderSize(byte[] file) => file.AsSpan().IndexOf("moof"u8) - 4;

    [Fact]
    public void Video_matches_ffprobe()
    {
        var file = File("video.mp4");
        var expected = Packets("video.csv");
        var (track, segments, packets) = Read(file);

        Assert.True(track.IsVideo);
        Assert.Equal((128, 72, 77), (track.Width, track.Height, track.Profile));
        Assert.Equal(5, segments.Length);
        Assert.Equal(file.Length, segments[^1].Offset + segments[^1].Size);
        Assert.Equal(expected.Count, packets.Count);
        for (var i = 0; i < packets.Count; i++)
        {
            Assert.Equal(expected[i].Time, packets[i].Time.TotalSeconds, 0.0001);
            Assert.Equal(expected[i].Duration!.Value, packets[i].Duration.TotalSeconds, 0.0001);
            Assert.Equal(expected[i].IsKey, packets[i].IsKey);
            Assert.Equal(AnnexB(track, file.AsSpan(expected[i].Position, expected[i].Size), expected[i].IsKey), packets[i].Data.AsSpan(packets[i].Offset, packets[i].Count).ToArray());
        }
        Assert.Contains(packets.Zip(packets.Skip(1)), pair => pair.Second.Time < pair.First.Time); // B-кадры в эталоне и правда есть
    }

    /// <summary>То же преобразование, написанное для наглядности, а не для скорости.</summary>
    static byte[] AnnexB(Track track, ReadOnlySpan<byte> frame, bool isKey)
    {
        var result = new List<byte>(isKey ? track.Start : []);
        while (frame.Length > 0)
        {
            var size = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(frame);
            result.AddRange([0, 0, 0, 1]);
            result.AddRange(frame.Slice(4, size));
            frame = frame[(4 + size)..];
        }
        return [.. result];
    }

    [Fact]
    public void Audio_matches_ffprobe()
    {
        var file = File("audio.mp4");
        var expected = Packets("audio.csv");
        var (track, _, packets) = Read(file);

        Assert.False(track.IsVideo);
        Assert.Equal((44100, 2), (track.SampleRate, track.Channels));
        Assert.Equal(new byte[] { 0x12, 0x10 }, track.AudioConfig[..2]); // AAC LC, 44,1 кГц, стерео
        Assert.Equal(expected.Count, packets.Count);
        for (var i = 0; i < packets.Count; i++)
        {
            Assert.Equal(expected[i].Time, packets[i].Time.TotalSeconds, 0.0001);
            Assert.Equal(file[expected[i].Position..(expected[i].Position + expected[i].Size)], packets[i].Data[packets[i].Offset..(packets[i].Offset + packets[i].Count)]);
        }
    }

    [Fact]
    public void Adts_header_describes_the_packet()
    {
        var (track, _, packets) = Read(File("audio.mp4"));
        foreach (var packet in packets)
        {
            var data = packet.ToAdts(track);
            Assert.Equal(0xFFF1, data[0] << 8 | data[1]);
            Assert.Equal((1, 4, 2), (data[2] >> 6, data[2] >> 2 & 15, (data[2] & 1) << 2 | data[3] >> 6)); // LC, 44,1 кГц, стерео
            Assert.Equal(data.Length, (data[3] & 3) << 11 | data[4] << 3 | data[5] >> 5);
            Assert.Equal(packet.Data[packet.Offset..(packet.Offset + packet.Count)], data[7..]);
        }
    }

    /// <summary>Что бы ни прислал сервер, приложение не должно закрыться: испорченный файл даёт только FormatException.</summary>
    [Theory]
    [InlineData("video.mp4")]
    [InlineData("audio.mp4")]
    public void Damaged_files_give_only_format_errors(string name)
    {
        var file = File(name);
        var header = HeaderSize(file);
        var random = new Random(1);
        for (var i = 0; i < 20000; i++)
        {
            var copy = file[..Math.Min(file.Length, header + 6000)];
            if (i % 3 == 0)
                copy = copy[..random.Next(copy.Length)];
            for (var j = random.Next(6); j > 0 && copy.Length > 0; j--)
                copy[random.Next(copy.Length)] = random.Next(3) switch { 0 => 0, 1 => 255, _ => (byte)random.Next(256) };
            try
            {
                var track = Mp4.ReadHeader(copy[..Math.Min(copy.Length, header)], out _);
                Mp4.ReadSegment(track, copy[Math.Min(copy.Length, header)..]);
            }
            catch (FormatException)
            {
            }
        }
    }
}
