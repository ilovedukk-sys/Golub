using System.Net;
using Strizh.Google;

namespace Strizh.Tests;

/// <summary>Вход по коду. Ответы — из документации Google.</summary>
public class GoogleTests
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly List<TimeSpan> _delays = [];

    GoogleAccount Create(FakeServer server, string? refresh = null) => new(new HttpClient(server), "ID", "SECRET", refresh, (time, _) =>
    {
        _delays.Add(time);
        return Task.CompletedTask;
    });

    static HttpResponseMessage Code() => FakeServer.Text("""{"device_code":"DEVICE","user_code":"GQVQ-JKEC","verification_url":"https://www.google.com/device","expires_in":1800,"interval":5}""");

    static HttpResponseMessage Error(string error, HttpStatusCode status = HttpStatusCode.BadRequest) => FakeServer.Text($$"""{"error":"{{error}}"}""", status);

    static HttpResponseMessage Access(string token = "ACCESS") => FakeServer.Text($$"""{"access_token":"{{token}}","expires_in":3599,"token_type":"Bearer"}""");

    [Fact]
    public async Task Sign_in_waits_for_the_code()
    {
        var answers = new Queue<HttpResponseMessage>([Code(), Error("authorization_pending", (HttpStatusCode)428), Error("slow_down", HttpStatusCode.Forbidden),
            Error("authorization_pending", (HttpStatusCode)428), FakeServer.Text("""{"access_token":"ACCESS","expires_in":3599,"refresh_token":"REFRESH"}""")]);
        var server = new FakeServer((_, _) => answers.Dequeue());
        var account = Create(server);
        var code = await account.StartAsync(Token);
        Assert.Equal(("GQVQ-JKEC", "https://www.google.com/device", TimeSpan.FromMinutes(30)), (code.UserCode, code.Address, code.Lifetime));
        Assert.False(account.IsSignedIn);
        await account.FinishAsync(code, Token);
        Assert.Equal("REFRESH", account.RefreshToken);
        Assert.Equal(new[] { 5.0, 5, 10, 10 }, _delays.Select(d => d.TotalSeconds)); // просьбу спрашивать реже надо выполнять
        Assert.Contains("scope=https%3A%2F%2Fwww.googleapis.com%2Fauth%2Fyoutube", server.Requests[0].Body);
        Assert.Contains("grant_type=urn%3Aietf%3Aparams%3Aoauth%3Agrant-type%3Adevice_code", server.Requests[1].Body);
    }

    [Theory]
    [InlineData("access_denied")]
    [InlineData("expired_token")]
    public async Task Refusal_ends_the_sign_in(string reason)
    {
        var answers = new Queue<HttpResponseMessage>([Code(), Error(reason)]);
        var account = Create(new FakeServer((_, _) => answers.Dequeue()));
        var code = await account.StartAsync(Token);
        Assert.Equal(reason, (await Assert.ThrowsAsync<GoogleException>(() => account.FinishAsync(code, Token))).Error);
        Assert.False(account.IsSignedIn);
    }

    [Fact]
    public async Task Lost_network_does_not_end_the_sign_in()
    {
        var step = 0;
        var account = Create(new FakeServer((_, _) => step++ switch
        {
            0 => Code(),
            1 => throw new HttpRequestException("нет сети"),
            2 => FakeServer.Text("<html>", HttpStatusCode.BadGateway),
            _ => FakeServer.Text("""{"access_token":"ACCESS","expires_in":3599,"refresh_token":"REFRESH"}"""),
        }));
        await account.FinishAsync(await account.StartAsync(Token), Token);
        Assert.True(account.IsSignedIn);
    }

    [Fact]
    public async Task Wrong_key_is_explained() =>
        Assert.Contains("TVs and Limited", (await Assert.ThrowsAsync<GoogleException>(() => Create(new FakeServer((_, _) => Error("invalid_client", HttpStatusCode.Unauthorized))).StartAsync(Token))).Message);

    [Fact]
    public async Task Subscriptions_are_read_page_by_page()
    {
        var server = new FakeServer((request, _) => request.Method == HttpMethod.Post ? Access()
            : request.RequestUri!.Query.Contains("pageToken=P2") ? FakeServer.Text("""{"items":[{"snippet":{"title":"Б","resourceId":{"channelId":"UC2"}}}]}""")
            : FakeServer.Text("""{"nextPageToken":"P2","items":[{"snippet":{"title":"А","resourceId":{"channelId":"UC1"},"thumbnails":{"default":{"url":"https://yt3.ggpht.com/1"}}}}]}"""));
        var account = Create(server, "REFRESH");
        var list = await account.GetSubscriptionsAsync(Token);
        Assert.Equal(new[] { ("UC1", "А", "https://yt3.ggpht.com/1"), ("UC2", "Б", null) }, list.Select(s => (s.ChannelId, s.Title, (string?)s.Picture)));
        await account.GetSubscriptionsAsync(Token);
        Assert.Single(server.Requests, r => r.Request.Method == HttpMethod.Post); // доступ берётся один раз на час
        Assert.Equal("Bearer ACCESS", server.Requests[1].Request.Headers.GetValues("Authorization").Single());
    }

    [Fact]
    public async Task Revoked_access_signs_out()
    {
        var account = Create(new FakeServer((_, _) => Error("invalid_grant")), "REFRESH");
        await Assert.ThrowsAsync<GoogleException>(() => account.GetSubscriptionsAsync(Token));
        Assert.False(account.IsSignedIn);
    }

    [Fact]
    public async Task Exhausted_quota_is_explained_and_keeps_the_sign_in()
    {
        var account = Create(new FakeServer((request, _) => request.Method == HttpMethod.Post ? Access()
            : FakeServer.Text("""{"error":{"code":403,"message":"The request cannot be completed","errors":[{"reason":"quotaExceeded"}]}}""", HttpStatusCode.Forbidden)), "REFRESH");
        Assert.Contains("лимит", (await Assert.ThrowsAsync<GoogleException>(() => account.GetSubscriptionsAsync(Token))).Message);
        Assert.True(account.IsSignedIn);
    }

    [Fact]
    public async Task Sign_out_works_without_network()
    {
        var account = Create(new FakeServer((_, _) => throw new HttpRequestException("нет сети")), "REFRESH");
        await account.SignOutAsync(Token);
        Assert.False(account.IsSignedIn);
    }
}
