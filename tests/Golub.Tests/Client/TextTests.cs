using System.Reflection;
using System.Text.RegularExpressions;
using Golub.Client;
using Golub.MTProto;
using Golub.Screens;
using Golub.TL.Api;

namespace Golub.Tests;

public class TextTests
{
    static string Show(string text, params MessageEntityBase[] entities) => string.Join("|", TextPart.Split(text, entities).Select(p =>
        p.Text + (p.Style == TextStyle.None ? "" : $"<{p.Style}>") + (p.Link == null ? "" : $"→{p.Link}") + (p.Username == null ? "" : $"→@{p.Username}{(p.MessageId == 0 ? "" : "/" + p.MessageId)}")
        + (p.Person.IsEmpty ? "" : $"→{p.Person.Id}") + (p.Invite == null ? "" : $"→приглашение {p.Invite}")));

    [Fact]
    public void Text_is_split_by_its_formatting()
    {
        Assert.Equal("", Show(""));
        Assert.Equal("просто", Show("просто"));
        Assert.Equal("а|б<Bold>|в", Show("абв", new MessageEntityBold { Offset = 1, Length = 1 }));
        Assert.Equal("а<Bold>|б<Bold, Italic>|в<Italic>", Show("абв", new MessageEntityBold { Offset = 0, Length = 2 }, new MessageEntityItalic { Offset = 1, Length = 2 }));
        Assert.Equal("к<Code>|ч<Underline>", Show("кч", new MessageEntityPre { Offset = 0, Length = 1, Language = "" }, new MessageEntityUnderline { Offset = 1, Length = 1 }));
        // Разметка за краем текста и с переполнением не должна ничего сломать.
        Assert.Equal("аб", Show("аб", new MessageEntityBold { Offset = 5, Length = 3 }, new MessageEntityBold { Offset = 1, Length = int.MaxValue }, new MessageEntityBold { Offset = -1, Length = 1 }));
        Assert.Equal("а|б<Bold>", Show("аб", new MessageEntityBold { Offset = 1, Length = 100 }));
    }

    [Fact]
    public void Links_lead_where_they_should()
    {
        Assert.Equal("ya.ru→http://ya.ru/", Show("ya.ru", new MessageEntityUrl { Offset = 0, Length = 5 }));
        Assert.Equal("a@b.ru→mailto:a@b.ru", Show("a@b.ru", new MessageEntityEmail { Offset = 0, Length = 6 }));
        Assert.Equal("+7 999→tel:+7999", Show("+7 999", new MessageEntityPhone { Offset = 0, Length = 6 }));
        Assert.Equal("@anna→@anna", Show("@anna", new MessageEntityMention { Offset = 0, Length = 5 }));
        Assert.Equal("Анна→7", Show("Анна", new MessageEntityMentionName { Offset = 0, Length = 4, UserId = 7 }));
        // Оформление внутри ссылки не портит адрес.
        Assert.Equal("https://<Bold>→https://ya.ru/|ya.ru→https://ya.ru/", Show("https://ya.ru",
            new MessageEntityUrl { Offset = 0, Length = 13 }, new MessageEntityBold { Offset = 0, Length = 8 }));
        // Чаты и приглашения открываются прямо здесь.
        Assert.Equal("t.me/durov→@durov", Show("t.me/durov", new MessageEntityUrl { Offset = 0, Length = 10 }));
        Assert.Equal("t.me/durov/5→@durov/5", Show("t.me/durov/5", new MessageEntityUrl { Offset = 0, Length = 12 }));
        Assert.Equal("t.me/bot?start=x→@bots", Show("t.me/bot?start=x", new MessageEntityTextUrl { Offset = 0, Length = 16, Url = "https://t.me/bots?start=x" }));
        Assert.Equal("t.me/addstickers/x→http://t.me/addstickers/x", Show("t.me/addstickers/x", new MessageEntityUrl { Offset = 0, Length = 18 }));
        Assert.Equal("t.me/+abcd→приглашение abcd", Show("t.me/+abcd", new MessageEntityUrl { Offset = 0, Length = 10 }));
        // Программы телефона ссылка из сообщения не запустит.
        Assert.Equal("тут", Show("тут", new MessageEntityTextUrl { Offset = 0, Length = 3, Url = "ms-settings:lock" }));
        Assert.Equal("тут", Show("тут", new MessageEntityTextUrl { Offset = 0, Length = 3, Url = "javascript:alert(1)" }));

        var masked = TextPart.Split("bank.ru", [new MessageEntityTextUrl { Offset = 0, Length = 7, Url = "https://evil.example/" }])[0];
        Assert.True(masked.IsMasked);
        Assert.False(TextPart.Split("ya.ru", [new MessageEntityUrl { Offset = 0, Length = 5 }])[0].IsMasked);
    }

    [Theory]
    [InlineData("https://t.me/bots?start=ref_1", "bots", "ref_1", 0)]
    [InlineData("https://t.me/bots?a=1&start=x", "bots", "x", 0)]
    [InlineData("https://t.me/bots?start=", "bots", null, 0)]
    [InlineData("https://t.me/bots?start=a%20b", "bots", null, 0)]
    [InlineData("tg://resolve?domain=bots&start=x", "bots", "x", 0)]
    [InlineData("tg://resolve?domain=durov&post=5", "durov", null, 5)]
    [InlineData("tg://resolve?phone=79990000000", null, null, 0)]
    [InlineData("tg://settings", null, null, 0)]
    public void Links_can_start_bots(string url, string username, string start, int message)
    {
        var part = TextPart.Split("тут", [new MessageEntityTextUrl { Offset = 0, Length = 3, Url = url }])[0];
        Assert.Equal((username, start, message, null, username != null), (part.Username, part.Start, part.MessageId, part.Link, part.IsLink));
    }

