using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Golub.Client;
using Golub.MTProto;
using Golub.TL.Api;

namespace Golub.ConsoleApp;

/// <summary>Консольный клиент: им проверяется ядро на настоящих серверах, пока нет приложения для телефона.</summary>
sealed class ConsoleClient(ITerminal terminal, string folder)
{
    const string Usage = """
        Консольный клиент «Голубь». Без команды — вход и чаты в одном окне.

          login [--qr]             войти по номеру телефона или по QR-коду
          chats [сколько]          список чатов
          read <чат> [сколько]     последние сообщения; прочитанными не отмечает
          send <чат> <текст>       отправить сообщение
          photo <чат> <путь> [подпись]   отправить фото
          file <чат> <путь> [подпись]    отправить файл без сжатия
          save <чат> <номер> [папка]     скачать фото или файл; номер — из списка сообщений
          live [чат]               показывать новое; с чатом — ещё и писать в него
          logout                   выйти и стереть данные
          check                    проверить связь; аккаунт и api_id не нужны

        <чат> — номер из списка, @имя или начало названия. С ключом --test любая команда
        работает с тестовыми серверами Telegram: там отдельные аккаунты.
        """;

    readonly TextWriter _output = terminal.Output;

    /// <summary>Подменяется в тестах: сокеты, часы, интервалы.</summary>
    public Action<TelegramOptions> Configure = _ => { };

    public ApiKey BuiltInKey = ApiKey.BuiltIn;

