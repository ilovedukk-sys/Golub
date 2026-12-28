using System.Collections.Concurrent;
using Golub.Client;
using Golub.TL.Api;

namespace Golub.Tests;

/// <summary>Клиент, подключённый к имитации аккаунта.</summary>
public abstract class TelegramFixture : ClientFixture
{
    private protected readonly FakeTelegram Telegram;
    private protected MemoryStorage Cache = new();
    private protected MemoryStorage Secrets = new();
    private protected MemoryFiles Files = new();
    private protected long MaxFilesSize = 1 << 30;
    private protected readonly ConcurrentQueue<string> Log = [];
    private protected readonly ClientTimings ClientTimings = new()
    {
        Gap = TimeSpan.FromMilliseconds(50),
        Retry = TimeSpan.FromMilliseconds(10),
        MaxRetry = TimeSpan.FromMilliseconds(200),
        Flush = TimeSpan.FromMilliseconds(20),
        Second = TimeSpan.FromMilliseconds(20),
    };
    readonly List<TelegramClient> _clients = [];

    protected TelegramFixture()
    {
        Telegram = new FakeTelegram(Server);
    }

    private protected async Task<TelegramClient> OpenAsync()
    {
        var client = await TelegramClient.OpenAsync(new TelegramOptions
        {
            Connection = NewOptions(),
            ApiHash = "hash",
            Cache = Cache,
            Secrets = Secrets,
            Files = Files,
            MaxFilesSize = MaxFilesSize,
            Timings = ClientTimings,
        });
        client.Events.Failed += Errors.Enqueue;
        client.Events.MessageAdded += (chat, message) => Log.Enqueue($"+{chat}/{message.Id()}");
        client.Events.MessageChanged += (chat, message) => Log.Enqueue($"~{chat}/{message.Id()}");
        client.Events.MessagesDeleted += (chat, ids) => Log.Enqueue($"-{chat}/{string.Join(",", ids)}");
        client.Events.OutgoingRemoved += (message, sent) => Log.Enqueue($"sent {message.Text} {sent?.Id()}");
        client.Events.SyncChanged += isSyncing => Log.Enqueue(isSyncing ? "sync" : "ready");
        client.Events.LoggedOut += reason => Log.Enqueue($"logout {reason}");
        lock (_clients)
            _clients.Add(client);
        return client;
    }

    /// <summary>Клиент, который уже вошёл и загрузил чаты.</summary>
    private protected async Task<TelegramClient> LogInAsync()
    {
        var client = await OpenAsync();
        await client.Login.SendCodeAsync("+7 (999) 000-00-00");
        Assert.IsType<LoggedInStep>(await client.Login.CheckCodeAsync(Telegram.Code));
        await Synced(client);
        return client;
    }

    /// <summary>Приложение закрыли и открыли снова.</summary>
    private protected async Task<TelegramClient> ReopenAsync(TelegramClient client)
    {
        await client.CloseAsync();
        return await OpenAsync();
    }

    /// <summary>
    /// Ждёт, пока клиент увидит то же, что хранит сервер. Кэш сообщений должен быть непрерывным:
    /// в нём ровно столько последних сообщений, сколько есть, и ни одного лишнего.
    /// </summary>
    private protected async Task Synced(TelegramClient client)
    {
        var difference = "";
        for (var i = 0; i < 1000; i++)
        {
            difference = Server.Locked(() => Difference(client));
            if (difference == null)
                return;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.Fail(difference + "\n" + string.Join("\n", Errors.Select(e => e.Message).Distinct().TakeLast(10)));
    }

    string Difference(TelegramClient client)
    {
        var expected = Telegram.Chats.Where(c => c.Top != null && !c.IsLeft && c.FolderId == 0)
            .OrderBy(c => c.PinOrder == 0).ThenBy(c => c.PinOrder).ThenByDescending(c => c.Top.Date())
            .Select(c => $"{c.Id} последнее {c.Top.Id()} «{Text(c.Top)}» непрочитано {c.Unread} упоминаний {c.UnreadMentions} прочитано {c.ReadInboxMaxId}/{c.ReadOutboxMaxId}{(c.IsMarkedUnread ? " отмечен" : "")}")
            .ToList();
        var actual = client.GetChats()
            .Select(c => $"{c.Id} последнее {c.LastMessage?.Id()} «{Text(c.LastMessage)}» непрочитано {c.UnreadCount} упоминаний {c.UnreadMentionsCount} прочитано {c.ReadInboxMaxId}/{c.ReadOutboxMaxId}{(c.IsMarkedUnread ? " отмечен" : "")}")
            .ToList();
        if (!expected.SequenceEqual(actual))
            return $"Список чатов\nна сервере:\n{string.Join("\n", expected)}\nу клиента:\n{string.Join("\n", actual)}";
        foreach (var chat in Telegram.Chats.Where(c => c.Top != null && !c.IsLeft))
        {
            var cached = client.GetCachedHistory(chat.Id, 1000).Messages.Select(m => $"{m.Id()} {Text(m)}").ToList();
            var latest = chat.Messages.Values.Reverse().Take(cached.Count).Select(m => $"{m.Id()} {Text(m)}").ToList();
            if (cached.Count == 0 || !cached.SequenceEqual(latest))
                return $"История {chat.Id}\nна сервере: {string.Join(", ", latest)}\nу клиента:  {string.Join(", ", cached)}";
        }
        return null;
    }

    /// <summary>Чат виден в списке. Настройки чата клиент помнит и тогда, когда переписки нет, поэтому одного GetChat мало.</summary>
    protected static bool IsListed(TelegramClient client, PeerId chat) => client.GetChats().Any(item => item.Id.Equals(chat));

    static string Text(MessageBase message) => (message as Message)?.MessageValue;

    public override void Dispose()
    {
        lock (_clients)
            foreach (var client in _clients)
                client.CloseAsync().Wait(TimeSpan.FromSeconds(10));
        base.Dispose();
        GC.SuppressFinalize(this);
    }
}
