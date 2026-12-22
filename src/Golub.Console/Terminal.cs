using System.Text;

namespace Golub.ConsoleApp;

/// <summary>Ввод и вывод. В тестах вместо консоли — строки.</summary>
interface ITerminal
{
    TextWriter Output { get; }

    /// <returns>null — ввод закончился.</returns>
    Task<string> ReadLineAsync(CancellationToken cancellation);

    /// <summary>Читает пароль, не показывая его.</summary>
    Task<string> ReadSecretAsync(CancellationToken cancellation);

    /// <summary>Выводит чёрное на белом независимо от цветов консоли: иначе камера не распознает QR-код.</summary>
    void WriteBlackOnWhite(IEnumerable<string> lines);
}

sealed class ConsoleTerminal : ITerminal
{
    public TextWriter Output => Console.Out; // Console сам не даёт строкам из разных потоков смешаться

    // Чтение с консоли прервать нельзя, поэтому оно остаётся ждать в фоне.
    public Task<string> ReadLineAsync(CancellationToken cancellation) => Task.Run(Console.ReadLine, cancellation).WaitAsync(cancellation);

    public Task<string> ReadSecretAsync(CancellationToken cancellation) => Task.Run(ReadSecret, cancellation).WaitAsync(cancellation);

    static string ReadSecret()
    {
        if (Console.IsInputRedirected)
            return Console.ReadLine();
        var text = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            switch (key.Key)
            {
                case ConsoleKey.Enter:
                    Console.WriteLine();
                    return text.ToString();
                case ConsoleKey.Backspace:
                    if (text.Length > 0)
                        text.Length--;
                    break;
                default:
                    if (key.KeyChar != '\0')
                        text.Append(key.KeyChar);
                    break;
            }
        }
    }

    public void WriteBlackOnWhite(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            Console.BackgroundColor = ConsoleColor.White;
            Console.ForegroundColor = ConsoleColor.Black;
            Console.Write(line);
            Console.ResetColor();
            Console.WriteLine();
        }
    }
}