    public async Task<int> RunAsync(string[] args, CancellationToken cancellation)
    {
        var isTest = args.Contains("--test");
        args = [.. args.Where(a => a != "--test")];
        var home = isTest ? Path.Combine(folder, "test") : folder;
        try
        {
            switch (args)
            {
                case []:
                    return await WithClientAsync(home, isTest, client => TalkAsync(client, home, cancellation), cancellation);
                case ["check"]:
                    var options = NewOptions(isTest);
                    Configure(options);
                    return await ConnectionCheck.RunAsync(_output, options.Connection);
                case ["login"] or ["login", "--qr"]:
                    return await WithClientAsync(home, isTest, client => LogInAsync(client, home, args.Length > 1, cancellation), cancellation);
                default:
                    var command = CommandOf(args, false, cancellation);
                    if (command != null)
                        return await WithClientAsync(home, isTest, client => RunAsync(client, command, cancellation), cancellation);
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

    /// <summary>Команды, которым нужен аккаунт.</summary>
    /// <returns>null — такой команды нет.</returns>
    Func<TelegramClient, Task<int>> CommandOf(string[] args, bool isTalk, CancellationToken cancellation) => args switch
    {
        ["chats"] or ["chats", _] => client => ShowChatsAsync(client, Count(args, 1, 20), cancellation),
        ["read", _] or ["read", _, _] => client => ReadAsync(client, args[1], Count(args, 2, 20), cancellation),
        ["send", _, _, ..] => client => SendAsync(client, args[1], string.Join(' ', args[2..]), cancellation),
        ["photo" or "file", _, _, ..] => client => SendFileAsync(client, args[1], args[2], string.Join(' ', args[3..]), args[0] == "photo", cancellation),
        ["save", _, _] or ["save", _, _, _] => client => SaveAsync(client, args[1], args[2], args.ElementAtOrDefault(3) ?? ".", cancellation),
        ["live"] or ["live", _] => client => LiveAsync(client, args.ElementAtOrDefault(1), isTalk, cancellation),
        ["logout"] => client => LogOutAsync(client, cancellation),
        _ => null,
    };

    async Task<int> RunAsync(TelegramClient client, Func<TelegramClient, Task<int>> command, CancellationToken cancellation)
    {
        if (!client.IsLoggedIn)
            throw new UserException("Сначала войдите: login");
        await WaitForSyncAsync(client, cancellation);
        return await command(client);
    }

    #region Одно окно

    /// <summary>Как в приложении: сначала вход, затем чаты. После выхода снова предлагает войти.</summary>
    async Task<int> TalkAsync(TelegramClient client, string home, CancellationToken cancellation)
    {
        var isNew = true;
        while (true)
        {
            try
            {
                if (!client.IsLoggedIn)
                {
                    await LogInAsync(client, home, false, cancellation);
                    isNew = true;
                }
                if (isNew)
                {
                    isNew = false;
                    await RunAsync(client, CommandOf(["chats", "10"], true, cancellation), cancellation);
                    _output.WriteLine("\nКоманды: chats, read <чат>, send <чат> <текст>, photo и file <чат> <путь>, save <чат> <номер>, live [чат], logout, exit");
                }
                _output.Write("> ");
                var line = await terminal.ReadLineAsync(cancellation);
                var args = Split(line ?? "exit");
                if (args is ["exit"])
                    return 0;
                if (args.Length == 0)
                    continue;
                var command = CommandOf(args, true, cancellation);
                if (command == null)
                    _output.WriteLine("Нет такой команды. Есть: chats, read, send, photo, file, save, live, logout, exit. Название чата из нескольких слов возьмите в кавычки.");
                else
                    await RunAsync(client, command, cancellation);
            }
            catch (UserException e) when (e is not EndOfInputException)
            {
                _output.WriteLine(e.Message);
            }
            catch (RpcException e)
            {
                _output.WriteLine(Explain(e));
            }
        }
    }

    /// <summary>Делит строку на слова; текст в кавычках — одно слово.</summary>
    internal static string[] Split(string line)
    {
        List<string> words = [];
        for (var i = 0; i < line.Length;)
        {
            if (char.IsWhiteSpace(line[i]))
            {
                i++;
                continue;
            }
            // Кавычка внутри слова или без пары — обычный символ.
            var isQuoted = line[i] == '"' && line.IndexOf('"', i + 1) > 0;
            var start = isQuoted ? i + 1 : i;
            var end = isQuoted ? line.IndexOf('"', start) : start;
            while (!isQuoted && end < line.Length && !char.IsWhiteSpace(line[end]))
                end++;
            words.Add(line[start..end]);
            i = isQuoted ? end + 1 : end;
        }
        return [.. words];
    }

    #endregion

    #region Запуск

    /// <summary>Ошибка, понятная без подробностей.</summary>
    class UserException(string message) : Exception(message);

    sealed class EndOfInputException() : UserException("Ввод закончился");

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
        options.Files = new FileStorage(Path.Combine(home, "files"));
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

    async Task<(int Id, string Hash)> ApiKeyAsync(CancellationToken cancellation)
    {
        if (BuiltInKey != null)
            return (BuiltInKey.ApiId, BuiltInKey.ApiHash);
        var storage = new FileStorage(folder);
        if (await storage.ReadAsync("api.json") is { } saved)
        {
            var key = JsonSerializer.Deserialize<ApiKey>(saved);
            return (key.ApiId, key.ApiHash);
        }
        _output.WriteLine($"""
            Программа собрана без ключей приложения, поэтому введите их один раз.
            Их выдаёт https://my.telegram.org → API development tools. Они сохранятся в файле {ApiKeyFile}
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
        return answer == null ? throw new EndOfInputException() : isSecret ? answer : answer.Trim();
    }

    string Explain(RpcException e) => e.Type switch
    {
        "FLOOD_WAIT" or "FLOOD_PREMIUM_WAIT" => $"Слишком много попыток. Сервер просит подождать {TimeSpan.FromSeconds(e.Parameter)}.",
        "API_ID_INVALID" or "API_ID_PUBLISHED_FLOOD" when BuiltInKey != null =>
            $"Сервер не принимает ключи, вшитые при сборке ({e.Error}). Проверьте TELEGRAM_API_ID и TELEGRAM_API_HASH и соберите программу заново.",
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
        Task<LoginStep> AskPhoneAsync() =>
            RetryAsync(async () => await login.SendCodeAsync(await AskAsync("Номер телефона с кодом страны: ", cancellation), cancellation));
        var step = isQr ? await login.ScanQrAsync(ShowQr, cancellation) : await AskPhoneAsync();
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
                    _output.WriteLine((code.Next == null ? "" : "Пустая строка — прислать код другим способом. ") + "0 — изменить номер.");
                    step = await RetryAsync(async () =>
                    {
                        var answer = await AskAsync("Код: ", cancellation);
                        return answer == "0" ? null
                            : answer == "" && code.Next != null ? await login.ResendCodeAsync(cancellation) : await login.CheckCodeAsync(answer, cancellation);
                    });
                    if (step != null)
                        break;
                    try
                    {
                        await login.CancelCodeAsync(cancellation);
                    }
                    catch (RpcException)
                    {
                        // Код уже устарел, отменять нечего.
                    }
                    step = await AskPhoneAsync();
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
        _output.WriteLine("Вы вышли, данные аккаунта стёрты." + (BuiltInKey == null ? " api_id остался в файле " + ApiKeyFile : ""));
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
        return await WaitSentAsync(client, client.SendMessage(chat, message), cancellation);
    }

    async Task<int> WaitSentAsync(TelegramClient client, OutgoingMessage sent, CancellationToken cancellation)
    {
        var percent = new Percent(_output);
        while (sent.Error == null && client.GetOutgoing(sent.Chat).Contains(sent))
        {
            if (sent.File != null)
                percent.Show(sent.File.Uploaded, sent.File.Size);
            await Task.Delay(50, cancellation);
        }
        if (sent.Error != null)
        {
            client.Cancel(sent);
            throw new UserException("Не отправлено: " + sent.Error);
        }
        _output.WriteLine($"Отправлено: {Title(client, sent.Chat)}");
        return 0;
    }

    async Task<int> SendFileAsync(TelegramClient client, string text, string path, string caption, bool isPhoto, CancellationToken cancellation)
    {
        if (!File.Exists(path))
            throw new UserException("Файла нет: " + path);
        var chat = await FindChatAsync(client, text, cancellation);
        OutgoingMessage sent;
        try
        {
            await using var content = File.OpenRead(path);
            sent = await client.SendFileAsync(chat, content, Path.GetFileName(path), MimeType(path), isPhoto, caption, cancellation: cancellation);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new UserException("Не удалось отправить: " + e.Message);
        }
        return await WaitSentAsync(client, sent, cancellation);
    }

    async Task<int> SaveAsync(TelegramClient client, string text, string number, string folder, CancellationToken cancellation)
    {
        if (!int.TryParse(number, out var id) || id <= 0)
            throw new UserException("Номер сообщения — число после знака №");
        var chat = await FindChatAsync(client, text, cancellation);
        // Сообщение с номером id — первое из тех, что старше следующего номера.
        var message = (await client.GetHistoryAsync(chat, id + 1, 1, cancellation)).Messages.FirstOrDefault(m => m.Id() == id);
        var file = RemoteFile.Of(message) ?? throw new UserException($"В чате «{Title(client, chat)}» нет сообщения №{id} с фото или файлом");
        var percent = new Percent(_output);
        try
        {
            await using var content = await client.OpenFileAsync(file, new Progress(loaded => percent.Show(loaded, file.Size)), cancellation);
            Directory.CreateDirectory(folder);
            var path = FreePath(folder, SafeName(file, id));
            await using (var copy = new FileStream(path, FileMode.CreateNew))
                await content.CopyToAsync(copy, cancellation);
            _output.WriteLine("Сохранено: " + Path.GetFullPath(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new UserException("Не удалось скачать: " + e.Message);
        }
        return 0;
    }

    // Имя придумал отправитель: в нём могут быть «..\», двоеточия и другие опасные знаки.
    internal static string SafeName(RemoteFile file, int messageId)
    {
        var name = file.Name?.Split('/', '\\')[^1] ?? "";
        name = string.Concat(name.Select(c => char.IsControl(c) || "<>:\"|?*".Contains(c) ? '_' : c)).Trim().TrimEnd('.');
        if (name.Trim('.') == "")
            return $"{messageId}{(file.MimeType == "image/jpeg" ? ".jpg" : "")}";
        // В Windows эти имена означают устройства, даже с расширением.
        var isDevice = Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM\d|LPT\d)\s*(\.|$)", RegexOptions.IgnoreCase);
        return isDevice ? "_" + name : name;
    }

    static string FreePath(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        for (var i = 2; File.Exists(path); i++)
            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
        return path;
    }

    static string MimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".mp4" => "video/mp4",
        ".mp3" => "audio/mpeg",
        ".pdf" => "application/pdf",
        ".txt" => "text/plain",
        ".zip" => "application/zip",
        _ => "application/octet-stream",
    };

    /// <summary>В отличие от System.Progress сообщает сразу, а не через очередь.</summary>
    sealed class Progress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    /// <summary>Ход загрузки. Пишет не чаще чем раз в 10 %.</summary>
    sealed class Percent(TextWriter output)
    {
        int _shown;

        public void Show(long done, long total)
        {
            var percent = total == 0 ? 0 : (int)(done * 100 / total) / 10 * 10;
            if (percent <= _shown || percent == 100)
                return;
            _shown = percent;
            output.WriteLine($"  {percent} %");
        }
    }

    /// <param name="isTalk">Программа работает в одном окне: пустая строка возвращает к командам.</param>
    async Task<int> LiveAsync(TelegramClient client, string text, bool isTalk, CancellationToken cancellation)
    {
        var isShown = true;
        void Show(string line)
        {
            if (isShown)
                _output.WriteLine(line);
        }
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
            Show(Where(chat) + Line(client, message));
            if (isShown && chat == open && !message.IsOutgoing())
                client.MarkRead(chat, message.Id());
        };
        client.Events.MessageChanged += (chat, message) => Show($"{Where(chat)}изменено: {Line(client, message)}");
        client.Events.MessagesDeleted += (chat, ids) => Show($"{Where(chat)}удалено сообщений: {ids.Length}");
        client.Events.OutgoingChanged += m => { if (m.Error != null) Show($"{Where(m.Chat)}не отправлено «{m.Text}»: {m.Error}"); };
        client.Events.ConnectionChanged += isConnected => Show(isConnected ? "  [связь есть]" : "  [связь прервалась]");
        var isOver = new TaskCompletionSource<string>();
        client.Events.LoggedOut += _ => isOver.TrySetResult("Вход больше не действует. Войдите снова: login");
        client.Events.Notice += notice => Show("  [Telegram] " + notice.Message);

        _output.WriteLine((open.IsEmpty ? "Показываю новые сообщения. " : "Введите сообщение и нажмите Enter. ")
            + (isTalk ? "Пустая строка — назад к командам." : "Выход — Ctrl+C."));
        try
        {
            while (true)
            {
                var reading = terminal.ReadLineAsync(cancellation);
                if (await Task.WhenAny(reading, isOver.Task) == isOver.Task)
                    throw new UserException(await isOver.Task);
                var line = await reading;
                if (line == null || isTalk && string.IsNullOrWhiteSpace(line))
                    return 0;
                if (!open.IsEmpty && !string.IsNullOrWhiteSpace(line))
                    client.SendMessage(open, line);
            }
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        finally
        {
            await FinishSendingAsync(client, open);
            isShown = false;
            client.CloseChat();
        }
    }

    // Программу могут закрыть сразу после последнего сообщения.
    async Task FinishSendingAsync(TelegramClient client, PeerId chat)
    {
        bool IsSending() => client.IsLoggedIn && client.GetOutgoing(chat).Any(m => m.Error == null);
        for (var i = 0; i < 100 && IsSending(); i++)
            await Task.Delay(50);
        if (IsSending())
            _output.WriteLine("Последнее сообщение ещё не отправлено: оно уйдёт, когда появится связь.");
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
            MessageMediaPhoto => $"[фото №{message.Id()}] ",
            MessageMediaDocument when RemoteFile.Of(message) is { } file => $"[файл {(file.Name == null ? "" : $"«{file.Name}», ")}{SizeText(file.Size)}, №{message.Id()}] ",
            MessageMediaGeo or MessageMediaGeoLive or MessageMediaVenue => "[место] ",
            MessageMediaContact => "[контакт] ",
            MessageMediaPoll => "[опрос] ",
            _ => "[не поддерживается] ",
        };
        return media + ordinary.MessageValue;
    }

    static string SizeText(long size) => size switch
    {
        < 1024 => size + " Б",
        < 1024 * 1024 => (size / 1024.0).ToString("0.#") + " КБ",
        _ => (size / 1024.0 / 1024).ToString("0.#") + " МБ",
    };

    #endregion
}
