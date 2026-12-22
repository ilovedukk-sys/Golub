using System.Globalization;
using System.Text.Json;
using Golub.Client;
using Golub.MTProto;
using Golub.TL.Api;

namespace Golub.ConsoleApp;

/// <summary>Консольный клиент: им проверяется ядро на настоящих серверах, пока нет приложения для телефона.</summary>
sealed class ConsoleClient(ITerminal terminal, string folder)
{
    const string Usage = """
        Консольный клиент «Голубь»

          login [--qr]             войти по номеру телефона или по QR-коду
          chats [сколько]          список чатов
          read <чат> [сколько]     последние сообщения; прочитанными не отмечает
          send <чат> <текст>       отправить сообщение
          live [чат]               показывать новое; с чатом — ещё и писать в него
          logout                   выйти и стереть данные
          check                    проверить связь; аккаунт и api_id не нужны

        <чат> — номер из списка, @имя или начало названия. С ключом --test любая команда
        работает с тестовыми серверами Telegram: там отдельные аккаунты.
        """;

    readonly TextWriter _output = terminal.Output;

    /// <summary>Подменяется в тестах: сокеты, часы, интервалы.</summary>
    public Action<TelegramOptions> Configure = _ => { };

    public async Task<int> RunAsync(string[] args, CancellationToken cancellation)
    {
        var isTest = args.Contains("--test");
        args = [.. args.Where(a => a != "--test")];
        var home = isTest ? Path.Combine(folder, "test") : folder;
        try
        {
            switch (args)
            {
                case ["check"]:
                    var options = NewOptions(isTest);
                    Configure(options);
                    return await ConnectionCheck.RunAsync(_output, options.Connection);
                case ["login"] or ["login", "--qr"]:
                    return await WithClientAsync(home, isTest, client => LogInAsync(client, home, args.Length > 1, cancellation), cancellation);
                case ["chats"] or ["chats", _]:
                    return await WithAccountAsync(home, isTest, client => ShowChatsAsync(client, Count(args, 1, 20), cancellation), cancellation);
                case ["read", _] or ["read", _, _]:
                    return await WithAccountAsync(home, isTest, client => ReadAsync(client, args[1], Count(args, 2, 20), cancellation), cancellation);
                case ["send", _, _, ..]:
                    return await WithAccountAsync(home, isTest, client => SendAsync(client, args[1], string.Join(' ', args[2..]), cancellation), cancellation);
                case ["live"] or ["live", _]:
                    return await WithAccountAsync(home, isTest, client => LiveAsync(client, args.ElementAtOrDefault(1), cancellation), cancellation);
                case ["logout"]:
                    return await WithAccountAsync(home, isTest, client => LogOutAsync(client, cancellation), cancellation);
                default:
                    _output.WriteLine(Usage);
                    return 2;
            }
        }
        catch (UserException e)
        {
            _output.WriteLine(e.Message);
            return 1;
        }
        catch (RpcException e)
        {
            _output.WriteLine(Explain(e));
            return 1;
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
    }

    #region Запуск

    /// <summary>Ошибка, понятная без подробностей.</summary>
    sealed class UserException(string message) : Exception(message);

    static int Count(string[] args, int index, int byDefault)
    {
        if (args.Length <= index)
            return byDefault;
        return int.TryParse(args[index], out var count) && count is > 0 and <= 1000 ? count : throw new UserException("Количество — число от 1 до 1000");
    }

    static TelegramOptions NewOptions(bool isTest) => new()
    {
        Connection = new ClientOptions
        {
            DeviceModel = "PC",
            SystemVersion = Environment.OSVersion.VersionString,
            AppVersion = "0.1",
            SystemLanguage = "ru",
            Language = "ru",
            Sockets = new TcpSocketFactory(),
            Crypto = new DotNetCrypto(),
            IsTest = isTest,
        },
    };

    async Task<int> WithClientAsync(string home, bool isTest, Func<TelegramClient, Task<int>> run, CancellationToken cancellation)
    {
        var storage = new FileStorage(home);
        using var guard = Lock(home);
        var options = NewOptions(isTest);
        (options.Connection.ApiId, options.ApiHash) = await ApiKeyAsync(cancellation);
        options.Cache = options.Secrets = storage;
        Configure(options);
        var client = await TelegramClient.OpenAsync(options);
        client.Events.Failed += error => _output.WriteLine("  [" + (error is RpcException e ? e.Error : error.Message) + "]");
        try
        {
            return await run(client);
        }
        finally
        {
            await client.CloseAsync();
        }
    }

    Task<int> WithAccountAsync(string home, bool isTest, Func<TelegramClient, Task<int>> run, CancellationToken cancellation) =>
        WithClientAsync(home, isTest, async client =>
        {
            if (!client.IsLoggedIn)
                throw new UserException("Сначала войдите: login");
            await WaitForSyncAsync(client, cancellation);
            return await run(client);
        }, cancellation);

    // Две копии клиента с одним ключом затирали бы кэш друг друга.
    static FileStream Lock(string home)
    {
        try
        {
            return new FileStream(Path.Combine(home, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            throw new UserException("Клиент уже запущен в другом окне");
        }
    }

    async Task WaitForSyncAsync(TelegramClient client, CancellationToken cancellation)
    {
        for (var i = 0; client.IsLoggedIn && client.IsSyncing; i++)
        {
            if (i == 50)
                _output.WriteLine(client.IsConnected ? "Загружаю пропущенное…" : "Жду связи с сервером…");
            await Task.Delay(100, cancellation);
        }
        if (!client.IsLoggedIn)
            throw new UserException("Вход больше не действует: его завершили с другого устройства. Войдите снова: login");
    }

    string ApiKeyFile => Path.Combine(folder, "api.json");

    sealed record ApiKey(int ApiId, string ApiHash);

    async Task<(int Id, string Hash)> ApiKeyAsync(CancellationToken cancellation)
    {
        var storage = new FileStorage(folder);
        if (await storage.ReadAsync("api.json") is { } saved)
        {
            var key = JsonSerializer.Deserialize<ApiKey>(saved);
            return (key.ApiId, key.ApiHash);
        }
        _output.WriteLine($"""
            Нужны api_id и api_hash вашего приложения: https://my.telegram.org → API development tools.
            Они сохранятся на этом компьютере, в файле {ApiKeyFile}
            """);
        int id;
        while (!int.TryParse(await AskAsync("api_id: ", cancellation), out id))
            _output.WriteLine("api_id — это число");
        var hash = await AskAsync("api_hash: ", cancellation);
        await storage.ReplaceAsync("api.json", JsonSerializer.SerializeToUtf8Bytes(new ApiKey(id, hash)));
        return (id, hash);
    }

    async Task<string> AskAsync(string question, CancellationToken cancellation, bool isSecret = false)
    {
        _output.Write(question);
        var answer = isSecret ? await terminal.ReadSecretAsync(cancellation) : await terminal.ReadLineAsync(cancellation);
        return answer == null ? throw new UserException("Ввод закончился") : isSecret ? answer : answer.Trim();
    }

    string Explain(RpcException e) => e.Type switch
    {
        "FLOOD_WAIT" or "FLOOD_PREMIUM_WAIT" => $"Слишком много попыток. Сервер просит подождать {TimeSpan.FromSeconds(e.Parameter)}.",
        "API_ID_INVALID" or "API_ID_PUBLISHED_FLOOD" => $"Сервер не принимает api_id или api_hash ({e.Error}). Проверьте их, удалите файл {ApiKeyFile} и войдите снова.",
        "PHONE_NUMBER_INVALID" => "Такого номера не бывает. Введите его с кодом страны.",
        "PHONE_NUMBER_BANNED" => "Этот номер заблокирован в Telegram.",
        "PHONE_CODE_INVALID" => "Неверный код.",
        "PHONE_CODE_EXPIRED" => "Код устарел. Начните вход сначала.",
        "PASSWORD_HASH_INVALID" => "Неверный пароль.",
        "USERNAME_NOT_OCCUPIED" or "USERNAME_INVALID" => "Такого имени пользователя нет.",
        "CHAT_WRITE_FORBIDDEN" => "Писать в этот чат нельзя.",
        _ => "Ошибка сервера: " + e.Error,
    };

    #endregion

    #region Вход

    async Task<int> LogInAsync(TelegramClient client, string home, bool isQr, CancellationToken cancellation)
    {
        if (client.IsLoggedIn)
            throw new UserException($"Вход уже выполнен: {client.GetTitle(PeerId.User(client.Self.Id))}. Чтобы сменить аккаунт, сначала выйдите: logout");
        var login = client.Login;
        var step = isQr
            ? await login.ScanQrAsync(ShowQr, cancellation)
            : await RetryAsync(async () => await login.SendCodeAsync(await AskAsync("Номер телефона с кодом страны: ", cancellation), cancellation));
        while (true)
        {
            switch (step)
            {
                case LoggedInStep done:
                    _output.WriteLine("Вход выполнен: " + client.GetTitle(PeerId.User(done.Self.Id)));
                    _output.WriteLine("Ключ аккаунта хранится в папке " + home + ". Никому её не передавайте.");
                    return 0;
                case CodeStep code:
                    _output.WriteLine(Describe(code));
                    step = await RetryAsync(async () =>
                    {
                        var answer = await AskAsync(code.Next == null ? "Код: " : "Код (пустая строка — прислать другим способом): ", cancellation);
                        return answer == "" && code.Next != null ? await login.ResendCodeAsync(cancellation) : await login.CheckCodeAsync(answer, cancellation);
                    });
                    break;
                case EmailStep:
                    _output.WriteLine("Сервер требует привязать к аккаунту почту: на неё будут приходить коды входа.");
                    step = await RetryAsync(async () => await login.SetEmailAsync(await AskAsync("Адрес почты: ", cancellation), cancellation));
                    break;
                case EmailCodeStep email:
                    _output.WriteLine($"Код отправлен на {email.Pattern}");
                    step = await RetryAsync(async () => await login.CheckEmailCodeAsync(await AskAsync("Код из письма: ", cancellation), cancellation));
                    break;
                case PasswordStep password:
                    _output.WriteLine("Аккаунт защищён облачным паролем." + (string.IsNullOrEmpty(password.Hint) ? "" : " Подсказка: " + password.Hint));
                    step = await RetryAsync(async () => await login.CheckPasswordAsync(await AskAsync("Пароль: ", cancellation, isSecret: true), cancellation));
                    break;
                case LoginImpossibleStep { Problem: LoginProblem.NotRegistered }:
                    throw new UserException("Аккаунта с этим номером нет. Создайте его в официальном приложении: здесь регистрации нет.");
                default:
                    throw new UserException("Для этого номера сервер требует оплату кода. Войдите по QR-коду: login --qr");
            }
        }
    }

    // Ошибку ввода можно исправить, остальные прерывают вход.
    async Task<LoginStep> RetryAsync(Func<Task<LoginStep>> action)
    {
        while (true)
        {
            try
            {
                return await action();
            }
            catch (RpcException e) when (e.Type is "PHONE_NUMBER_INVALID" or "PHONE_CODE_INVALID" or "PHONE_CODE_EMPTY" or "PASSWORD_HASH_INVALID"
                or "EMAIL_INVALID" or "EMAIL_NOT_ALLOWED" or "CODE_INVALID" or "EMAIL_VERIFY_EXPIRED")
            {
                _output.WriteLine(Explain(e));
            }
        }
    }

    static string Describe(CodeStep code)
    {
        var length = code.Length == 0 ? "" : $", цифр: {code.Length}";
        return code.Kind switch
        {
            CodeKind.App => "Код отправлен в Telegram на другом устройстве" + length,
            CodeKind.Sms => "Код отправлен в SMS" + length,
            CodeKind.Call => "Код продиктуют по телефону" + length,
            CodeKind.FlashCall => $"Сейчас позвонят. Код — весь номер звонящего, он выглядит так: {code.Hint}",
            CodeKind.MissedCall => $"Сейчас позвонят с номера {code.Hint}… Код — его последние цифры{length}",
            CodeKind.Email => $"Код отправлен на почту {code.Hint}{length}",
            CodeKind.Fragment => $"Код показан на {code.Hint}",
            CodeKind.SmsWord => $"Код — слово из SMS, начинается с «{code.Hint}»",
            CodeKind.SmsPhrase => $"Код — фраза из SMS, начинается с «{code.Hint}»",
            _ => "Сервер выбрал способ, доступный только официальным приложениям. Запросите код другим способом",
        };
    }

    void ShowQr(string link)
    {
        const int margin = 4;
        var code = QrCode.Create(link);
        bool IsDark(int x, int y) => x >= 0 && y >= 0 && x < code.Size && y < code.Size && code[x, y];
        // Знакоместо вдвое выше своей ширины, поэтому в нём помещаются два модуля.
        var lines = Enumerable.Range(0, (code.Size + 2 * margin + 1) / 2).Select(row => string.Concat(
            Enumerable.Range(-margin, code.Size + 2 * margin).Select(x => (IsDark(x, 2 * row - margin), IsDark(x, 2 * row + 1 - margin)) switch
            {
                (true, true) => '█',
                (true, false) => '▀',
                (false, true) => '▄',
                _ => ' ',
            })));
        _output.WriteLine();
        terminal.WriteBlackOnWhite(lines);
        _output.WriteLine("В Telegram на телефоне: Настройки → Устройства → Подключить устройство. Код обновляется каждые полминуты.");
    }

    async Task<int> LogOutAsync(TelegramClient client, CancellationToken cancellation)
    {
        await client.LogOutAsync(cancellation);
        _output.WriteLine("Вы вышли, данные аккаунта стёрты. api_id остался в файле " + ApiKeyFile);
        return 0;
    }

    #endregion

    #region Чаты

    static async Task<IReadOnlyList<ChatItem>> LoadChatsAsync(TelegramClient client, int count, CancellationToken cancellation)
    {
        while (client.GetChats().Count < count && await client.LoadMoreChatsAsync(0, cancellation)) { }
        return client.GetChats();
    }

    async Task<int> ShowChatsAsync(TelegramClient client, int count, CancellationToken cancellation)
    {
        var chats = await LoadChatsAsync(client, count, cancellation);
        foreach (var chat in chats.Take(count))
        {
            var marks = (chat.IsPinned ? "📌" : "") + (chat.UnreadCount > 0 ? $" ({chat.UnreadCount})" : chat.IsMarkedUnread ? " (•)" : "") + (chat.UnreadMentionsCount > 0 ? " @" : "");
            _output.WriteLine($"{chat.Id,15}  {Title(client, chat.Id)}{marks}");
            _output.WriteLine($"{"",15}  {(chat.LastMessage == null ? "" : Line(client, chat.LastMessage, 60))}");
        }
        return 0;
    }

    async Task<PeerId> FindChatAsync(TelegramClient client, string text, CancellationToken cancellation)
    {
        if (text.StartsWith('@'))
            return await client.ResolveUsernameAsync(text, cancellation);
        if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
        {
            var byNumber = client.GetChats().Where(c => c.Id.Value == number).Select(c => c.Id).ToList();
            if (byNumber.Count > 0)
                return byNumber[0];
        }
        var found = (await LoadChatsAsync(client, 100, cancellation))
            .Where(c => Title(client, c.Id).StartsWith(text, StringComparison.CurrentCultureIgnoreCase) || c.Id.ToString() == text).ToList();
        return found.Count switch
        {
            1 => found[0].Id,
            0 => throw new UserException($"Чат «{text}» не найден. Список: chats 100"),
            _ => throw new UserException("Подходит несколько чатов, укажите номер:\n" + string.Join("\n", found.Select(c => $"{c.Id,15}  {Title(client, c.Id)}"))),
        };
    }

    async Task<int> ReadAsync(TelegramClient client, string text, int count, CancellationToken cancellation)
    {
        await ShowHistoryAsync(client, await FindChatAsync(client, text, cancellation), count, cancellation);
        return 0;
    }

    async Task<int> ShowHistoryAsync(TelegramClient client, PeerId chat, int count, CancellationToken cancellation)
    {
        List<MessageBase> messages = [];
        while (messages.Count < count)
        {
            var before = messages.Count == 0 ? 0 : messages[^1].Id();
            var page = await client.GetHistoryAsync(chat, before, Math.Min(100, count - messages.Count), cancellation);
            messages.AddRange(page.Messages);
            if (page.HasStart || page.Messages.Length == 0)
                break;
        }
        _output.WriteLine($"— {Title(client, chat)} —");
        foreach (var message in Enumerable.Reverse(messages))
            _output.WriteLine(Line(client, message));
        return messages.Count == 0 ? 0 : messages[0].Id();
    }

    async Task<int> SendAsync(TelegramClient client, string text, string message, CancellationToken cancellation)
    {
        var chat = await FindChatAsync(client, text, cancellation);
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        OutgoingMessage sent = null;
        client.Events.OutgoingRemoved += (m, _) => { if (m == Volatile.Read(ref sent)) result.TrySetResult(null); };
        client.Events.OutgoingChanged += m => { if (m.Error != null && m == Volatile.Read(ref sent)) result.TrySetResult(m.Error); };
        Volatile.Write(ref sent, client.SendMessage(chat, message));
        // Ответ мог прийти раньше, чем стало известно, чего ждать.
        if (sent.Error != null || client.GetOutgoing(chat).All(m => m != sent))
            result.TrySetResult(sent.Error);
        var error = await result.Task.WaitAsync(cancellation);
        if (error != null)
        {
            client.Cancel(sent);
            throw new UserException("Не отправлено: " + error);
        }
        _output.WriteLine($"Отправлено: {Title(client, chat)}");
        return 0;
    }

    async Task<int> LiveAsync(TelegramClient client, string text, CancellationToken cancellation)
    {
        await LoadChatsAsync(client, 20, cancellation);
        var open = default(PeerId);
        if (text != null)
        {
            open = await FindChatAsync(client, text, cancellation);
            client.OpenChat(open);
            var last = await ShowHistoryAsync(client, open, 10, cancellation);
            if (last != 0)
                client.MarkRead(open, last);
        }

        string Where(PeerId chat) => chat == open ? "" : $"[{Title(client, chat)}] ";
        client.Events.MessageAdded += (chat, message) =>
        {
            _output.WriteLine(Where(chat) + Line(client, message));
            if (chat == open && !message.IsOutgoing())
                client.MarkRead(chat, message.Id());
        };
        client.Events.MessageChanged += (chat, message) => _output.WriteLine($"{Where(chat)}изменено: {Line(client, message)}");
        client.Events.MessagesDeleted += (chat, ids) => _output.WriteLine($"{Where(chat)}удалено сообщений: {ids.Length}");
        client.Events.OutgoingChanged += m => { if (m.Error != null) _output.WriteLine($"{Where(m.Chat)}не отправлено «{m.Text}»: {m.Error}"); };
        client.Events.ConnectionChanged += isConnected => _output.WriteLine(isConnected ? "  [связь есть]" : "  [связь прервалась]");
        var isOver = new TaskCompletionSource<string>();
        client.Events.LoggedOut += _ => isOver.TrySetResult("Вход больше не действует. Войдите снова: login");
        client.Events.Notice += notice => _output.WriteLine("  [Telegram] " + notice.Message);

        _output.WriteLine(open.IsEmpty ? "Показываю новые сообщения. Выход — Ctrl+C." : "Введите сообщение и нажмите Enter. Выход — Ctrl+C.");
        while (true)
        {
            var reading = terminal.ReadLineAsync(cancellation);
            string line;
            try
            {
                if (await Task.WhenAny(reading, isOver.Task) == isOver.Task)
                    throw new UserException(await isOver.Task);
                line = await reading;
            }
            catch (OperationCanceledException)
            {
                return 0;
            }
            if (line == null)
                return 0;
            if (!open.IsEmpty && !string.IsNullOrWhiteSpace(line))
                client.SendMessage(open, line);
        }
    }

    #endregion

    #region Текст

    static string Title(TelegramClient client, PeerId id) => client.GetTitle(id) switch
    {
        null => "Неизвестный " + id,
        "" => "Удалённый аккаунт",
        var title => title,
    };

    static string Line(TelegramClient client, MessageBase message, int maxLength = int.MaxValue)
    {
        var time = DateTimeOffset.FromUnixTimeSeconds(message.Date()).ToLocalTime();
        var date = time.Date == DateTime.Today ? time.ToString("HH:mm") : time.ToString("dd.MM.yy HH:mm");
        var author = message.IsOutgoing() ? "Вы" : Title(client, message.Author(client.Self.Id));
        var text = Text(message);
        if (maxLength != int.MaxValue)
            text = text.ReplaceLineEndings(" ");
        return $"{date} {author}: {(text.Length > maxLength ? text[..maxLength] + "…" : text)}";
    }

    static string Text(MessageBase message)
    {
        if (message is MessageService service)
            return $"[{service.Action.GetType().Name.Replace("MessageAction", "")}]";
        if (message is not Message ordinary)
            return "[пустое]";
        var media = ordinary.Media switch
        {
            null or MessageMediaEmpty or MessageMediaWebPage => "",
            MessageMediaPhoto => "[фото] ",
            MessageMediaDocument => "[файл] ",
            MessageMediaGeo or MessageMediaGeoLive or MessageMediaVenue => "[место] ",
            MessageMediaContact => "[контакт] ",
            MessageMediaPoll => "[опрос] ",
            _ => "[не поддерживается] ",
        };
        return media + ordinary.MessageValue;
    }

    #endregion
}
