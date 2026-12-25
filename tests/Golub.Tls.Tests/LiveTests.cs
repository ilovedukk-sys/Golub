using System.Text;

namespace Golub.Tls.Tests;

/// <summary>
/// Настоящие серверы в интернете и настоящий набор Mozilla. Запускаются, только если задать GOLUB_TLS_LIVE=1: без сети или за
/// посредником, который подменяет сертификаты, пройти они не могут.
/// </summary>
public class LiveTests
{
    readonly TlsClient _client = new(new PcPlatform(), new() { ApplicationProtocols = "http/1.1" });

    public LiveTests()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("GOLUB_TLS_LIVE") == "1", "Нужна сеть: GOLUB_TLS_LIVE=1");
        Core.Require();
    }

    static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("expired.badssl.com", TlsError.CertificateExpired)]
    [InlineData("wrong.host.badssl.com", TlsError.WrongHost)]
    [InlineData("self-signed.badssl.com", TlsError.UntrustedCertificate)]
    [InlineData("untrusted-root.badssl.com", TlsError.UntrustedCertificate)]
    public async Task Bad_certificates_of_badssl_are_refused(string host, TlsError expected)
    {
        var error = await Assert.ThrowsAsync<TlsException>(() => _client.ConnectAsync(host, 443, Token));
        TestContext.Current.TestOutputHelper?.WriteLine(error.Message);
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
        using var stream = await _client.ConnectAsync(host, port, Token);
        TestContext.Current.TestOutputHelper?.WriteLine($"{stream.Info.Version} {stream.Info.CipherSuite}, {stream.Info.HandshakeTime.TotalMilliseconds:0} мс");
        Assert.Equal(version, stream.Info.Version);
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n"), Token);
        var answer = new byte[12];
        await stream.ReadExactlyAsync(answer, Token);
        Assert.StartsWith("HTTP/1.1 ", Encoding.ASCII.GetString(answer));
    }
}
