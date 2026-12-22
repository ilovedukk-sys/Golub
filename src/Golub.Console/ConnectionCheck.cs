using System.Collections.Concurrent;
using System.Diagnostics;
using Golub.MTProto;
using Golub.TL.Api.Methods;

namespace Golub.ConsoleApp;

/// <summary>Проверка связи с каждым дата-центром. Аккаунт и api_id не нужны.</summary>
static class ConnectionCheck
{
    public static async Task<int> RunAsync(TextWriter output, ClientOptions options)
    {
        var store = new MemoryStore();
        options.Store = store;
        using var client = new MtpClient(options);
        client.Disconnected += error => output.WriteLine("    обрыв: " + error.Message);

        var failures = 0;
        foreach (var dc in DataCenter.Defaults(options.IsTest))
        {
            output.WriteLine($"Дата-центр {dc.Id}, {dc.Host}:{dc.Port}");
            var time = Stopwatch.StartNew();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            string result;
            try
            {
                var config = await client.CallAsync(dc.Id, new HelpGetConfig(), timeout.Token);
                result = $"help.getConfig: дата-центр {config.ThisDc}, адресов {config.DcOptions.Length}";
            }
            catch (RpcException e) when (e.Type == "CONNECTION_API_ID_INVALID")
            {
                result = "сервер попросил api_id, для проверки связи он не нужен";
            }
            catch (RpcException e)
            {
                // Без api_id сервер может отказать. Но и отказ пришёл зашифрованным, а это и проверялось.
                result = "сервер ответил ошибкой " + e.Error;
            }
            catch (OperationCanceledException)
            {
                failures++;
                output.WriteLine(store.Load(dc.Id) == null ? "    НЕТ: ключ не создан за 20 секунд" : "    НЕТ: ключ создан, но ответа на запрос нет");
                continue;
            }
            output.WriteLine($"    ДА: ключ создан, зашифрованный запрос прошёл за {time.Elapsed.TotalSeconds:0.0} с; {result}");
        }
        return failures == 0 ? 0 : 1;
    }

    /// <summary>Ключи только в памяти: проверке связи хранить их незачем.</summary>
    sealed class MemoryStore : IDcStateStore
    {
        readonly ConcurrentDictionary<int, DcState> _states = [];

        public int MainDc { get; set; }
        public DcState Load(int dcId) => _states.GetValueOrDefault(dcId);
        public void Save(DcState state) => _states[state.DcId] = state;
    }
}