    [Theory]
    [InlineData("https://t.me/+AbC_d-1", "AbC_d-1")]
    [InlineData("https://t.me/%2BAbCd/", "AbCd")]
    [InlineData("http://telegram.me/joinchat/AbCd?x=1", "AbCd")]
    [InlineData("tg://join?invite=AbCd", "AbCd")]
    [InlineData("tg://join?a=1&invite=AbCd&b=2", "AbCd")]
    [InlineData("https://t.me/+79990000000", null)] // номер телефона, а не приглашение
    [InlineData("https://t.me/+", null)]
    [InlineData("https://t.me/+AbCd/5", null)]
    [InlineData("https://t.me/joinchat", null)]
    [InlineData("https://t.me/+Аб", null)]
    [InlineData("https://t.me/+a%20b", null)]
    [InlineData("https://example.com/+AbCd", null)]
    [InlineData("https://t.me.example.com/+AbCd", null)]
    [InlineData("tg://join", null)]
    [InlineData("tg://resolve?domain=x&invite=AbCd", null)]
    [InlineData("ms-settings://join?invite=AbCd", null)]
    public void Invites_are_recognized(string url, string code)
    {
        var part = TextPart.Split("тут", [new MessageEntityTextUrl { Offset = 0, Length = 3, Url = url }])[0];
        Assert.Equal(code, part.Invite);
        if (code != null)
            Assert.True(part.IsLink && part.Link == null && part.Username == null);
        else if (!url.StartsWith("http"))
            Assert.False(part.IsLink); // чужая ссылка не запустит программу телефона
    }

    [Theory]
    [InlineData(1, "1 участник")]
    [InlineData(3, "3 участника")]
    [InlineData(5, "5 участников")]
    [InlineData(11, "11 участников")]
    [InlineData(21, "21 участник")]
    [InlineData(112, "112 участников")]
    [InlineData(0, "0 участников")]
    public void Numbers_agree_with_nouns(int count, string expected) => Assert.Equal(expected, Texts.Members(count, false));

    [Fact]
    public void Days_and_sizes_are_readable()
    {
        var now = new DateTime(2026, 3, 10, 12, 0, 0, DateTimeKind.Local);
        int At(int year, int month, int day) => (int)new DateTimeOffset(new DateTime(year, month, day, 9, 5, 0, DateTimeKind.Local)).ToUnixTimeSeconds();
        Assert.Equal(["сегодня", "вчера", "1 марта", "31 декабря 2025"], new[] { At(2026, 3, 10), At(2026, 3, 9), At(2026, 3, 1), At(2025, 12, 31) }.Select(d => Texts.Day(d, now)));
        Assert.Equal(["09:05", "09.03", "31.12.25", ""], new[] { At(2026, 3, 10), At(2026, 3, 9), At(2025, 12, 31), 0 }.Select(d => Texts.Moment(d, now)));
        Assert.Equal("был(а) сегодня в 09:05", Texts.LastSeen(At(2026, 3, 10), now));
        Assert.Equal("1:05", Texts.Length(64.6));
        Assert.Equal(["512 Б", "1,5 КБ", "2 МБ"], new long[] { 512, 1536, 2 << 20 }.Select(size => Texts.FileSize(size).Replace('.', ',')));
    }
}

[Collection(nameof(LanguageCollection))]
public class EnglishTests : IDisposable
{
    public EnglishTests() => Texts.IsRussian = false;

    [Fact]
    public void Every_text_is_translated()
    {
        const BindingFlags all = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        List<string> texts = [.. typeof(Texts).GetProperties(all).Where(p => p.PropertyType == typeof(string)).Select(p => (string)p.GetValue(null))];
        texts.AddRange(Enum.GetValues<CodeKind>().Select(kind => Texts.Describe(new CodeStep(kind, 5, "x", null, 0))));
        texts.AddRange(Enum.GetValues<CodeKind>().Select(kind => Texts.Resend(kind)));
        foreach (var error in Regex.Matches(File.ReadAllText(SourceOf("Texts.cs")), "case \"([A-Z_]+)\"").Select(m => m.Groups[1].Value))
            texts.Add(Texts.Explain(new RpcException(400, error)));
        texts.Add(Texts.Explain(new RpcException(400, "OTHER")));
        texts.AddRange([Texts.Members(1, true), Texts.Members(2, false), Texts.LastSeen(1, DateTime.Now), Texts.Day(1, DateTime.Now), Texts.FileSize(5000), Texts.Title(null), Texts.Title("")]);
        texts.AddRange(Enum.GetValues<SpeedTestKind>().Select(Texts.Name));
        texts.AddRange([Texts.LastCheck(0, null, DateTime.Now), Texts.LastCheck(1, null, DateTime.Now), Texts.LastCheck(1, "", DateTime.Now), Texts.LastCheck(1, "error", DateTime.Now)]);
        Assert.True(texts.Count > 60);
        Assert.All(texts, text => Assert.DoesNotMatch("[А-Яа-яЁё]", text ?? ""));
        Assert.Equal("2,000 members", Texts.Members(2000, false));
    }

    static string SourceOf(string name)
    {
        var folder = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(folder, "src")))
            folder = Path.GetDirectoryName(folder);
        return Path.Combine(folder, "src", "Golub.Screens", name);
    }

    public void Dispose()
    {
        Texts.IsRussian = true;
        GC.SuppressFinalize(this);
    }
}
