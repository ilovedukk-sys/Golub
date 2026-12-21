using Golub.TL;
using Golub.TL.Api;
using Golub.TLGen;

namespace Golub.Tests;

/// <summary>Повреждённые данные должны давать TLException, а не падение, зависание или нехватку памяти.</summary>
public class MalformedInputTests
{
    static readonly Plan Plan = Repository.Generator.Api;

    static readonly string[] Types =
        ["messages.Messages", "messages.Dialogs", "updates.Difference", "Updates", "Config", "users.UserFull"];

    [Fact]
    public void Truncated_data_is_detected_at_every_length()
    {
        var random = new RandomObjects(Plan, 3);
        foreach (var c in Types.SelectMany(t => Plan.Selection.Types[t]))
        {
            var data = random.Create(c, Optional.All);
            for (var length = 0; length < data.Length; length += length < 512 ? 1 : 37)
                Assert.Throws<TLException>(() => Repository.Read(Plan, c, new TLReader(data, 0, length)));
        }
    }

    [Fact]
    public void Corrupted_data_never_breaks_the_reader()
    {
        var random = new Random(4);
        var objects = new RandomObjects(Plan, 5);
        var rejected = 0;
        foreach (var c in Types.SelectMany(t => Plan.Selection.Types[t]))
        {
            for (var sample = 0; sample < 20; sample++)
            {
                var original = objects.Create(c);
                for (var attempt = 0; attempt < 50; attempt++)
                {
                    var data = (byte[])original.Clone();
                    for (var n = random.Next(1, 4); n > 0; n--)
                        data[random.Next(data.Length)] = (byte)random.Next(256);
                    try
                    {
                        Repository.Read(Plan, c, new TLReader(data));
                    }
                    catch (TLException)
                    {
                        rejected++;
                    }
                }
            }
        }
        Assert.True(rejected > 1000, $"Отклонено всего {rejected}");
    }

    [Theory]
    [InlineData("15C4B51C" + "FFFFFFFF")] // отрицательная длина
    [InlineData("15C4B51C" + "FFFFFF7F")] // 2 147 483 647 элементов
    [InlineData("15C4B51C" + "02000000" + "01000000")] // элементов меньше, чем обещано
    [InlineData("00000000" + "00000000")] // не вектор
    public void Bad_vector_is_rejected_before_allocation(string hex) =>
        Assert.Throws<TLException>(() => new TLReader(Convert.FromHexString(hex)).ReadVector(TLReader.ReadInt32));

    [Theory]
    [InlineData("FEFFFFFF")] // обещано 16 МБ
    [InlineData("FF000000" + "00000000")] // форма для строк длиннее 16 МБ
    [InlineData("05616263")]
    [InlineData("0161")] // нет заполнения
    public void Bad_string_is_rejected(string hex) =>
        Assert.Throws<TLException>(() => new TLReader(Convert.FromHexString(hex)).ReadBytes());

    /// <summary>jsonArray внутри jsonArray и так далее: без ограничения переполнился бы стек.</summary>
    [Fact]
    public void Deep_nesting_is_limited()
    {
        var w = new TLWriter();
        for (var i = 0; i < 100_000; i++)
        {
            w.WriteUInt32(JsonArray.TLId);
            w.WriteUInt32(TLWriter.VectorId);
            w.WriteInt32(1);
        }
        w.WriteUInt32(JsonNull.TLId);
        var error = Assert.Throws<TLException>(() => JSONValueBase.Read(new TLReader(w.ToArray())));
        Assert.Contains("вложенность", error.Message);
    }

    /// <summary>То же для пропуска по таблице: textBold внутри textBold.</summary>
    [Fact]
    public void Deep_nesting_is_limited_in_skipped_objects()
    {
        var w = new TLWriter();
        for (var i = 0; i < 100_000; i++)
            w.WriteUInt32(Plan.Schema.Constructors["textBold"].Id);
        w.WriteUInt32(Plan.Schema.Constructors["textEmpty"].Id);
        var type = Plan.SkipIndex("RichText");
        Assert.Contains("вложенность", Assert.Throws<TLException>(
            () => new TLReader(w.ToArray()).ReadOpaque(ApiSchema.SkipTable, type)).Message);
    }

    [Fact]
    public void Reader_does_not_leave_its_range()
    {
        var r = new TLReader([1, 0, 0, 0, 2, 0, 0, 0], 0, 4);
        Assert.Equal(1, r.ReadInt32());
        Assert.Throws<TLException>(() => r.ReadInt32());
        Assert.Throws<ArgumentOutOfRangeException>(() => new TLReader(new byte[4], 2, 3));
    }
}
