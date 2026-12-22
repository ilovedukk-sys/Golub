using System.Collections.Concurrent;
using System.Threading.Channels;
using Golub.Client;
using Golub.ConsoleApp;
using Golub.Screens;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

public class ConsoleTests : TelegramFixture
{
    readonly string _folder = Path.Combine(Path.GetTempPath(), "golub-" + Guid.NewGuid().ToString("N"));
    readonly PeerId _anna;

    public ConsoleTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        Telegram.Receive(_anna, "первое");
        Telegram.Receive(Telegram.AddGroup(201, "Группа"), "привет всем");
    }

    /// <summary>Ввод подаётся строками; null внутри вывода не бывает, поэтому конец ввода — закрытый канал.</summary>
    sealed class TestTerminal : ITerminal
    {
        readonly StringWriter _writer = new();
        readonly System.Threading.Channels.Channel<string> _input = System.Threading.Channels.Channel.CreateUnbounded<string>();

        public TestTerminal() => Output = TextWriter.Synchronized(_writer);

        public TextWriter Output { get; }
        public ConcurrentQueue<string[]> Pictures { get; } = [];
        public string Text { get { lock (Output) return _writer.ToString(); } }

        public void Type(params string[] lines)
        {
            foreach (var line in lines)
                _input.Writer.TryWrite(line);
        }

        public void End() => _input.Writer.TryComplete();

        public async Task<string> ReadLineAsync(CancellationToken cancellation)
        {
            try
            {
                return await _input.Reader.ReadAsync(cancellation);
            }
            catch (ChannelClosedException)
            {
                return null;
            }
        }

        public Task<string> ReadSecretAsync(CancellationToken cancellation) => ReadLineAsync(cancellation);
        public void WriteBlackOnWhite(IEnumerable<string> lines) => Pictures.Enqueue([.. lines]);
    }

    ApiKey _builtInKey;

    Task<int> Run(TestTerminal terminal, string command, CancellationTokenSource stop = null) => new ConsoleClient(terminal, _folder)
    {
        BuiltInKey = _builtInKey,
        Configure = options =>
        {
            var (apiId, isTest) = (options.Connection.ApiId, options.Connection.IsTest);
            options.Connection = NewOptions();
            options.Connection.ApiId = apiId;
            options.Connection.IsTest = isTest;
            options.Timings = ClientTimings;
        },
    }.RunAsync(command.Split(' ', StringSplitOptions.RemoveEmptyEntries), stop?.Token ?? TestContext.Current.CancellationToken);

    async Task<string> Succeed(string command, params string[] input)
    {
        var terminal = new TestTerminal();
        terminal.Type(input);
        terminal.End();
        var code = await Run(terminal, command);
        Assert.True(code == 0, $"{command}: код {code}\n{terminal.Text}");
        return terminal.Text;
    }

    async Task<string> Fail(string command, params string[] input)
    {
        var terminal = new TestTerminal();
        terminal.Type(input);
        terminal.End();
        Assert.NotEqual(0, await Run(terminal, command));
        return terminal.Text;
    }

    [Fact]
    public async Task Whole_session_works_from_the_command_line()
    {
        Telegram.Password = "секрет";
        Assert.Contains("login [--qr]", await Fail("помощь"));
        var text = await Succeed("login", "не число", "42", "hash", "+7 999 000-00-00", "00000", "12345", "не тот", "секрет");
        Assert.Contains("api_id — это число", text);
        Assert.Contains("Неверный код.", text);
        Assert.Contains("Подсказка: подсказка", text);
        Assert.Contains("Неверный пароль.", text);
        Assert.Contains("Вход выполнен: Я", text);
        Assert.Contains("Вход уже выполнен: Я", await Fail("login"));

        text = await Succeed("chats");
        Assert.Contains("Анна (1)", text);
        Assert.Contains("Анна: первое", text);
        Assert.True(text.IndexOf("Группа (1)") < text.IndexOf("Анна (1)"));

        text = await Succeed("unread");
        Assert.Contains("Непрочитанных: 2", text);
        Assert.Contains("  Группа: Анна: привет всем", text);

        Assert.Contains("Отправлено: Анна", await Succeed("send анн привет из консоли"));
        Assert.Contains("Вы: привет из консоли", await Succeed("read 101 5"));
        Assert.Contains("первое", await Succeed("read Анна"));
        Assert.Equal(1, Telegram[_anna].Unread); // read не отмечает прочитанным
        Assert.Contains("не найден", await Fail("read Никто"));
        Assert.Contains("число от 1", await Fail("chats много"));

        Telegram.Override = call => call.Method == MessagesSendMessage.TLId ? new RpcErrorObject(403, "CHAT_WRITE_FORBIDDEN") : null;
        Assert.Contains("Не отправлено: CHAT_WRITE_FORBIDDEN", await Fail("send 101 нельзя"));

        Assert.Contains("данные аккаунта стёрты", await Succeed("logout"));
        Assert.Contains("Сначала войдите", await Fail("chats"));
        Assert.Contains("Сначала войдите", await Fail("unread"));
        Assert.DoesNotContain("первое", File.ReadAllText(Path.Combine(_folder, Database.FileName)));
    }

    [Fact]
    public async Task Only_the_owner_can_open_the_folders()
    {
        IsTest = true;
        await Fail("--test chats", "42", "hash"); // вложенная папка создаётся раньше основной
        if (!OperatingSystem.IsWindows())
            foreach (var folder in new[] { _folder, Path.Combine(_folder, "test") })
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
    }

    [Fact]
    public async Task Program_without_a_command_asks_for_the_phone_and_shows_the_chats()
    {
        _builtInKey = new ApiKey(42, "hash");
        Telegram.Password = "секрет";
        var text = await Succeed("", "+7 999 000-00-00", "0", "79990000000", "12345", "секрет",
            "chats 1", "", "нет такой", "read Никто", "send \"Анна\" привет из окна", "live Анна", "раз", "", "read Анна", "logout",
            "79990000000", "12345", "секрет", "exit");
        Assert.DoesNotContain("api_id", text);
        Assert.False(File.Exists(Path.Combine(_folder, "api.json")));
        Assert.Contains("Вход выполнен: Я", text);
        Assert.Contains("Анна (1)", text);
        Assert.Contains("Нет такой команды", text);
        Assert.Contains("Чат «Никто» не найден", text);
        Assert.Contains("Отправлено: Анна", text);
        Assert.Contains("Вы: привет из окна", text);
        Assert.Contains("Вы вышли, данные аккаунта стёрты.", text);
        Assert.Equal(2, text.Split("Вход выполнен").Length - 1); // после выхода снова предлагается вход
        Assert.Contains("Вы: раз", text);

        // Кто уже вошёл, сразу видит чаты.
        text = await Succeed("", "exit");
        Assert.DoesNotContain("Номер телефона", text);
        Assert.Contains("Группа", text);
    }

    [Fact]
    public async Task Unsent_message_is_not_forgotten_on_exit()
    {
        _builtInKey = new ApiKey(42, "hash");
        await Succeed("login", "79990000000", "12345");
        Telegram.Override = call => call.Method == MessagesSendMessage.TLId ? new RpcErrorObject(420, "FLOOD_WAIT_100000") : null;
        Assert.Contains("ещё не отправлено", await Succeed("live Анна", "позже"));
        Telegram.Override = _ => null;
        await Succeed("", "live Анна", "", "exit");
        Assert.Contains("Вы: позже", await Succeed("read Анна"));
    }

    [Fact]
    public async Task Rejected_built_in_key_is_explained()
    {
        _builtInKey = new ApiKey(42, "hash");
        Telegram.Override = call => call.Method == AuthSendCode.TLId ? new RpcErrorObject(400, "API_ID_INVALID") : null;
        Assert.Contains("TELEGRAM_API_ID", await Fail("login", "79990000000"));
        Assert.Contains("TELEGRAM_API_ID", await Fail("", "79990000000")); // и на конце ввода программа не зацикливается
    }

    [Theory]
    [InlineData("123", "0123456789abcdef0123456789ABCDEF", true)]
    [InlineData(" 123 ", " 0123456789abcdef0123456789abcdef\n", true)]
    [InlineData("", "", false)]
    [InlineData(null, null, false)]
    [InlineData("0", "0123456789abcdef0123456789abcdef", false)]
    [InlineData("123", "короткий", false)]
    [InlineData("123", "0123456789abcdef0123456789abcdeg", false)]
    public void Only_a_complete_key_is_built_in(string id, string hash, bool isValid) => Assert.Equal(isValid, ApiKey.Parse(id, hash) != null);

    [Theory]
    [InlineData("send  \"Мама и папа\"  привет вам", new[] { "send", "Мама и папа", "привет", "вам" })]
    [InlineData("send Анна 5\" и \"да", new[] { "send", "Анна", "5\"", "и", "\"да" })]
    [InlineData("  ", new string[0])]
    public void Words_in_quotes_stay_together(string line, string[] words) => Assert.Equal(words, ConsoleClient.Split(line));

    [Fact]
    public async Task Qr_code_is_drawn_and_renewed()
    {
        var terminal = new TestTerminal();
        terminal.Type("42", "hash");
        var running = Run(terminal, "login --qr");
        await Until(() => terminal.Pictures.Count >= 2);
        Server.Locked(() => Telegram.IsQrScanned = true);
        Server.SendUpdate(new UpdateShort { Update = new UpdateLoginToken() });
        Assert.Equal(0, await running);
        foreach (var (picture, token) in terminal.Pictures.Zip(Telegram.QrTokens))
        {
            var code = QrCode.Create("tg://login?token=" + token);
            // Обратно из полублоков: верхняя и нижняя половина знакоместа — отдельные модули.
            bool IsDark(int x, int y) => picture[(y + 4) / 2][x + 4] is '█' || picture[(y + 4) / 2][x + 4] == ((y + 4) % 2 == 0 ? '▀' : '▄');
            for (var y = -4; y < code.Size + 4; y++)
                for (var x = -4; x < code.Size + 4; x++)
                    Assert.Equal(x >= 0 && y >= 0 && x < code.Size && y < code.Size && code[x, y], IsDark(x, y));
        }
    }

    [Fact]
    public async Task Live_chat_shows_and_sends_messages()
    {
        await Succeed("login", "42", "hash", "79990000000", "12345");
        var terminal = new TestTerminal();
        using var stop = new CancellationTokenSource();
        var running = Run(terminal, "live Анна", stop);
        await Until(() => terminal.Text.Contains("Введите сообщение"));
        await Until(() => Server.Locked(() => Telegram[_anna].Unread) == 0);
        Assert.Contains("уже запущен", await Fail("chats"));

        Telegram.Receive(_anna, "ты тут?");
        await Until(() => terminal.Text.Contains("Анна: ты тут?"));
        await Until(() => Server.Locked(() => Telegram[_anna].Unread) == 0);
        terminal.Type("", "тут!");
        await Until(() => terminal.Text.Contains("Вы: тут!"));
        Telegram.Receive(PeerId.Group(201), "и мы", from: 101);
        await Until(() => terminal.Text.Contains("[Группа] ") && terminal.Text.Contains("Анна: и мы"));
        stop.Cancel();
        Assert.Equal(0, await running);
        Assert.Contains("Вы: тут!", await Succeed("read 101"));

        terminal = new TestTerminal();
        running = Run(terminal, "live");
        await Until(() => terminal.Text.Contains("Показываю новые"));
        Server.Locked(() => Telegram.IsAuthorized = false);
        Server.SendUpdate(new UpdatesTooLong());
        Assert.Equal(1, await running);
        Assert.Contains("Вход больше не действует", terminal.Text);
    }

    [Fact]
    public async Task Photos_and_files_are_sent_and_saved()
    {
        await Succeed("login", "42", "hash", "79990000000", "12345");
        var content = new byte[300_000];
        Random.Shared.NextBytes(content);
        var path = Path.Combine(_folder, "отчёт.pdf");
        await File.WriteAllBytesAsync(path, content, TestContext.Current.CancellationToken);
        Assert.Contains("Отправлено: Анна", await Succeed($"file Анна {path} вот отчёт"));
        var text = await Succeed("read Анна 1");
        Assert.Contains("[файл «отчёт.pdf», 293 КБ, №", text);
        Assert.Contains("] вот отчёт", text);
        Assert.Contains("Отправлено: Анна", await Succeed($"photo Анна {path}"));
        text = await Succeed("read Анна 1");
        var number = text.Split('№')[1].Split(']')[0];

        var folder = Path.Combine(_folder, "загрузки");
        Assert.Contains("Сохранено", await Succeed($"save Анна {number} {folder}"));
        Assert.Contains($"{number} (2).jpg", await Succeed($"save Анна {number} {folder}"));
        Assert.Equal(content, File.ReadAllBytes(Path.Combine(folder, number + ".jpg")));

        // Имя файла из чужого сообщения не выведет за пределы папки.
        var evil = Telegram.ReceiveDocument(_anna, content, @"..\../../evil?.exe", dc: 4);
        Assert.Contains("Сохранено", await Succeed($"save Анна {evil.Id} {folder}"));
        Assert.Equal(content, File.ReadAllBytes(Path.Combine(folder, "evil_.exe")));

        Assert.Contains("нет сообщения №1 с фото", await Fail("save Анна 1"));
        Assert.Contains("Файла нет", await Fail("file Анна /нет/такого"));
    }

    [Theory]
    [InlineData("a.txt", "a.txt")]
    [InlineData("/etc/passwd", "passwd")]
    [InlineData(@"C:\Windows\x:y.dll. ", "x_y.dll")]
    [InlineData("..", "7")]
    [InlineData("", "7")]
    [InlineData("nul.txt", "_nul.txt")]
    [InlineData("null.txt", "null.txt")]
    [InlineData("a\nb", "a_b")]
    public void Names_given_by_others_are_made_safe(string name, string expected)
    {
        var document = new Document { MimeType = "text/plain", FileReference = [], Attributes = [new DocumentAttributeFilename { FileName = name }] };
        var message = new Message { Id = 7, PeerId = _anna.ToPeer(), Media = new MessageMediaDocument { Document = document } };
        Assert.Equal(expected, FileNames.Safe(RemoteFile.Of(message), 7));
    }

    [Fact]
    public async Task Test_servers_have_their_own_account()
    {
        await Succeed("login", "42", "hash", "79990000000", "12345");
        IsTest = true;
        Assert.Contains("Сначала войдите", await Fail("--test chats"));
        var text = await Succeed("check --test");
        Assert.Equal(3, text.Split("ДА: ключ создан").Length - 1);

        Telegram.Override = call => call.Method == HelpGetConfig.TLId ? new RpcErrorObject(400, "CONNECTION_API_ID_INVALID") : null;
        text = await Succeed("check --test"); // так отвечают настоящие серверы
        Assert.Equal(3, text.Split("сервер попросил api_id").Length - 1);
    }

    [Fact]
    public async Task Files_survive_an_interrupted_replacement()
    {
        var storage = new FileStorage(_folder);
        Assert.Null(await storage.ReadAsync("a"));
        await storage.AppendAsync("a", [1, 2]);
        await storage.AppendAsync("a", [3]);
        Assert.Equal([1, 2, 3], await storage.ReadAsync("a"));
        File.WriteAllBytes(Path.Combine(_folder, "a.new"), [9, 9, 9, 9, 9, 9]); // остаток прошлой неудачной записи
        Assert.Equal([1, 2, 3], await new FileStorage(_folder).ReadAsync("a"));
        await storage.ReplaceAsync("a", [4]);
        Assert.Equal([4], await storage.ReadAsync("a"));
    }

    public override void Dispose()
    {
        base.Dispose();
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
        GC.SuppressFinalize(this);
    }
}
