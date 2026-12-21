using System.Diagnostics;
using Golub.ConsoleApp;
using Golub.MTProto;
using Golub.TL.Api.Methods;

if (args is not ["check"] and not ["check", "--test"])
{
    Console.WriteLine("""
        Проверка связи с настоящими серверами Telegram. Аккаунт и api_id не нужны.

          check          рабочие серверы
          check --test   тестовые серверы
        """);
    return 2;
}

var isTest = args.Length == 2;
var store = new MemoryStore();
using var client = new MtpClient(new ClientOptions
{
    DeviceModel = "PC",
    SystemVersion = Environment.OSVersion.VersionString,
    AppVersion = "0.1",
    SystemLanguage = "ru",
    Language = "ru",
    Sockets = new TcpSocketFactory(),
    Crypto = new DotNetCrypto(),
    Store = store,
    IsTest = isTest,
});
client.Disconnected += error => Console.WriteLine("    обрыв: " + error.Message);

var failures = 0;
foreach (var dc in DataCenter.Defaults(isTest))
{
    Console.WriteLine($"Дата-центр {dc.Id}, {dc.Host}:{dc.Port}");
    var time = Stopwatch.StartNew();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
    string result;
    try
    {
        var config = await client.CallAsync(dc.Id, new HelpGetConfig(), timeout.Token);
        result = $"help.getConfig: дата-центр {config.ThisDc}, адресов {config.DcOptions.Length}";
    }
    catch (RpcException e)
    {
        // Без api_id сервер может отказать. Но и отказ пришёл зашифрованным, а это и проверялось.
        result = "сервер ответил ошибкой " + e.Error;
    }
    catch (OperationCanceledException)
    {
        failures++;
        Console.WriteLine(store.Load(dc.Id) == null ? "    НЕТ: ключ не создан за 20 секунд" : "    НЕТ: ключ создан, но ответа на запрос нет");
        continue;
    }
    Console.WriteLine($"    ДА: ключ создан, зашифрованный запрос прошёл за {time.Elapsed.TotalSeconds:0.0} с; {result}");
}
return failures == 0 ? 0 : 1;
