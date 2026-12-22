using System.Collections.Concurrent;
using Golub.Client;
using Golub.Screens;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

/// <summary>Поток интерфейса: всё, что в нём запущено, выполняется по очереди.</summary>
sealed class UiThread : SynchronizationContext, IDisposable
{
    readonly BlockingCollection<Action> _queue = [];
    readonly Thread _thread;

    public UiThread()
    {
        _thread = new Thread(() =>
        {
            SetSynchronizationContext(this);
            foreach (var action in _queue.GetConsumingEnumerable())
                action();
        });
        _thread.Start();
    }

    public ConcurrentQueue<Exception> Errors { get; } = [];

    public override void Post(SendOrPostCallback callback, object state) => _queue.Add(() =>
    {
        try
        {
            callback(state);
        }
        catch (Exception e)
        {
            Errors.Enqueue(e);
        }
    });

    public T Run<T>(Func<T> action)
    {
        var result = new TaskCompletionSource<T>();
        _queue.Add(() =>
        {
            try
            {
                result.SetResult(action());
            }
            catch (Exception e)
            {
                result.SetException(e);
            }
        });
        return result.Task.GetAwaiter().GetResult();
    }

    public void Run(Action action) => Run(() =>
    {
        action();
        return true;
    });

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join();
    }
}

