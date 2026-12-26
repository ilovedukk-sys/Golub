using System.Net;
using Strizh.YouTube;

namespace Strizh.Tests;

/// <summary>Клиент YouTube на поддельном сервере. Вид ответов снят с настоящих в декабре 2026 года.</summary>
public class YouTubeTests
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    const string NewCard = """
        {"richItemRenderer":{"content":{"lockupViewModel":{"contentId":"video000001","contentType":"LOCKUP_CONTENT_TYPE_VIDEO",
        "contentImage":{"thumbnailViewModel":{"overlays":[{"thumbnailBottomOverlayViewModel":{"badges":[{"thumbnailBadgeViewModel":{"text":"28:01"}}]}},{}]}},
        "metadata":{"lockupMetadataViewModel":{"title":{"content":"Название"},"metadata":{"contentMetadataViewModel":{"metadataRows":[
        {"metadataParts":[{"text":{"content":"Канал","commandRuns":[{"onTap":{"innertubeCommand":{"browseEndpoint":{"browseId":"UC1"}}}}]}}]},
        {"metadataParts":[{"text":{"content":"3 млн просмотров"}},{"text":{"content":"1 месяц назад"}}]}]}}}}}}}}
        """;

    const string OldCard = """
        {"videoRenderer":{"videoId":"video000002","title":{"runs":[{"text":"Старая "},{"text":"карточка"}]},"lengthText":{"simpleText":"11:28"},
        "ownerText":{"runs":[{"text":"Автор","navigationEndpoint":{"browseEndpoint":{"browseId":"UC2"}}}]},"publishedTimeText":{"simpleText":"вчера"},
        "shortViewCountText":{"simpleText":"5 просмотров"}}}
        """;

    const string Next = """{"continuationItemRenderer":{"continuationEndpoint":{"continuationCommand":{"token":"NEXT"}}}}""";

    static YouTubeClient Create(FakeServer server, YouTubeSession? session = null) => new(new HttpClient(server), session ?? new YouTubeSession(), "ru", "RU");

    [Fact]
    public async Task Home_skips_everything_except_videos()
    {
        var playlist = NewCard.Replace("video000001", "PL1").Replace("CONTENT_TYPE_VIDEO", "CONTENT_TYPE_PLAYLIST");
        var server = new FakeServer((_, _) => FakeServer.Text("""{"responseContext":{"visitorData":"VISITOR"},"contents":{"twoColumnBrowseResultsRenderer":{"tabs":[{"tabRenderer":{"content":{"richGridRenderer":{"contents":["""
            + string.Join(",", NewCard, """{"richItemRenderer":{"content":{}}}""", """{"richSectionRenderer":{}}""", playlist, NewCard, Next) + "]}}}}]}}}"));
        var client = Create(server);
        var feed = await client.GetHomeAsync(null, Token);
        var video = Assert.Single(feed.Items); // повтор той же карточки тоже лишний
        Assert.Equal(("video000001", "Название", "Канал", "UC1", "28:01", "3 млн просмотров · 1 месяц назад"),
            (video.Id, video.Title, video.Author, video.ChannelId, video.Length, video.Details));
        Assert.Equal("NEXT", feed.Next);
        Assert.Equal("VISITOR", client.Session.Visitor);

        await client.GetHomeAsync("NEXT", Token);
        var (request, body) = server.Requests[1];
        Assert.Equal("NEXT", Json.Parse(body)["continuation"].Text);
        Assert.Equal("VISITOR", Json.Parse(body)["context"]["client"]["visitorData"].Text);
        Assert.Equal("VISITOR", request.Headers.GetValues("X-Goog-Visitor-Id").Single());
        Assert.Contains("lockupViewModel", request.Headers.GetValues("X-Goog-FieldMask").Single());
    }

    [Fact]
    public async Task Continuation_of_home_is_read()
    {
        var client = Create(new FakeServer((_, _) => FakeServer.Text($$$"""{"onResponseReceivedActions":[{"appendContinuationItemsAction":{"continuationItems":[{{{NewCard}}},{{{Next}}}]}}]}""")));
        var feed = await client.GetHomeAsync("NEXT", Token);
        Assert.Single(feed.Items);
        Assert.Equal("NEXT", feed.Next);
    }

    [Fact]
    public async Task Search_reads_old_cards()
    {
        var client = Create(new FakeServer((_, _) => FakeServer.Text(
            """{"contents":{"twoColumnSearchResultsRenderer":{"primaryContents":{"sectionListRenderer":{"contents":[{"itemSectionRenderer":{"contents":["""
            + OldCard + ",{}]}}," + Next + "]}}}}}")));
        var feed = await client.SearchAsync("запрос", null, Token);
        var video = Assert.Single(feed.Items);
        Assert.Equal(("video000002", "Старая карточка", "Автор", "UC2", "11:28", "5 просмотров · вчера"),
            (video.Id, video.Title, video.Author, video.ChannelId, video.Length, video.Details));
        Assert.Equal("NEXT", feed.Next);
    }

    [Theory]
    [InlineData("""{"unexpected":[]}""")]
    [InlineData("""{"contents":"строка"}""")]
    [InlineData("""{"contents":{"twoColumnBrowseResultsRenderer":{"tabs":{"tabRenderer":[]}}}}""")]
    public async Task Unknown_answers_give_an_empty_feed(string answer) =>
        Assert.Empty((await Create(new FakeServer((_, _) => FakeServer.Text(answer))).GetHomeAsync(null, Token)).Items);

    [Fact]
    public async Task Html_instead_of_json_is_a_network_error() =>
        await Assert.ThrowsAsync<HttpRequestException>(() => Create(new FakeServer((_, _) => FakeServer.Text("<html>"))).GetHomeAsync(null, Token));

    #region Видео

    static string Player(string client, string status = "OK") => status != "OK" ? $$$"""{"playabilityStatus":{"status":"{{{status}}}","reason":"Причина {{{client}}}"}}""" : $$$"""
        {"playabilityStatus":{"status":"OK"},"videoDetails":{"title":"Видео","author":"Автор","lengthSeconds":"100"},
        "playbackTracking":{"videostatsPlaybackUrl":{"baseUrl":"https://s.youtube.com/play?a=1"},"videostatsWatchtimeUrl":{"baseUrl":"https://s.youtube.com/watch?a=1"}},
        "streamingData":{"adaptiveFormats":[
        {"itag":298,"url":"https://{{{client}}}/298","mimeType":"video/mp4; codecs=\"avc1.4D4020\"","width":1280,"height":720,"fps":60,"bitrate":3,"contentLength":"30","lastModified":"7","indexRange":{"start":"5","end":"9"}},
        {"itag":135,"url":"https://{{{client}}}/135","mimeType":"video/mp4; codecs=\"avc1.4D401F\"","width":854,"height":480,"fps":30,"bitrate":2,"contentLength":"20","lastModified":"7","indexRange":{"start":"5","end":"9"}},
        {"itag":134,"url":"https://{{{client}}}/134","mimeType":"video/mp4; codecs=\"avc1.4D401E\"","width":640,"height":360,"fps":30,"bitrate":1,"contentLength":"10","lastModified":"7","indexRange":{"start":"5","end":"9"}},
        {"itag":243,"url":"https://{{{client}}}/243","mimeType":"video/webm; codecs=\"vp9\"","width":640,"height":360,"bitrate":1,"contentLength":"10","indexRange":{"start":"5","end":"9"}},
        {"itag":139,"url":"https://{{{client}}}/139","mimeType":"audio/mp4; codecs=\"mp4a.40.5\"","bitrate":9,"contentLength":"10","indexRange":{"start":"5","end":"9"}},
        {"itag":140,"url":"https://{{{client}}}/dub","mimeType":"audio/mp4; codecs=\"mp4a.40.2\"","bitrate":9,"contentLength":"10","lastModified":"8","indexRange":{"start":"5","end":"9"},"audioTrack":{"audioIsDefault":false}},
        {"itag":140,"url":"https://{{{client}}}/drc","mimeType":"audio/mp4; codecs=\"mp4a.40.2\"","bitrate":9,"contentLength":"10","lastModified":"9","indexRange":{"start":"5","end":"9"},"isDrc":true},
        {"itag":140,"url":"https://{{{client}}}/140","mimeType":"audio/mp4; codecs=\"mp4a.40.2\"","bitrate":5,"contentLength":"10","lastModified":"7","indexRange":{"start":"5","end":"9"},"audioTrack":{"audioIsDefault":true}},
        {"itag":137,"mimeType":"video/mp4; codecs=\"avc1.640028\"","width":1920,"height":1080,"contentLength":"40","indexRange":{"start":"5","end":"9"}}]}}
        """;

    /// <param name="status">Что ответить этому клиенту в этом сеансе.</param>
    static FakeServer Players(Func<string, string, string> status)
    {
        var visitors = 0;
        return new FakeServer((request, body) =>
        {
            if (request.Method == HttpMethod.Get)
                return FakeServer.Text(""); // сообщение о просмотре
            if (request.RequestUri!.AbsolutePath.EndsWith("visitor_id"))
                return FakeServer.Text($$$"""{"responseContext":{"visitorData":"V{{{++visitors}}}"}}""");
            var client = Json.Parse(body)["context"]["client"];
            return FakeServer.Text(Player(client["clientName"].Text.ToLowerInvariant(), status(client["clientName"].Text, client["visitorData"].Text)));
        });
    }

    [Fact]
    public async Task Suitable_tracks_are_chosen()
    {
        var video = await Create(Players((_, _) => "OK")).OpenAsync("id", null, Token);
        Assert.Equal((298, 135, 135, 134, 134), (video.FindVideo(1080).Itag, video.FindVideo(719).Itag, video.FindVideo(480).Itag, video.FindVideo(360).Itag, video.FindVideo(100).Itag));
        Assert.Equal("https://visionos/140", video.FindAudio().Url); // не дубляж, не выровненная громкость и не HE-AAC
        Assert.Equal((TimeSpan.FromSeconds(100), 10, "Автор"), (video.Length, video.FindVideo(360).HeaderSize, video.Author));
    }

    [Fact]
    public async Task Next_client_is_tried_after_a_refusal()
    {
        var server = Players((client, _) => client == "VISIONOS" ? "UNPLAYABLE" : "OK");
        Assert.Equal("IOS_PRODUCER", (await Create(server).OpenAsync("id", null, Token)).Client);
        Assert.Equal(3, server.Requests.Count); // посетитель и два клиента
    }

    [Fact]
    public async Task New_visitor_is_tried_when_all_clients_are_refused()
    {
        var client = Create(Players((_, visitor) => visitor == "V1" ? "LOGIN_REQUIRED" : "OK"));
        Assert.NotEmpty((await client.OpenAsync("id", null, Token)).Formats);
        Assert.Equal("V1", client.Session.Visitor); // а сеанс с лентой остаётся прежним
    }

    [Fact]
    public async Task Reason_is_shown_when_nothing_works()
    {
        var error = await Assert.ThrowsAsync<YouTubeException>(() => Create(Players((_, _) => "ERROR")).OpenAsync("id", null, Token));
        Assert.StartsWith("Причина", error.Message);
    }

    /// <summary>После отказа ссылки и следующие видео начинаются с другого клиента.</summary>
    [Fact]
    public async Task Refused_client_waits_until_the_other_is_refused()
    {
        var client = Create(Players((_, _) => "OK"));
        Assert.Equal("VISIONOS", (await client.OpenAsync("1", null, Token)).Client);
        Assert.Equal("IOS_PRODUCER", (await client.OpenAsync("1", "VISIONOS", Token)).Client);
        Assert.Equal("IOS_PRODUCER", (await client.OpenAsync("2", null, Token)).Client);
        Assert.Equal("VISIONOS", (await client.OpenAsync("2", "IOS_PRODUCER", Token)).Client);
    }

    #endregion

    #region Сеанс и просмотры

    [Fact]
    public async Task Session_survives_a_restart()
    {
        var changes = 0;
        var session = new YouTubeSession();
        session.Changed += () => changes++;
        var server = new FakeServer((_, _) =>
        {
            var response = FakeServer.Text("""{"responseContext":{"visitorData":"VISITOR=="}}""");
            response.Headers.TryAddWithoutValidation("Set-Cookie", "YSC=abc; Domain=.youtube.com; Path=/; Secure; HttpOnly");
            response.Headers.TryAddWithoutValidation("Set-Cookie", "VISITOR_INFO1_LIVE=x=y; Expires=Thu, 24 Jun 2027 00:00:00 GMT");
            return response;
        });
        await Create(server, session).GetHomeAsync(null, Token);
        Assert.Equal(2, changes);

        var restored = YouTubeSession.Load(session.Save());
        await Create(server, restored).GetHomeAsync(null, Token);
        Assert.Equal("VISITOR==", restored.Visitor);
        Assert.Equal("YSC=abc; VISITOR_INFO1_LIVE=x=y", server.Requests[1].Request.Headers.GetValues("Cookie").Single());
        Assert.Null(YouTubeSession.Load("испорчено").Visitor);
        Assert.Null(YouTubeSession.Load(null).Visitor);
    }

    [Fact]
    public async Task Only_watched_parts_are_reported()
    {
        var server = Players((_, _) => "OK");
        var client = Create(server);
        var reporter = new WatchReporter(client, await client.OpenAsync("id", null, Token));
        server.Requests.Clear();
        for (var second = 0; second <= 40; second++)
            reporter.Show(TimeSpan.FromSeconds(second));
        reporter.Show(TimeSpan.FromSeconds(80)); // перемотка вперёд
        reporter.Show(TimeSpan.FromSeconds(81));
        reporter.Show(TimeSpan.FromSeconds(10)); // и назад
        reporter.Show(TimeSpan.FromSeconds(12));
        await reporter.FinishAsync();

        var queries = server.Requests.Select(r => r.Request.RequestUri!).ToList();
        Assert.Equal("/play", queries[0].AbsolutePath);
        Assert.All(queries.Skip(1), query => Assert.Equal("/watch", query.AbsolutePath));
        Assert.Equal(new[] { "0-30", "30-40", "80-81", "10-12" }, queries.Skip(1).Select(query =>
        {
            var fields = System.Web.HttpUtility.ParseQueryString(query.Query);
            Assert.Equal("1", fields["a"]);
            Assert.Equal(16, fields["cpn"]!.Length);
            return fields["st"] + "-" + fields["et"];
        }));
        Assert.Contains("final=1", queries[^1].Query);
        Assert.Equal(5, reporter.Sent);
    }

    [Fact]
    public async Task Lost_reports_do_not_disturb()
    {
        var client = Create(new FakeServer((_, _) => new(HttpStatusCode.InternalServerError)));
        var reporter = new WatchReporter(client, new Video { PlaybackUrl = "https://s.youtube.com/play", WatchtimeUrl = "https://s.youtube.com/watch" });
        reporter.Show(TimeSpan.Zero);
        reporter.Show(TimeSpan.FromSeconds(1));
        await reporter.FinishAsync();
        Assert.Equal(0, reporter.Sent);
    }

    #endregion
}
