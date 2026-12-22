using System.Text;
using Golub.ConsoleApp;

Console.OutputEncoding = Encoding.UTF8;
// Иначе Windows отдаёт ввод в старой кодировке консоли, и буквы, которых в ней нет, превращаются в «?».
if (OperatingSystem.IsWindows() && !Console.IsInputRedirected)
    Console.InputEncoding = Encoding.Unicode;
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    // Первое нажатие Ctrl+C закрывает клиент как положено, второе — немедленно.
    e.Cancel = !cancellation.IsCancellationRequested;
    cancellation.Cancel();
};
var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "Golub");
return await new ConsoleClient(new ConsoleTerminal(), folder).RunAsync(args, cancellation.Token);
