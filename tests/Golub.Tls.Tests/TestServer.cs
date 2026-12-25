using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Golub.Tls.Tests;

/// <summary>Свой корневой центр и выданные им сертификаты.</summary>
sealed class TestCertificates
{
    public const string Host = "test.local";

    static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    public readonly X509Certificate2 Root = Create("CN=Golub test root", null, isAuthority: true);
    public readonly X509Certificate2 Good;

    public TestCertificates() => Good = Issue(Host);

    public byte[] RootPem => System.Text.Encoding.ASCII.GetBytes(Root.ExportCertificatePem());

    public X509Certificate2 Issue(string host, int start = -1, int end = 30, bool isRsa = false, X509Certificate2? issuer = null) =>
        Create("CN=" + host, issuer ?? Root, start, end, isRsa, host);

    public static X509Certificate2 Create(string name, X509Certificate2? issuer, int start = -1, int end = 30, bool isRsa = false, string? host = null, bool isAuthority = false,
        string? purpose = null)
    {
        CertificateRequest request;
        AsymmetricAlgorithm key;
        if (isRsa)
        {
            var rsa = RSA.Create(2048);
            request = new(name, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            key = rsa;
        }
        else
        {
            var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            request = new(name, ec, HashAlgorithmName.SHA256);
            key = ec;
        }
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(isAuthority, false, 0, true));
        if (host != null)
        {
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(host);
            request.CertificateExtensions.Add(names.Build());
        }
        if (purpose != null)
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new(purpose)], true));
        X509Certificate2 certificate;
        if (issuer == null)
            certificate = request.CreateSelfSigned(Now.AddDays(start), Now.AddDays(end));
        else
        {
            var generator = issuer.GetECDsaPrivateKey() is { } ec ? X509SignatureGenerator.CreateForECDsa(ec)
                : X509SignatureGenerator.CreateForRSA(issuer.GetRSAPrivateKey()!, RSASignaturePadding.Pkcs1);
            var issued = request.Create(issuer.SubjectName, generator, Now.AddDays(start), Now.AddDays(end), RandomNumberGenerator.GetBytes(12));
            certificate = key is RSA rsa ? issued.CopyWithPrivateKey(rsa) : issued.CopyWithPrivateKey((ECDsa)key);
        }
        // Windows не соглашается отдавать серверу ключ, который живёт только в памяти.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }
}

/// <summary>Сервер TLS из .NET. Соединения обслуживает функция теста.</summary>
sealed class TestServer : IAsyncDisposable
{
    readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource _stop = new();
    readonly SslServerAuthenticationOptions _options;
    readonly Func<SslStream, CancellationToken, Task> _serve;
    readonly Task _accepting;

    public TestServer(X509Certificate2 certificate, Func<SslStream, CancellationToken, Task> serve, SslProtocols protocols = SslProtocols.None,
        IEnumerable<X509Certificate2>? chain = null, params TlsCipherSuite[] suites)
    {
        _serve = serve;
        _options = new()
        {
            ServerCertificateContext = SslStreamCertificateContext.Create(certificate, [.. chain ?? []], offline: true),
            EnabledSslProtocols = protocols,
            ApplicationProtocols = [SslApplicationProtocol.Http11],
        };
        if (suites.Length > 0 && !OperatingSystem.IsWindows())
            _options.CipherSuitesPolicy = new(suites);
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public IPEndPoint Address => (IPEndPoint)_listener.LocalEndpoint;

    /// <summary>Имена, которые клиенты назвали в приветствии (SNI).</summary>
    public readonly ConcurrentQueue<string> Names = [];

    /// <summary>Соединения, в которых рукопожатие не состоялось.</summary>
    public readonly ConcurrentQueue<Exception> Refused = [];

    async Task AcceptAsync()
    {
        var serving = new List<Task>();
        try
        {
            while (true)
                serving.Add(ServeAsync(await _listener.AcceptTcpClientAsync(_stop.Token)));
        }
        catch (OperationCanceledException)
        {
            await Task.WhenAll(serving);
        }
    }

    async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            client.NoDelay = true;
            await using var stream = new SslStream(client.GetStream());
            try
            {
                await stream.AuthenticateAsServerAsync((_, hello, _, _) =>
                {
                    Names.Enqueue(hello.ServerName);
                    return ValueTask.FromResult(_options);
                }, null, _stop.Token);
            }
            catch (Exception e)
            {
                Refused.Enqueue(e);
                return;
            }
            try
            {
                await _serve(stream, _stop.Token);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // Клиент ушёл, или тест закончился.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _accepting;
    }
}