public class ScreenTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly UiThread _ui = new();
    readonly ConcurrentQueue<string> _changes = [];
    int _steps, _loggedIn;

    LoginScreen Open(TelegramClient client) => _ui.Run(() =>
    {
        var screen = new LoginScreen(client);
        screen.PropertyChanged += (_, e) =>
        {
            Assert.Same(_ui, SynchronizationContext.Current);
            _changes.Enqueue(e.PropertyName);
        };
        screen.StepChanged += () => _steps++;
        screen.LoggedIn += () => _loggedIn++;
        return screen;
    });

    Task Submit(LoginScreen screen, string answer) => _ui.Run(() => screen.SubmitAsync(answer));

    [Fact]
    public async Task Phone_code_and_password_lead_to_the_chats()
    {
        Telegram.Password = " секрет ";
        var client = await OpenAsync();
        var screen = Open(client);
        Assert.Equal(("номер телефона", LoginInput.Phone, "+"), (screen.Title, screen.Input, screen.InitialAnswer));
        await Until(() => client.IsConnected); // ключ создаётся, пока человек вводит номер

        await Submit(screen, "  ");
        Assert.Equal("Заполните поле.", screen.Error);
        await Submit(screen, "+7 (999) 000-00-00");
        Assert.Equal((LoginInput.Digits, false, null), (screen.Input, screen.IsBusy, screen.Error));
        Assert.Contains("+79990000000. Код отправлен в Telegram на другом устройстве, цифр: 5.", screen.Explanation);
        Assert.Equal("не пришёл? прислать по SMS", screen.Alternative);

        await Submit(screen, "11111");
        Assert.Equal(("Неверный код.", LoginInput.Digits), (screen.Error, screen.Input));
        await _ui.Run(() => screen.TypedAsync("1234"));
        Assert.Equal(LoginInput.Digits, screen.Input);
        await _ui.Run(() => screen.TypedAsync("12 345")); // последняя цифра отправляет код сама
        Assert.Equal(("облачный пароль", LoginInput.Password), (screen.Title, screen.Input));
        Assert.Contains("Подсказка: подсказка", screen.Explanation);

        await Submit(screen, "секрет"); // пробелы в пароле важны
        Assert.Equal("Неверный пароль.", screen.Error);
        Assert.Equal(0, _loggedIn);
        await Submit(screen, " секрет ");
        Assert.Equal((1, true, false), (_loggedIn, client.IsLoggedIn, screen.IsBusy));
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Number_can_be_corrected()
    {
        var client = await OpenAsync();
        var screen = Open(client);
        Assert.False(_ui.Run(screen.GoBack)); // с первого шага «Назад» закрывает приложение
        await Submit(screen, "79990000000");
        Assert.True(_ui.Run(screen.GoBack));
        Assert.Equal((LoginInput.Phone, "+79990000000"), (screen.Input, screen.InitialAnswer));
        await Until(() => Server.Locked(() => Telegram.Methods.Contains(AuthCancelCode.TLId)));

        // Ответ на брошенный запрос уже ничего не меняет.
        Telegram.Override = call => call.Method == AuthSendCode.TLId ? new RpcErrorObject(420, "FLOOD_WAIT_1") : null;
        var sending = Submit(screen, "79990000000");
        Assert.True(screen.IsBusy);
        Assert.True(_ui.Run(screen.GoBack));
        Telegram.Override = _ => null;
        await sending;
        Assert.Equal((LoginInput.Phone, false, null), (screen.Input, screen.IsBusy, screen.Error));

        // Устаревший код возвращает к началу и объясняет почему.
        await Submit(screen, "79990000000");
        Telegram.Override = call => call.Method == AuthSignIn.TLId ? new RpcErrorObject(400, "PHONE_CODE_EXPIRED") : null;
        await Submit(screen, "12345");
        Assert.Equal((LoginInput.Phone, "Код устарел. Начните вход сначала."), (screen.Input, screen.Error));
        Telegram.Override = _ => null;

        Telegram.IsRegistered = false;
        await Submit(screen, "79990000000");
        await Submit(screen, "12345");
        Assert.Equal(LoginInput.Phone, screen.Input);
        Assert.Contains("регистрации нет", screen.Error);
    }

    [Fact]
    public async Task Code_can_come_another_way()
    {
        Telegram.CodeType = new AuthSentCodeTypeFirebaseSms { Length = 5 }; // способ для официальных приложений пропускается сам
        var client = await OpenAsync();
        var screen = Open(client);
        await Submit(screen, "79990000000");
        Assert.Contains("Код отправлен в SMS", screen.Explanation);
        Assert.Null(screen.Alternative);
        await _ui.Run(screen.TakeAlternativeAsync); // нажимать нечего

        Telegram.CodeType = new AuthSentCodeTypeApp { Length = 5 };
        _ui.Run(screen.GoBack);
        await Submit(screen, "79990000000");
        await _ui.Run(screen.TakeAlternativeAsync);
        Assert.Contains("Код отправлен в SMS", screen.Explanation);
        await Submit(screen, "12345");
        Assert.Equal(1, _loggedIn);
    }

    [Fact]
    public async Task Qr_code_is_shown_until_it_is_scanned_or_abandoned()
    {
        var client = await OpenAsync();
        var screen = Open(client);
        var scanning = _ui.Run(screen.TakeAlternativeAsync);
        await Until(() => screen.QrLink != null);
        var first = screen.QrLink;
        Assert.Equal((LoginInput.None, false), (screen.Input, screen.IsBusy));
        await Until(() => screen.QrLink != first); // код обновился
        await _ui.Run(screen.TakeAlternativeAsync);
        Assert.Equal((LoginInput.Phone, null), (screen.Input, screen.QrLink));
        await scanning;

        scanning = _ui.Run(screen.TakeAlternativeAsync);
        await Until(() => screen.QrLink != null);
        Server.Locked(() => Telegram.IsQrScanned = true);
        Server.SendUpdate(new UpdateShort { Update = new UpdateLoginToken() });
        await scanning;
        Assert.Equal((1, true), (_loggedIn, client.IsLoggedIn));
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Closed_screen_stops_working()
    {
        var client = await OpenAsync();
        var screen = Open(client);
        var scanning = _ui.Run(screen.TakeAlternativeAsync);
        await Until(() => screen.QrLink != null);
        _ui.Run(screen.Dispose);
        _ui.Run(screen.Dispose);
        await scanning;
        Assert.Equal(0, _loggedIn);
    }

    [Fact]
    public async Task Status_tells_about_the_connection()
    {
        var client = await LogInAsync();
        var status = _ui.Run(() => new ConnectionStatus(client));
        await Until(() => status.Text == null);
        await client.SuspendAsync();
        await Until(() => status.Text == "соединение…");
        client.Resume();
        await Until(() => status.Text == null);
        _ui.Run(status.Dispose);
        await client.SuspendAsync();
        await Task.Delay(50, Token);
        Assert.Null(status.Text);
    }

    [Fact]
    public async Task Chat_list_follows_the_changes()
    {
        var anna = Telegram.AddUser(101, "Анна");
        var group = Telegram.AddGroup(201, "Группа");
        Telegram.AddUser(102, "");
        var channel = Telegram.AddChannel(301, "Супергруппа");
        Telegram.Receive(anna, "привет\nкак дела?");
        Telegram.Receive(group, "всем привет", from: 101);
        Telegram.Receive(channel, "своё", from: FakeTelegram.SelfId);
        var client = await LogInAsync();
        var screen = _ui.Run(() => new ChatListScreen(client, TimeSpan.FromMilliseconds(10)));
        string[] Rows() => _ui.Run(() => screen.Rows.Select(r => $"{r.Title}|{r.Preview}|{r.Unread}").ToArray());
        Assert.Equal(["Супергруппа|Вы: своё|", "Группа|Анна: всем привет|1", "Анна|привет как дела?|1"], Rows());
        Assert.Equal(DateTime.Now.ToString("HH:mm"), _ui.Run(() => Texts.Moment((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), DateTime.Now)));

        var row = _ui.Run(() => screen.Rows[2]);
        Telegram.ReceiveDocument(anna, [1, 2, 3], "файл.txt");
        Telegram.Receive(PeerId.User(102), "кто я?");
        await Until(() => Rows().SequenceEqual(["Удалённый аккаунт|кто я?|1", "Анна|файл|2", "Супергруппа|Вы: своё|", "Группа|Анна: всем привет|1"]));
        Assert.Same(row, _ui.Run(() => screen.Rows[1])); // строка переехала, а не создана заново
        Telegram.Leave(channel);
        Telegram.ReadInbox(anna, 100);
        await Until(() => Rows().SequenceEqual(["Удалённый аккаунт|кто я?|1", "Анна|файл|", "Группа|Анна: всем привет|1"]));
        await _ui.Run(screen.LoadMoreAsync);
        Assert.Null(screen.Error);

        var isOut = false;
        _ui.Run(() => screen.LoggedOut += () => isOut = true);
        await _ui.Run(screen.LogOutAsync);
        await Until(() => _ui.Run(() => isOut));
        _ui.Run(screen.Dispose);
        Assert.Empty(_ui.Errors);
    }

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
        GC.SuppressFinalize(this);
    }
}
