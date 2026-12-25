using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;

namespace Golub.Tls.Tests;

/// <summary>HttpClient поверх TlsHttpHandler. Сервер отвечает ровно теми байтами, какие задал тест, в том числе неправильными.</summary>
public sealed class HttpTests : IDisposable
{
    const string Ok = "HTTP/1.1 200 OK\r\n";

    static readonly Lazy<TestCertificates> Shared = new();

    readonly PcPlatform _platform = new();
    readonly TlsHttpHandler _handler;
    readonly HttpClient _http;

    public HttpTests()
    {
        Core.Require();
        _handler = new(_platform, new() { Roots = Shared.Value.RootPem, IdleTimeout = TimeSpan.FromSeconds(10) });
        _http = new(_handler);
    }

    public void Dispose() => _http.Dispose();

    static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Запрос, как его увидел сервер.</summary>
    sealed record Request(string Line, Dictionary<string, string> Headers, byte[] Body, int Connection)
    {
        public string Path => Line.Split(' ')[1];
        public string Text => Encoding.UTF8.GetString(Body);
    }

    /// <summary>Сервер, который разбирает запросы по одному и отвечает байтами из функции; null — закрыть соединение молча.</summary>
    sealed class Server : IAsyncDisposable
    {
        public readonly ConcurrentQueue<Request> Requests = [];
        readonly TestServer _server;
        int _connections;

        public Server(PcPlatform platform, Func<Request, byte[]?> answer, bool closes = false)
        {
            _server = new(Shared.Value.Issue("*.local"), (stream, stop) => ServeAsync(stream, answer, closes, stop));
            platform.Redirect = _server.Address;
        }

        async Task ServeAsync(SslStream stream, Func<Request, byte[]?> answer, bool closes, CancellationToken stop)
        {
            var number = Interlocked.Increment(ref _connections);
            var input = new BufferedStream(stream, 1); // читает не больше, чем просят
            while (await ReadAsync(input, number, stop) is { } request)
            {
                Requests.Enqueue(request);
                if (answer(request) is not { } data)
                    return;
                await stream.WriteAsync(data, stop);
                if (closes)
                {
                    await stream.ShutdownAsync();
                    return;
                }
            }
        }

        static async Task<string> LineAsync(Stream input, CancellationToken stop)
        {
            var line = new List<byte>();
            var one = new byte[1];
            while (await input.ReadAsync(one, stop) == 1)
            {
                line.Add(one[0]);
                if (line.Count >= 2 && line[^2] == '\r' && line[^1] == '\n')
                    return Encoding.Latin1.GetString([.. line[..^2]]);
            }
            return "";
        }

        static async Task<Request?> ReadAsync(Stream input, int number, CancellationToken stop)
        {
            var first = await LineAsync(input, stop);
            if (first == "")
                return null;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (await LineAsync(input, stop) is { Length: > 0 } line)
                headers.Add(line[..line.IndexOf(": ")], line[(line.IndexOf(": ") + 2)..]); // повтор заголовка — исключение
            var body = new MemoryStream();
            async Task CopyAsync(int count)
            {
                var part = new byte[count];
                await input.ReadExactlyAsync(part, stop);
                body.Write(part);
            }
            if (headers.TryGetValue("Content-Length", out var length))
                await CopyAsync(int.Parse(length));
            else if (headers.TryGetValue("Transfer-Encoding", out var encoding) && encoding == "chunked")
                while (true)
                {
                    var size = Convert.ToInt32(await LineAsync(input, stop), 16);
                    if (size > 0)
                        await CopyAsync(size);
                    Assert.Equal("", await LineAsync(input, stop));
                    if (size == 0)
                        break;
                }
            return new(first, headers, body.ToArray(), number);
        }

        public ValueTask DisposeAsync() => _server.DisposeAsync();
    }

    static byte[] Bytes(string text) => Encoding.Latin1.GetBytes(text);
    static byte[] Answer(string body, string headers = "", string status = Ok) => Bytes($"{status}{headers}Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n").Concat(Encoding.UTF8.GetBytes(body)).ToArray();

