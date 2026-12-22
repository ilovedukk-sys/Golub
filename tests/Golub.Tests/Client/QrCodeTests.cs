using System.Globalization;
using System.Numerics;
using Golub.Client;

namespace Golub.Tests;

public class QrCodeTests
{
    static string Modules(QrCode code) => string.Concat(
        from y in Enumerable.Range(0, code.Size) from x in Enumerable.Range(0, code.Size) select code[x, y] ? '1' : '0');

    [Fact]
    public void Codes_match_another_library()
    {
        var lines = Repository.Fixture("python-qr.txt");
        Assert.Equal(90, lines.Length);
        foreach (var fields in lines.Select(l => l.Split(' ')))
        {
            // Первая единица в файле — добавочная: она сохраняет нули в начале.
            var expected = BigInteger.Parse("0" + fields[2], NumberStyles.HexNumber).ToString("b").TrimStart('0')[1..];
            Assert.Equal(expected, Modules(QrCode.Create(fields[1], int.Parse(fields[0]))));
        }
    }

    [Fact]
    public void One_of_the_masks_is_chosen()
    {
        var link = "tg://login?token=" + new string('A', 60);
        Assert.Contains(Modules(QrCode.Create(link)), Enumerable.Range(0, 8).Select(mask => Modules(QrCode.Create(link, mask))));
        Assert.Equal(21, QrCode.Create("").Size);
        Assert.Equal(57, QrCode.Create(new string('я', 106)).Size);
        Assert.Throws<ArgumentException>(() => { QrCode.Create(new string('я', 107)); });
    }
}
