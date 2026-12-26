namespace Strizh.Tests;

public class JsonTests
{
    [Fact]
    public void Values_are_read()
    {
        var json = Json.Parse(""" { "a" : [1, "2", -3.5e2, true, false, null, {}, []], "б": "\u041f\"\\\/\n", "big": "9007199254740993" } """);
        Assert.Equal(new[] { 1L, 2, -350 }, json["a"].Items.Take(3).Select(item => item.Number));
        Assert.True(json["a"][3].IsTrue);
        Assert.False(json["a"][4].IsTrue);
        Assert.False(json["a"][5].Exists);
        Assert.Empty(json["a"][6].Items);
        Assert.Equal("П\"\\/\n", json["б"].Text);
        Assert.Equal("9007199254740993", json["big"].Text);
    }

    /// <summary>Чего нет, то пусто на любой глубине.</summary>
    [Fact]
    public void Missing_values_are_not_errors()
    {
        var json = Json.Parse("""{"a":{"b":1}}""");
        Assert.False(json["x"]["y"][5]["z"].Exists);
        Assert.Null(json["a"]["b"]["c"].Text);
        Assert.Empty(json["a"]["b"].Items);
        Assert.Equal(0, json["a"].Number);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[1,]")]
    [InlineData("{\"a\"}")]
    [InlineData("{\"a\":1,}")]
    [InlineData("\"abc")]
    [InlineData("\"\\x\"")]
    [InlineData("\"\\u12\"")]
    [InlineData("1 2")]
    [InlineData("nul")]
    [InlineData("<html>")]
    public void Wrong_text_is_refused(string text) => Assert.Throws<FormatException>(() => Json.Parse(text));

    [Fact]
    public void Too_deep_text_is_refused() => Assert.Throws<FormatException>(() => Json.Parse(new string('[', 100000)));

    [Fact]
    public void Written_text_is_read_back()
    {
        var text = Json.Write(Json.Map("a", "\"\\\n\u0001ы", "b", Json.Map("c", true, "d", 5), "skipped", null!));
        var json = Json.Parse(text);
        Assert.Equal("\"\\\n\u0001ы", json["a"].Text);
        Assert.True(json["b"]["c"].IsTrue);
        Assert.Equal(5, json["b"]["d"].Number);
        Assert.DoesNotContain("skipped", text);
    }
}
