using System.Diagnostics;
using Golub.Screens;

namespace Golub.Tests;

/// <summary>Квадратное видео для кружков. Как снимать образцы, написано в tools/round-fixtures.sh.</summary>
public class SquareVideoTests
{
    static byte[] Sample(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", $"camera-{name}.mp4"));

    [Theory]
    [InlineData("usual", 480)]
    [InlineData("headers-first", 480)]
    [InlineData("portrait", 480)]
    [InlineData("repeated-headers", 480)]
    [InlineData("padded", 540)]
    [InlineData("interlaced", 480)]
    [InlineData("square", 320)]
    public void Only_headers_change(string name, int side)
    {
        var file = Sample(name);
        var before = file.ToArray();
        var video = SquareVideo.Create(file);
        Assert.Equal(before, file); // исходная запись не тронута
        Assert.Equal(side, video.Side);
        Assert.InRange(video.Seconds, 0.95, 1.1);
        Assert.InRange(video.Content.Length - file.Length, 0, 16);
        var again = SquareVideo.Create(video.Content); // квадрат обрезать дальше некуда
        Assert.Equal(side, again.Side);
        Assert.Equal(video.Content, again.Content);
    }

    /// <summary>Настоящий проигрыватель видит в новом файле ровно середину каждого кадра и тот же звук.</summary>
    [Theory]
    [InlineData("usual", "480:480:80:0")]
    [InlineData("headers-first", "480:480:80:0")]
    [InlineData("portrait", "480:480:0:80")]
    [InlineData("repeated-headers", "480:480:80:0")]
    [InlineData("padded", "540:540:210:0")]
    [InlineData("interlaced", "480:480:80:0")]
    [InlineData("square", "320:320:0:0")]
    public void Player_sees_the_middle_of_every_frame(string name, string crop)
    {
        var folder = Directory.CreateTempSubdirectory("golub");
        try
        {
            string source = Path.Combine(folder.FullName, "a.mp4"), result = Path.Combine(folder.FullName, "b.mp4");
            File.WriteAllBytes(source, Sample(name));
            File.WriteAllBytes(result, SquareVideo.Create(Sample(name)).Content);
            var expected = Decode($"-i {source} -vf crop={crop}:exact=1 -map 0:v");
            Assert.SkipWhen(expected == null, "Нужен ffmpeg");
            Assert.True(expected.Count(line => line.StartsWith('0')) >= 15);
            Assert.Equal(expected, Decode($"-flags unaligned -i {result} -map 0:v"));
            Assert.Equal(Decode($"-i {source} -map 0:a"), Decode($"-i {result} -map 0:a"));
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Theory]
    [InlineData(0, "null")]
    [InlineData(90, "transpose=clock")]
    [InlineData(180, "hflip,vflip")]
    [InlineData(270, "transpose=cclock")]
    public void Player_turns_the_picture(int rotation, string filter)
    {
        var folder = Directory.CreateTempSubdirectory("golub");
        try
        {
            string source = Path.Combine(folder.FullName, "a.mp4"), result = Path.Combine(folder.FullName, "b.mp4"), twice = Path.Combine(folder.FullName, "c.mp4");
            File.WriteAllBytes(source, Sample("usual"));
            var video = SquareVideo.Create(Sample("usual"), rotation).Content;
            File.WriteAllBytes(result, video);
            File.WriteAllBytes(twice, SquareVideo.Create(video, 90).Content);
            var expected = Decode($"-i {source} -vf crop=480:480:80:0:exact=1,{filter} -map 0:v");
            Assert.SkipWhen(expected == null, "Нужен ffmpeg");
            Assert.Equal(expected, Decode($"-flags unaligned -i {result} -map 0:v"));
            // Уже повёрнутое видео поворачивается дальше, а не заново.
            Assert.Equal(Decode($"-i {source} -vf crop=480:480:80:0:exact=1,{filter},transpose=clock -map 0:v"), Decode($"-flags unaligned -i {twice} -map 0:v"));
        }
        finally
        {
            folder.Delete(true);
        }
    }

    /// <returns>Суммы раскодированных кадров; null — ffmpeg нет.</returns>
    static string[] Decode(string arguments)
    {
        try
        {
            using var ffmpeg = Process.Start(new ProcessStartInfo("ffmpeg", $"-v error -err_detect explode {arguments} -f framemd5 -") { RedirectStandardOutput = true, RedirectStandardError = true });
            var errors = ffmpeg.StandardError.ReadToEndAsync();
            var lines = ffmpeg.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            ffmpeg.WaitForExit();
            Assert.Equal("", errors.Result);
            return [.. lines.Where(line => !line.StartsWith('#'))];
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    [Fact]
    public void Damaged_file_is_an_error_and_not_a_crash()
    {
        var random = new Random(1);
        var whole = Sample("repeated-headers");
        foreach (var length in new[] { 0, 1, 7, 8, 40, 1000, whole.Length / 2, whole.Length - 1 })
            Assert.Throws<FormatException>(() => SquareVideo.Create(whole[..length]));
        foreach (var name in new[] { "usual", "headers-first", "repeated-headers" })
            for (var n = 0; n < 400; n++)
            {
                var file = Sample(name);
                var moov = file.AsSpan().IndexOf("moov"u8);
                for (var i = random.Next(1, 6); i > 0; i--)
                    file[random.Next(moov, Math.Min(file.Length, moov + 3000))] = (byte)random.Next(256);
                try
                {
                    Assert.InRange(SquareVideo.Create(file).Side, 1, 100000);
                }
                catch (FormatException)
                {
                    // Так и нужно: понятная ошибка вместо падения.
                }
            }
    }
}
