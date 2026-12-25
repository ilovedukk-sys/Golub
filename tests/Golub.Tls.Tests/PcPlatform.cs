using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Golub.Tls.Tests;

/// <summary>То же, чем в телефоне занимаются StreamSocket и компонент WinRT, но для компьютера.</summary>
sealed class PcPlatform : ITlsPlatform
{
    /// <summary>Куда на самом деле соединяться. Без этого поля имя ищется по-настоящему.</summary>
    public IPEndPoint? Redirect;

    /// <summary>Чем подменить соединение: так тесты режут, портят и обрывают данные.</summary>
    public Func<ITlsTransport, ITlsTransport> Wrap = transport => transport;

    public int Connections;

    public async Task<ITlsTransport> ConnectAsync(string host, int port, CancellationToken cancellation)
    {
        Interlocked.Increment(ref Connections);
        var client = new TcpClient();
        try
        {
            if (Redirect == null)
                await client.ConnectAsync(host, port, cancellation);
            else
                await client.ConnectAsync(Redirect, cancellation);
            client.NoDelay = true;
            return Wrap(new Transport(client));
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public ITlsEngineFactory CreateFactory(byte[] roots, string protocols) => new CoreFactory(roots, protocols);

    sealed class Transport(TcpClient client) : ITlsTransport
    {
        public Task<int> ReadAsync(byte[] buffer, CancellationToken cancellation) => client.GetStream().ReadAsync(buffer, cancellation).AsTask();

        public Task WriteAsync(byte[] buffer, int count, CancellationToken cancellation) =>
            client.GetStream().WriteAsync(buffer.AsMemory(0, count), cancellation).AsTask();

        public void Dispose() => client.Dispose();
    }
}

/// <summary>Ядро на C, собранное для компьютера.</summary>
static unsafe partial class Core
{
    static readonly string? File = Find();

    static Core() => NativeLibrary.SetDllImportResolver(typeof(Core).Assembly, (name, _, _) => name == "golub_tls" && File != null ? NativeLibrary.Load(File) : 0);

    /// <summary>Пропускает тест, если ядро не собрано. В GitHub Actions его отсутствие — ошибка.</summary>
    public static void Require()
    {
        if (File != null)
            return;
        const string reason = "Ядро не собрано: python3 tools/tls/build_core.py";
        if (Environment.GetEnvironmentVariable("GOLUB_TLS_REQUIRED") == "1")
            Assert.Fail(reason);
        Assert.Skip(reason);
    }

    static string? Find()
    {
        for (var folder = AppContext.BaseDirectory; folder != null; folder = Path.GetDirectoryName(folder))
        {
            var file = Path.Combine(folder, "out", "tls", OperatingSystem.IsWindows() ? "golub_tls.dll" : "libgolub_tls.so");
            if (System.IO.File.Exists(file))
                return file;
        }
        return null;
    }

    [DllImport("golub_tls")] public static extern int golub_tls_client_create(byte* roots, nuint length, byte* protocols, out nint client);
    [DllImport("golub_tls")] public static extern void golub_tls_client_free(nint client);
    [DllImport("golub_tls")] public static extern int golub_tls_client_roots(nint client, out int skipped);
    [DllImport("golub_tls")] public static extern int golub_tls_session_create(nint client, byte* host, out nint session);
    [DllImport("golub_tls")] public static extern void golub_tls_session_free(nint session);
    [DllImport("golub_tls")] public static extern int golub_tls_handshake(nint session);
    [DllImport("golub_tls")] public static extern int golub_tls_read(nint session, byte* data, nuint size);
    [DllImport("golub_tls")] public static extern int golub_tls_write(nint session, byte* data, nuint length);
    [DllImport("golub_tls")] public static extern int golub_tls_close(nint session);
    [DllImport("golub_tls")] public static extern int golub_tls_feed(nint session, byte* data, nuint length);
    [DllImport("golub_tls")] public static extern int golub_tls_take(nint session, byte* data, nuint size);
    [DllImport("golub_tls")] public static extern nint golub_tls_version(nint session);
    [DllImport("golub_tls")] public static extern nint golub_tls_cipher(nint session);
    [DllImport("golub_tls")] public static extern nint golub_tls_protocol(nint session);
    [DllImport("golub_tls")] public static extern int golub_tls_certificate_problem(nint session);
    [DllImport("golub_tls")] public static extern void golub_tls_describe(int code, byte* text, nuint size);

    public static byte[] Text(string text) => Encoding.ASCII.GetBytes(text + '\0');

    public static string Describe(int code)
    {
        var text = stackalloc byte[200];
        golub_tls_describe(code, text, 200);
        return Marshal.PtrToStringAnsi((nint)text)!;
    }
}

sealed unsafe class CoreFactory : ITlsEngineFactory
{
    readonly nint _client;

    public CoreFactory(byte[] roots, string protocols)
    {
        int code;
        fixed (byte* r = roots, p = Core.Text(protocols))
            code = Core.golub_tls_client_create(r, (nuint)roots.Length, p, out _client);
        if (code != 0)
            throw new TlsException(TlsError.ProtocolError, Core.Describe(code));
    }

    ~CoreFactory() => Core.golub_tls_client_free(_client);

    public (int Count, int Skipped) Roots => (Core.golub_tls_client_roots(_client, out var skipped), skipped);

    public ITlsEngine Create(string host) => new Engine(this, host);

    sealed class Engine : ITlsEngine
    {
        readonly CoreFactory _factory; // держит общую часть, пока живо соединение
        nint _session;
        int _users;

        public Engine(CoreFactory factory, string host)
        {
            _factory = factory;
            fixed (byte* h = Core.Text(host))
                Check(Core.golub_tls_session_create(factory._client, h, out _session));
        }

        static void Check(int code) => Assert.True(code == 0, Core.Describe(code));

        // Заодно проверяет обещание библиотеки: к ядру обращаются строго по очереди и не после закрытия.
        T Use<T>(Func<nint, T> action)
        {
            if (Interlocked.Increment(ref _users) != 1 || _session == 0)
                Environment.FailFast("К ядру обратились одновременно или после закрытия");
            try
            {
                return action(_session);
            }
            finally
            {
                Interlocked.Decrement(ref _users);
                GC.KeepAlive(_factory);
            }
        }

        public int Handshake() => Use(Core.golub_tls_handshake);

        public int Read(byte[] buffer, int count) => Use(session =>
        {
            fixed (byte* b = buffer)
                return Core.golub_tls_read(session, b, (nuint)count);
        });

        public int Write(byte[] buffer, int count) => Use(session =>
        {
            fixed (byte* b = buffer)
                return Core.golub_tls_write(session, b, (nuint)count);
        });

        public int Close() => Use(Core.golub_tls_close);

        public int Feed(byte[] data, int offset, int count) => Use(session =>
        {
            fixed (byte* d = data)
                return Core.golub_tls_feed(session, d + offset, (nuint)count);
        });

        public int Take(byte[] buffer) => Use(session =>
        {
            fixed (byte* b = buffer)
                return Core.golub_tls_take(session, b, (nuint)buffer.Length);
        });

        public int CertificateProblem => Use(Core.golub_tls_certificate_problem);
        public string Version => Use(session => Marshal.PtrToStringAnsi(Core.golub_tls_version(session))!);
        public string CipherSuite => Use(session => Marshal.PtrToStringAnsi(Core.golub_tls_cipher(session))!);
        public string ApplicationProtocol => Use(session => Marshal.PtrToStringAnsi(Core.golub_tls_protocol(session))!);
        public string Describe(int code) => Core.Describe(code);

        public void Dispose() => Use(session =>
        {
            Core.golub_tls_session_free(session);
            _session = 0;
            return 0;
        });
    }
}
