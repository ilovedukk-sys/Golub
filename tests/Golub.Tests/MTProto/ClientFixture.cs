using System.Collections.Concurrent;
using Golub.MTProto;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

sealed class MemoryStore : IDcStateStore
{
    public ConcurrentDictionary<int, DcState> States { get; } = [];
    public int MainDc { get; set; }
    public DcState Load(int dcId) => States.GetValueOrDefault(dcId);
    public void Save(DcState state) => States[state.DcId] = state;
}

/// <summary>Клиент и имитация сервера с короткими интервалами. В конце проверяется, что клиент не нарушил протокол.</summary>
public abstract class ClientFixture : IDisposable
{
    private protected readonly FakeServer Server = new();
    private protected readonly MemoryStore Store = new();
    private protected readonly ConcurrentQueue<Exception> Errors = [];
    private protected readonly MtpTimings Timings = new()
    {
        ConnectTimeout = TimeSpan.FromSeconds(5),
        MinReconnectDelay = TimeSpan.FromMilliseconds(5),
        MaxReconnectDelay = TimeSpan.FromMilliseconds(100),
        AckDelay = TimeSpan.FromMilliseconds(20),
        PingInterval = TimeSpan.FromSeconds(30),
        SilenceTimeout = TimeSpan.FromSeconds(5),
    };
    readonly List<MtpClient> _clients = [];

    /// <summary>На сколько часы телефона отличаются от настоящих.</summary>
    protected TimeSpan PhoneClockError;
    protected bool IsTest;
    private protected ISocketFactory Sockets;

    private protected MtpClient NewClient()
    {
        var client = new MtpClient(new ClientOptions
        {
            ApiId = 42,
            DeviceModel = "Lumia 930",
            SystemVersion = "Windows Phone 8.1",
            AppVersion = "0.1",
            SystemLanguage = "ru",
            Language = "ru",
            Sockets = Sockets ?? Server,
            Crypto = new TestCrypto(),
            Store = Store,
            IsTest = IsTest,
            MaxFloodWait = TimeSpan.FromSeconds(2),
            Timings = Timings,
            ServerKey = FakeServer.PublicKey,
            UtcNow = () => DateTime.UtcNow + PhoneClockError,
            RetryDelay = TimeSpan.FromMilliseconds(10),
        });
        client.Disconnected += Errors.Enqueue;
        _clients.Add(client);
        return client;
    }

    /// <summary>Запрос с номером; сервер возвращает этот номер в ответе.</summary>
    private protected static async Task Call(MtpClient client, int number)
    {
        var answer = await client.CallAsync(new MessagesDeleteMessages { Id = [number] }, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.Equal(number, answer.Pts);
    }

    protected static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 2000; i++)
        {
            if (condition())
                return;
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
        Assert.Fail("Условие не выполнилось за 10 секунд");
    }

    /// <summary>Каждый запрос выполнен сервером ровно один раз.</summary>
    protected void AssertExecutedOnce(params IEnumerable<int> numbers) =>
        Assert.Equal(numbers.ToDictionary(n => n, _ => 1), Server.Executed);

    public void Dispose()
    {
        _clients.ForEach(c => c.Dispose());
        Server.Dispose();
        Assert.Empty(Server.Violations);
        GC.SuppressFinalize(this);
    }
}
