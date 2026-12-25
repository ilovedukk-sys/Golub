using System.Text;

namespace Golub.Tls.Tests;

/// <summary>
/// Настоящие серверы в интернете и настоящий набор Mozilla. Запускаются, только если задать GOLUB_TLS_LIVE=1: без сети или за
/// посредником, который подменяет сертификаты, пройти они не могут.
/// </summary>
public class LiveTests
{
    readonly TlsClient _client = new(new PcPlatform(), new() { ApplicationProtocols = "http/1.1", ConnectTimeout = TimeSpan.FromSeconds(15) });

    public LiveTests()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("GOLUB_TLS_LIVE") == "1", "Нужна сеть: GOLUB_TLS_LIVE=1");
        Core.Require();
    }

    static CancellationToken Token => TestContext.Current.CancellationToken;

    static void Log(string text) => TestContext.Current.TestOutputHelper?.WriteLine(text);

    /// <summary>Чужой сервер иногда не отвечает. Тогда, и только тогда, пробуем ещё раз: любой другой итог — это ответ.</summary>
    async Task<TlsStream> ConnectAsync(string host, int port)
    {
        for (var attempt = 1; ; attempt++)
            try
            {
                return await _client.ConnectAsync(host, port, Token);
            }
            catch (TlsException e) when (attempt < 3 && (e.Error is TlsError.Timeout or TlsError.ConnectionFailed))
            {
                Log($"попытка {attempt}: {e.Message}");
            }
    }

    [Theory]
    [InlineData("expired.badssl.com", TlsError.CertificateExpired)]
    [InlineData("wrong.host.badssl.com", TlsError.WrongHost)]
    [InlineData("self-signed.badssl.com", TlsError.UntrustedCertificate)]
    [InlineData("untrusted-root.badssl.com", TlsError.UntrustedCertificate)]
    public async Task Bad_certificates_of_badssl_are_refused(string host, TlsError expected)
    {
        var error = await Assert.ThrowsAsync<TlsException>(() => ConnectAsync(host, 443));
        Log(error.Message);
        // Сертификаты для проверок badssl сам иногда не успевает обновить, и к нужной причине добавляется истёкший срок.
        Assert.Contains(error.Error, new[] { expected, TlsError.CertificateExpired });
    }

    [Theory]
    [InlineData("badssl.com", 443, "TLSv1.2")]
    [InlineData("tls-v1-2.badssl.com", 1012, "TLSv1.2")] // только TLS 1.2
    [InlineData("www.cloudflare.com", 443, "TLSv1.3")]
    [InlineData("www.google.com", 443, "TLSv1.3")]
    [InlineData("github.com", 443, "TLSv1.3")]
    [InlineData("letsencrypt.org", 443, "TLSv1.3")]
    public async Task Good_servers_answer(string host, int port, string version)
    {
        using var stream = await ConnectAsync(host, port);
        Log($"{stream.Info.Version} {stream.Info.CipherSuite}, {stream.Info.HandshakeTime.TotalMilliseconds:0} мс");
        Assert.Equal(version, stream.Info.Version);
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n"), Token);
        var answer = new byte[12];
        await stream.ReadExactlyAsync(answer, Token);
        Assert.StartsWith("HTTP/1.1 ", Encoding.ASCII.GetString(answer));
    }

    /// <summary>Переход, сжатие и куски неизвестной длины — всё, чем пользуются настоящие сайты.</summary>
    [Theory]
    [InlineData("https://wikipedia.org/", "www.wikipedia.org", "Wikipedia")]
    [InlineData("https://google.com/", "www.google.com", "<html")]
    [InlineData("https://github.com/Mbed-TLS/mbedtls", "github.com", "mbedtls")]
    public async Task Real_pages_are_loaded(string address, string host, string text)
    {
        var handler = new TlsHttpHandler(new PcPlatform());
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Golub.Tls-tests/1.0");
        for (var i = 0; i < 2; i++)
        {
            using var response = await http.GetAsync(address, Token);
            var body = await response.Content.ReadAsStringAsync(Token);
            Log($"{(int)response.StatusCode} {response.RequestMessage!.RequestUri}, {body.Length} знаков, {TlsHttpHandler.ConnectionOf(response).Version}");
            Assert.True(response.IsSuccessStatusCode);
            Assert.Equal(host, response.RequestMessage.RequestUri!.Host);
            Assert.Contains(text, body);
        }
    }
}