    static byte[] Zip(byte[] data)
    {
        var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal))
            gzip.Write(data);
        return packed.ToArray();
    }

    static byte[] Chunked(byte[] body, string headers = "", int size = 1000, string end = "0\r\n\r\n")
    {
        var answer = new MemoryStream();
        answer.Write(Bytes($"{Ok}{headers}Transfer-Encoding: chunked\r\n\r\n"));
        foreach (var part in body.Chunk(size))
        {
            answer.Write(Bytes($"{part.Length:X}\r\n"));
            answer.Write(part);
            answer.Write("\r\n"u8);
        }
        answer.Write(Bytes(end));
        return answer.ToArray();
    }

    #region Обычные запросы

    [Fact]
    public async Task Get_returns_the_answer()
    {
        await using var server = new Server(_platform, _ => Answer("привет", "Content-Type: text/plain; charset=utf-8\r\nX-Test: a\r\nX-Test: b\r\nSet-Cookie: x=1\r\nSet-Cookie: y=2, 3\r\n"));
        using var response = await _http.GetAsync("https://test.local/путь?q=а б#метка", Token);
        Assert.Equal((HttpStatusCode.OK, "OK", new Version(1, 1)), (response.StatusCode, response.ReasonPhrase, response.Version));
        Assert.Equal("привет", await response.Content.ReadAsStringAsync(Token));
        Assert.Equal(["a", "b"], response.Headers.GetValues("X-Test"));
        Assert.Equal(["x=1", "y=2, 3"], response.Headers.GetValues("Set-Cookie"));
        Assert.Equal(12, response.Content.Headers.ContentLength);
        var info = TlsHttpHandler.ConnectionOf(response);
        Assert.Equal(("TLSv1.3", "http/1.1", "test.local"), (info.Version, info.ApplicationProtocol, info.Host));

        var request = Assert.Single(server.Requests);
        Assert.Equal("GET /%D0%BF%D1%83%D1%82%D1%8C?q=%D0%B0%20%D0%B1 HTTP/1.1", request.Line);
        Assert.Equal(["Accept-Encoding: gzip", "Host: test.local"], request.Headers.Select(h => $"{h.Key}: {h.Value}").Order());
    }

    [Fact]
    public async Task Headers_reach_the_server()
    {
        await using var server = new Server(_platform, _ => Answer(""));
        var request = new HttpRequestMessage(HttpMethod.Get, "https://test.local:8443/");
        request.Headers.UserAgent.ParseAdd("Golub/1.0 (Windows Phone 8.1)");
        request.Headers.Accept.ParseAdd("text/html, */*;q=0.5");
        request.Headers.Authorization = new("Bearer", "abc");
        request.Headers.Add("Cookie", ["a=1", "b=2"]);
        request.Headers.ConnectionClose = true;
        request.Headers.ExpectContinue = true;
        (await _http.SendAsync(request, Token)).Dispose();
        var headers = Assert.Single(server.Requests).Headers;
        Assert.Equal("test.local:8443", headers["Host"]);
        Assert.Equal("Golub/1.0 (Windows Phone 8.1)", headers["User-Agent"]);
        Assert.Equal("text/html, */*; q=0.5", headers["Accept"]);
        Assert.Equal("Bearer abc", headers["Authorization"]);
        Assert.Equal("a=1; b=2", headers["Cookie"]);
        Assert.Equal("close", headers["Connection"]);
        Assert.DoesNotContain("Expect", headers.Keys);
    }

    /// <summary>Перевод строки в заголовке — попытка подсунуть серверу ещё один запрос.</summary>
    [Fact]
    public async Task Line_break_in_a_header_is_refused()
    {
        await using var server = new Server(_platform, _ => Answer(""));
        foreach (var value in new[] { "a\r\nX-Evil: 1", "a\nb", "имя", "a\0" })
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "https://test.local/");
            Assert.True(request.Headers.TryAddWithoutValidation("X-Test", value));
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => _http.SendAsync(request, Token));
        }
        Assert.Empty(server.Requests);
    }

    public static TheoryData<int, bool> Sizes => new MatrixTheoryData<int, bool>([0, 1, 5, 8000, 8180, 8186, 8190, 8192, 100_000], [false, true]);

    /// <summary>Отправка с известной длиной и кусками; размеры — вокруг границ буфера.</summary>
    [Theory, MemberData(nameof(Sizes))]
    public async Task Content_is_sent_whole(int size, bool isChunked)
    {
        await using var server = new Server(_platform, request => Answer(Convert.ToHexString(SHA256.HashData(request.Body))));
        var data = RandomNumberGenerator.GetBytes(size);
        var request = new HttpRequestMessage(HttpMethod.Post, "https://test.local/") { Content = isChunked ? new Pieces(data) : new ByteArrayContent(data) };
        request.Content.Headers.ContentType = new("application/x-test");
        using var response = await _http.SendAsync(request, Token);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(data)), await response.Content.ReadAsStringAsync(Token));
        var seen = Assert.Single(server.Requests);
        Assert.Equal("application/x-test", seen.Headers["Content-Type"]);
        Assert.Equal((!isChunked, isChunked), (seen.Headers.ContainsKey("Content-Length"), seen.Headers.ContainsKey("Transfer-Encoding")));
    }

    /// <summary>Содержимое неизвестной длины, которое пишет себя кусками разной величины.</summary>
    sealed class Pieces(byte[] data) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            for (int at = 0, size = 1; at < data.Length; at += size, size = size * 3 + 1)
                await stream.WriteAsync(data.AsMemory(at, Math.Min(size, data.Length - at)));
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task Post_without_content_says_so()
    {
        await using var server = new Server(_platform, _ => Answer(""));
        (await _http.PostAsync("https://test.local/", null, Token)).Dispose();
        Assert.Equal("0", Assert.Single(server.Requests).Headers["Content-Length"]);
    }

    [Theory, InlineData("http://test.local/"), InlineData("ftp://test.local/")]
    public async Task Only_https_is_supported(string address)
    {
        await using var server = new Server(_platform, _ => Answer(""));
        using var handler = new HttpMessageInvoker(_handler, false);
        await Assert.ThrowsAsync<HttpRequestException>(() => handler.SendAsync(new(HttpMethod.Get, address), Token));
        Assert.Equal(0, _platform.Connections);
    }

    [Fact]
    public async Task Bad_certificate_is_explained()
    {
        await using var server = new Server(_platform, _ => Answer(""));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => _http.GetAsync("https://test.other/", Token));
        Assert.Equal(TlsError.WrongHost, Assert.IsType<TlsException>(error.InnerException).Error);
        Assert.Empty(server.Requests);
    }

    #endregion

    #region Тело ответа

    [Theory, InlineData(1), InlineData(7), InlineData(5000), InlineData(100_000)]
    public async Task Chunks_are_joined(int size)
    {
        var data = RandomNumberGenerator.GetBytes(30_000);
        await using var server = new Server(_platform, _ => Chunked(data[..Math.Min(data.Length, size * 3000)], size: size));
        for (var i = 0; i < 2; i++)
            Assert.Equal(data[..Math.Min(data.Length, size * 3000)], await _http.GetByteArrayAsync("https://test.local/", Token));
        Assert.Equal(1, _platform.Connections);
    }

    [Fact]
    public async Task Chunk_extensions_and_trailers_are_skipped()
    {
        await using var server = new Server(_platform, _ => Bytes(Ok + "Transfer-Encoding: chunked\r\n\r\n3;name=\"v\"\r\nabc\r\n2 ;x\r\nde\r\n000\r\nX-Sum: 1\r\nX-Other: 2\r\n\r\n"));
        for (var i = 0; i < 2; i++)
            Assert.Equal("abcde", await _http.GetStringAsync("https://test.local/", Token));
        Assert.Equal(1, _platform.Connections);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Compressed_answer_is_unpacked(bool isChunked)
    {
        var data = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 20_000).Select(i => $"строка {i}\n")));
        var packed = Zip(data);
        await using var server = new Server(_platform, _ => isChunked ? Chunked(packed, "Content-Encoding: gzip\r\n")
            : [.. Bytes($"{Ok}Content-Type: text/plain\r\nContent-Encoding: GZIP\r\nContent-Length: {packed.Length}\r\n\r\n"), .. packed]);
        for (var i = 0; i < 2; i++)
        {
            using var response = await _http.GetAsync("https://test.local/", Token);
            Assert.Equal(data, await response.Content.ReadAsByteArrayAsync(Token));
            Assert.Empty(response.Content.Headers.ContentEncoding);
        }
        Assert.Equal(1, _platform.Connections); // тело дочитано до конца, хотя архив кончился раньше
    }

    /// <summary>Распаковщик останавливается в конце архива, а в теле остались ещё данные: без них соединение не освободить.</summary>
    [Fact]
    public async Task Rest_after_the_archive_is_read_too()
    {
        byte[] body = [.. Zip([1, 2, 3]), .. new byte[30_000]];
        await using var server = new Server(_platform, _ => [.. Bytes($"{Ok}Content-Encoding: gzip\r\nContent-Length: {body.Length}\r\n\r\n"), .. body]);
        for (var i = 0; i < 2; i++)
            Assert.Equal([1, 2, 3], await _http.GetByteArrayAsync("https://test.local/", Token));
        Assert.Equal(1, _platform.Connections);
    }

    [Fact]
    public async Task Decompression_can_be_turned_off()
    {
        var packed = Zip([1, 2, 3]);
        await using var server = new Server(_platform, _ => [.. Bytes($"{Ok}Content-Encoding: gzip\r\nContent-Length: {packed.Length}\r\n\r\n"), .. packed]);
        _handler.AutomaticDecompression = false;
        Assert.Equal(packed, await _http.GetByteArrayAsync("https://test.local/", Token));
        Assert.DoesNotContain("Accept-Encoding", server.Requests.Single().Headers.Keys);
    }

    [Fact]
    public async Task Answers_without_a_body_do_not_wait_for_it()
    {
        await using var server = new Server(_platform, request => request.Path switch
        {
            "/head" => Bytes(Ok + "Content-Length: 1000\r\nContent-Encoding: gzip\r\n\r\n"),
            "/204" => Bytes("HTTP/1.1 204 No Content\r\n\r\n"),
            "/304" => Bytes("HTTP/1.1 304 Not Modified\r\nContent-Length: 1000\r\n\r\n"),
            _ => Bytes("HTTP/1.1 100 Continue\r\n\r\nHTTP/1.1 103 Early Hints\r\nLink: x\r\n\r\nHTTP/1.1 200\r\nContent-Length: 2\r\n\r\nok"),
        });
        using (var response = await _http.SendAsync(new(HttpMethod.Head, "https://test.local/head"), Token))
            Assert.Equal(1000, response.Content.Headers.ContentLength);
        foreach (var path in new[] { "204", "304" })
            using (var response = await _http.GetAsync("https://test.local/" + path, Token))
                Assert.Equal((path, 0), (((int)response.StatusCode).ToString(), (await response.Content.ReadAsByteArrayAsync(Token)).Length));
        Assert.Equal("ok", await _http.GetStringAsync("https://test.local/early", Token));
        Assert.Equal(1, _platform.Connections);
    }

    /// <summary>Ответ без длины кончается вместе с соединением. Честный конец от обрыва отличает TLS.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Answer_until_the_end_of_the_connection_must_end_honestly(bool isHonest)
    {
        var first = true;
        await using var server = new Server(_platform, request =>
        {
            var answer = first ? Bytes(Ok + "\r\nhello") : null;
            first = false;
            return answer;
        }, closes: isHonest);
        if (isHonest)
            Assert.Equal("hello", await _http.GetStringAsync("https://test.local/", Token));
        else
        {
            using var response = await _http.GetAsync("https://test.local/", HttpCompletionOption.ResponseHeadersRead, Token);
            await using var body = await response.Content.ReadAsStreamAsync(Token);
            await body.ReadExactlyAsync(new byte[5], Token);
            _platform.Redirect = null;
            var reading = body.ReadAsync(new byte[5], Token).AsTask();
            await server.DisposeAsync(); // связь рвётся без прощания
            Assert.Equal(TlsError.ConnectionLost, (await Assert.ThrowsAsync<TlsException>(() => reading)).Error);
        }
    }

    [Theory]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 10\r\n\r\nhello")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n5\r\nhello\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\nA\r\nhello")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Le")]
    public async Task Cut_answer_is_an_error(string answer)
    {
        await using var server = new Server(_platform, _ => Bytes(answer), closes: true);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => _http.GetStringAsync("https://test.local/", Token));
    }

    [Theory]
    [InlineData("SSH-2.0-OpenSSH\r\n\r\n")]
    [InlineData("HTTP/2 200 OK\r\n\r\n")]
    [InlineData("HTTP/1.1 2000 OK\r\n\r\n")]
    [InlineData("HTTP/1.1 abc OK\r\n\r\n")]
    [InlineData("HTTP/1.1 101 Switching\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\n folded\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nno colon\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length : 5\r\n\r\nhello")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 5\r\nContent-Length: 6\r\n\r\nhello!")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: -5\r\n\r\nhello")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: +5\r\n\r\nhello")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 99999999999999999999\r\n\r\nhello")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: gzip, chunked\r\n\r\n0\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\nxyz\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n-1\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\nFFFFFFFFFFFFFFFFFF\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n2\r\nabcd\r\n0\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Encoding: gzip\r\nContent-Length: 5\r\n\r\nhello")]
    public async Task Malformed_answer_is_an_error(string answer)
    {
        await using var server = new Server(_platform, _ => Bytes(answer), closes: true);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => _http.GetStringAsync("https://test.local/", Token));
    }

    [Theory, InlineData("X: "), InlineData("")]
    public async Task Endless_headers_do_not_take_memory(string start)
    {
        await using var server = new Server(_platform, _ => Bytes(Ok + start + new string('a', 3_000_000)));
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => _http.GetStringAsync("https://test.local/", Token));
    }

    #endregion

    #region Keep-alive

    [Fact]
    public async Task Connection_is_used_again()
    {
        await using var server = new Server(_platform, request => Answer(request.Connection.ToString()));
        for (var i = 0; i < 5; i++)
            Assert.Equal("1", await _http.GetStringAsync("https://test.local/", Token));
        Assert.Equal("2", await _http.GetStringAsync("https://other.local/", Token)); // другому серверу — своё
        Assert.Equal(2, _platform.Connections);
    }

    [Theory, InlineData("Connection: close\r\n", Ok), InlineData("Connection: Keep-Alive, Close\r\n", Ok), InlineData("", "HTTP/1.0 200 OK\r\n")]
    public async Task Server_may_ask_not_to(string headers, string status)
    {
        await using var server = new Server(_platform, request => Answer(request.Connection.ToString(), headers, status));
        Assert.Equal("1", await _http.GetStringAsync("https://test.local/", Token));
        Assert.Equal("2", await _http.GetStringAsync("https://test.local/", Token));
    }

    /// <summary>Сервер закрыл свободное соединение. Следующий запрос, даже POST, должен этого не заметить.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Connection_closed_by_the_server_is_not_used(bool isPost)
    {
        await using var server = new Server(_platform, request => Answer(request.Connection.ToString()), closes: true);
        for (var i = 1; i <= 3; i++)
        {
            using var response = isPost ? await _http.PostAsync("https://test.local/", new StringContent("x"), Token) : await _http.GetAsync("https://test.local/", Token);
            Assert.Equal(i.ToString(), await response.Content.ReadAsStringAsync(Token));
            await Task.Delay(100, Token); // за это время о закрытии становится известно
        }
    }

    /// <summary>А если сервер закрыл его уже после отправки запроса, повторяется только то, что повторять безопасно.</summary>
    [Fact]
    public async Task Only_safe_requests_are_repeated()
    {
        var used = new HashSet<int>();
        await using var server = new Server(_platform, request => used.Add(request.Connection) ? Answer("ok") : null);
        Assert.Equal("ok", await _http.GetStringAsync("https://test.local/1", Token));
        Assert.Equal("ok", await _http.GetStringAsync("https://test.local/2", Token));
        Assert.Equal(["/1", "/2", "/2"], server.Requests.Select(r => r.Path));
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => _http.PostAsync("https://test.local/3", new StringContent("x"), Token));
        Assert.Equal(1, server.Requests.Count(r => r.Path == "/3"));
    }

    [Fact]
    public async Task Unread_answer_does_not_spoil_the_next_one()
    {
        await using var server = new Server(_platform, request => Answer(request.Path + new string('.', 300_000)));
        for (var i = 0; i < 3; i++)
        {
            using var response = await _http.GetAsync($"https://test.local/{i}", HttpCompletionOption.ResponseHeadersRead, Token);
            await using var body = await response.Content.ReadAsStreamAsync(Token);
            var start = new byte[2];
            await body.ReadExactlyAsync(start, Token);
            Assert.Equal($"/{i}", Encoding.ASCII.GetString(start));
        }
        Assert.Equal(3, _platform.Connections);
    }

    /// <summary>Лишние байты после ответа — возможно, начало чужого. Такое соединение больше не используется.</summary>
    [Fact]
    public async Task Extra_bytes_are_never_taken_for_an_answer()
    {
        await using var server = new Server(_platform, request => [.. Answer(request.Connection.ToString()), .. Answer("чужой")]);
        for (var i = 1; i <= 3; i++)
        {
            Assert.Equal(i.ToString(), await _http.GetStringAsync("https://test.local/", Token));
            await Task.Delay(50, Token);
        }
    }

    [Fact]
    public async Task Free_connections_are_closed_in_time()
    {
        _handler.KeepAliveTime = TimeSpan.FromMilliseconds(200);
        await using var server = new Server(_platform, request => Answer(request.Connection.ToString()));
        Assert.Equal("1", await _http.GetStringAsync("https://test.local/", Token));
        Assert.Equal("1", await _http.GetStringAsync("https://test.local/", Token));
        await Task.Delay(600, Token);
        Assert.Equal("2", await _http.GetStringAsync("https://test.local/", Token));
    }

    [Fact]
    public async Task Many_requests_at_once()
    {
        await using var server = new Server(_platform, request => request.Path.Length % 2 == 0 ? Answer(request.Path) : Chunked(Zip(Bytes(request.Path)), "Content-Encoding: gzip\r\n", 5));
        for (var round = 0; round < 3; round++)
            await Task.WhenAll(Enumerable.Range(0, 60).Select(async i => Assert.Equal("/" + i * 7, await _http.GetStringAsync("https://test.local/" + i * 7, Token))));
    }

    #endregion

    #region Переходы

    static byte[] Move(int status, string location) => Answer("переезд", $"Location: {location}\r\n", $"HTTP/1.1 {status} Moved\r\n");

    [Theory]
    [InlineData(301, "POST", "GET"), InlineData(302, "POST", "GET"), InlineData(303, "POST", "GET"), InlineData(307, "POST", "POST"), InlineData(308, "POST", "POST")]
    [InlineData(301, "PUT", "PUT"), InlineData(303, "PUT", "GET"), InlineData(301, "GET", "GET"), InlineData(303, "HEAD", "HEAD")]
    public async Task Redirect_is_followed(int status, string method, string expected)
    {
        await using var server = new Server(_platform, request => request.Path == "/new?x=1" ? request.Line.StartsWith("HEAD") ? Bytes(Ok + "\r\n") : Answer("ok") : Move(status, "/new?x=1"));
        var request = new HttpRequestMessage(new(method), "https://test.local/old#метка") { Content = method is "POST" or "PUT" ? new StringContent("данные") : null };
        using var response = await _http.SendAsync(request, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var last = server.Requests.Last();
        Assert.StartsWith(expected + " /new?x=1 ", last.Line);
        Assert.Equal(expected is "POST" or "PUT" ? "данные" : "", last.Text);
        Assert.Equal("/new", response.RequestMessage!.RequestUri!.AbsolutePath);
        if (method != "HEAD")
            Assert.Equal(1, _platform.Connections); // тот же сервер — то же соединение
    }

    [Fact]
    public async Task Secrets_do_not_leave_for_another_server()
    {
        await using var server = new Server(_platform, request => request.Path switch
        {
            "/same" => Move(302, "https://test.local/other"),
            "/other" => Move(302, "https://other.local/end"),
            _ => Answer("ok"),
        });
        var request = new HttpRequestMessage(HttpMethod.Get, "https://test.local/same");
        request.Headers.Authorization = new("Bearer", "secret");
        request.Headers.Add("Cookie", "id=secret");
        (await _http.SendAsync(request, Token)).Dispose();
        var seen = server.Requests.ToList();
        Assert.Equal(["/same", "/other", "/end"], seen.Select(r => r.Path));
        Assert.Equal([true, true, false], seen.Select(r => r.Headers.ContainsKey("Authorization")));
        Assert.Equal([true, true, false], seen.Select(r => r.Headers.ContainsKey("Cookie")));
        Assert.Equal("other.local", seen[2].Headers["Host"]);
    }

    [Theory, InlineData("http://test.local/"), InlineData("file:///etc/passwd"), InlineData("javascript:alert(1)")]
    public async Task Redirect_never_leaves_https(string location)
    {
        await using var server = new Server(_platform, _ => Move(302, location));
        using var response = await _http.GetAsync("https://test.local/", Token);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("переезд", await response.Content.ReadAsStringAsync(Token));
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task Endless_redirects_are_stopped()
    {
        await using var server = new Server(_platform, request => Move(302, request.Path + "a"));
        await Assert.ThrowsAsync<HttpRequestException>(() => _http.GetAsync("https://test.local/", Token));
        Assert.Equal(11, server.Requests.Count);
    }

    [Fact]
    public async Task Redirects_can_be_turned_off()
    {
        await using var server = new Server(_platform, _ => Move(301, "/new"));
        _handler.AllowAutoRedirect = false;
        using var response = await _http.GetAsync("https://test.local/", Token);
        Assert.Equal((HttpStatusCode.MovedPermanently, "/new"), (response.StatusCode, response.Headers.GetValues("Location").Single()));
    }

    #endregion

    #region Время и отмена

    [Theory, InlineData(false), InlineData(true)]
    public async Task Request_can_be_cancelled(bool hasHeaders)
    {
        await using var server = new Server(_platform, _ =>
        {
            if (!hasHeaders)
                Thread.Sleep(1000);
            return Bytes(Ok + "Content-Length: 1000\r\n\r\nhello"); // остального не будет
        });
        using var stop = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _http.GetStringAsync("https://test.local/", stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _http.GetStringAsync("https://test.local/", new CancellationToken(true)));
    }

    [Fact]
    public async Task Silent_server_is_a_timeout()
    {
        using var http = new HttpClient(new TlsHttpHandler(_platform, new() { Roots = Shared.Value.RootPem, IdleTimeout = TimeSpan.FromMilliseconds(400) }));
        var count = 0;
        await using var server = new Server(_platform, _ => ++count == 1 ? Answer("ok") : Bytes(Ok));
        Assert.Equal("ok", await http.GetStringAsync("https://test.local/", Token));
        await Task.Delay(700, Token); // свободное соединение молчит дольше предела, и это не ошибка
        // И во втором запросе, где чтение начато заранее, время считается от запроса.
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetStringAsync("https://test.local/", Token));
        Assert.Equal(TlsError.Timeout, Assert.IsType<TlsException>(error.InnerException).Error);
        Assert.Equal(1, _platform.Connections);
    }

    #endregion
}
