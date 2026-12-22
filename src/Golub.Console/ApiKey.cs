using System.Reflection;

namespace Golub.ConsoleApp;

/// <summary>Ключ приложения с my.telegram.org. Он один на всех пользователей и к аккаунту доступа не даёт.</summary>
sealed record ApiKey(int ApiId, string ApiHash)
{
    /// <summary>Ключ, вшитый при сборке; null — собрано без него.</summary>
    public static ApiKey BuiltIn { get; } = Parse(Metadata("TelegramApiId"), Metadata("TelegramApiHash"));

    public static ApiKey Parse(string id, string hash)
    {
        id = id?.Trim();
        hash = hash?.Trim();
        return int.TryParse(id, out var number) && number > 0 && hash?.Length == 32 && hash.All(char.IsAsciiHexDigit) ? new ApiKey(number, hash) : null;
    }

    static string Metadata(string key) =>
        typeof(ApiKey).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value;
}
