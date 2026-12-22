using System.Text.Json;
using Golub.Client;
using Golub.MTProto;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

public class LoginTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Code_logs_in_and_the_login_survives_a_restart()
    {
        var client = await OpenAsync();
        Assert.False(client.IsLoggedIn);
        Assert.Throws<InvalidOperationException>(() => { client.OpenChat(PeerId.User(1)); });

        var step = Assert.IsType<CodeStep>(await client.Login.SendCodeAsync("+7 (999) 000-00-00", Token));
        Assert.Equal((CodeKind.App, 5, CodeKind.Sms, 60), (step.Kind, step.Length, step.Next, step.Timeout.TotalSeconds));
        var error = await Assert.ThrowsAsync<RpcException>(() => client.Login.CheckCodeAsync("00000", Token));
        Assert.Equal("PHONE_CODE_INVALID", error.Error);
        Assert.False(client.IsLoggedIn);

        var done = Assert.IsType<LoggedInStep>(await client.Login.CheckCodeAsync(" 12345 ", Token));
        Assert.Equal("Я", done.Self.FirstName);
        Assert.Equal(FakeTelegram.SelfId, client.Self.Id);

        client = await ReopenAsync(client);
        Assert.True(client.IsLoggedIn);
        Assert.Equal("Я", client.Self.FirstName);
        Assert.Equal(1, Server.KeysCreated);
    }

    [Fact]
    public async Task Login_follows_the_account_to_its_data_center()
    {
        Telegram.HomeDc = 4;
        var client = await LogInAsync();
        client = await ReopenAsync(client);
        await client.LoadMoreChatsAsync(0, Token);
        Assert.Equal(2, Server.KeysCreated);
        Assert.Equal(4, Server.Calls[^1].Dc);
    }

    [Fact]
    public async Task Code_can_be_sent_another_way()
    {
        var client = await OpenAsync();
        await client.Login.SendCodeAsync("79990000000", Token);
        var step = Assert.IsType<CodeStep>(await client.Login.ResendCodeAsync(Token));
        Assert.Equal(CodeKind.Sms, step.Kind);
        Assert.Null(step.Next);
        Assert.IsType<LoggedInStep>(await client.Login.CheckCodeAsync("12345", Token));
    }

    [Fact]
    public async Task Email_can_be_required_before_the_code()
    {
        Telegram.CodeType = new AuthSentCodeTypeSetUpEmailRequired();
        var client = await OpenAsync();
        Assert.IsType<EmailStep>(await client.Login.SendCodeAsync("79990000000", Token));
        Assert.Equal("m*@example.com", Assert.IsType<EmailCodeStep>(await client.Login.SetEmailAsync("me@example.com", Token)).Pattern);
        await Assert.ThrowsAsync<RpcException>(() => client.Login.CheckEmailCodeAsync("111111", Token));
        var step = Assert.IsType<CodeStep>(await client.Login.CheckEmailCodeAsync("654321", Token));
        Assert.Equal((CodeKind.Email, "m*@example.com"), (step.Kind, step.Hint));
        Assert.IsType<LoggedInStep>(await client.Login.CheckCodeAsync("12345", Token));
    }

    [Fact]
    public async Task Unknown_number_cannot_log_in()
    {
        Telegram.IsRegistered = false;
        var client = await OpenAsync();
        await client.Login.SendCodeAsync("79990000000", Token);
        Assert.Equal(LoginProblem.NotRegistered, Assert.IsType<LoginImpossibleStep>(await client.Login.CheckCodeAsync("12345", Token)).Problem);
        Assert.False(client.IsLoggedIn);
    }

    [Fact]
    public async Task Cloud_password_is_checked_without_sending_it()
    {
        Telegram.Password = "пароль 🕊";
        var client = await OpenAsync();
        await client.Login.SendCodeAsync("79990000000", Token);
        var step = Assert.IsType<PasswordStep>(await client.Login.CheckCodeAsync("12345", Token));
        Assert.Equal(("подсказка", true), (step.Hint, step.HasRecovery));
        Assert.Equal("PASSWORD_HASH_INVALID", (await Assert.ThrowsAsync<RpcException>(() => client.Login.CheckPasswordAsync("пароль", Token))).Error);
        Assert.False(client.IsLoggedIn);
        Assert.IsType<LoggedInStep>(await client.Login.CheckPasswordAsync("пароль 🕊", Token));
    }

    [Fact]
    public async Task Stale_password_parameters_are_requested_again()
    {
        Telegram.Password = "123";
        var client = await OpenAsync();
        await client.Login.SendCodeAsync("79990000000", Token);
        await client.Login.CheckCodeAsync("12345", Token);
        var isStale = true;
        Telegram.Override = call =>
        {
            if (call.Method != AuthCheckPassword.TLId || !isStale)
                return null;
            isStale = false;
            return new RpcErrorObject(400, "SRP_ID_INVALID");
        };
        Assert.IsType<LoggedInStep>(await client.Login.CheckPasswordAsync("123", Token));
    }

    [Theory, InlineData(2, null), InlineData(4, null), InlineData(2, "123"), InlineData(4, "123")]
    public async Task Qr_code_logs_in(int homeDc, string password)
    {
        Telegram.HomeDc = homeDc;
        Telegram.Password = password;
        ClientTimings.Second = TimeSpan.FromMinutes(1); // вход не должен ждать, пока код устареет
        var client = await OpenAsync();
        List<string> links = [];
        var scan = client.Login.ScanQrAsync(links.Add, Token);
        await Until(() => links.Count > 0);
        Server.Locked(() => Telegram.IsQrScanned = true);
        Server.SendUpdate(new UpdateShort { Update = new UpdateLoginToken() });
        var step = await scan.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.Equal("tg://login?token=" + Telegram.QrTokens[0], links[0]);
        if (password != null)
        {
            Assert.IsType<PasswordStep>(step);
            step = await client.Login.CheckPasswordAsync(password, Token);
        }
        Assert.IsType<LoggedInStep>(step);
        await Synced(client);
    }

    [Fact]
    public async Task Qr_code_is_renewed_until_it_is_scanned_or_cancelled()
    {
        var client = await OpenAsync();
        List<string> links = [];
        using var cancellation = new CancellationTokenSource();
        var scan = client.Login.ScanQrAsync(links.Add, cancellation.Token);
        await Until(() => links.Count >= 3); // 30 «секунд» по 20 мс
        Assert.Equal(links.Count, links.Distinct().Count());
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan);

        // Обновление о сканировании могло потеряться: тогда вход завершит очередной запрос кода.
        scan = client.Login.ScanQrAsync(links.Add, Token);
        Server.Locked(() => Telegram.IsQrScanned = true);
        Assert.IsType<LoggedInStep>(await scan);
    }

    [Fact]
    public async Task Logout_erases_everything_but_the_token_for_the_next_login()
    {
        Telegram.Receive(Telegram.AddUser(101, "Анна"), "секрет");
        var client = await LogInAsync();
        await client.FlushAsync();
        Assert.Contains("секрет", System.Text.Encoding.UTF8.GetString(Cache.Files[Database.FileName]));
        Telegram.FutureToken = [1, 2, 3];

        await client.LogOutAsync(Token);
        Assert.False(client.IsLoggedIn);
        Assert.Empty(client.GetChats());
        await Until(() => Log.Contains("logout "));
        Assert.DoesNotContain("секрет", System.Text.Encoding.UTF8.GetString(Cache.Files[Database.FileName]));

        client = await ReopenAsync(client);
        Assert.False(client.IsLoggedIn);
        Assert.IsType<LoggedInStep>(await client.Login.SendCodeAsync("79990000000", Token));
        await Synced(client);
    }

    [Fact]
    public async Task Login_ended_elsewhere_returns_to_the_login_screen()
    {
        Telegram.Receive(Telegram.AddUser(101, "Анна"), "привет");
        var client = await LogInAsync();
        Server.Locked(() => Telegram.IsAuthorized = false);
        await Assert.ThrowsAsync<RpcException>(() => client.GetHistoryAsync(PeerId.User(101), 1, 20, Token));
        await Until(() => Log.Contains("logout AUTH_KEY_UNREGISTERED"));
        Assert.False(client.IsLoggedIn);

        await client.Login.SendCodeAsync("79990000000", Token);
        Assert.IsType<LoggedInStep>(await client.Login.CheckCodeAsync("12345", Token));
        await Synced(client);
    }

    [Fact]
    public async Task Forgotten_key_returns_to_the_login_screen()
    {
        var client = await LogInAsync();
        Server.ForgetKeys();
        Server.DropConnections();
        await Until(() => Log.Contains("logout AUTH_KEY_LOST"));
        Assert.IsType<CodeStep>(await client.Login.SendCodeAsync("79990000000", Token));
    }

    [Fact]
    public async Task Another_account_does_not_see_the_old_cache()
    {
        Telegram.Receive(Telegram.AddUser(101, "Анна"), "привет");
        var client = await LogInAsync();
        await client.CloseAsync();
        // Выход прервался: ключи уже стёрты, а кэш ещё нет.
        Secrets = new MemoryStorage();
        client = await OpenAsync();
        Assert.Empty(client.GetChats());
        await client.Login.SendCodeAsync("79990000000", Token);
        await client.Login.CheckCodeAsync("12345", Token);
        await Synced(client);
    }

    [Fact]
    public void Password_proof_matches_telethon()
    {
        var lines = Repository.Fixture("telethon-srp.jsonl");
        Assert.Equal(4, lines.Length);
        foreach (var line in lines)
        {
            var sample = JsonDocument.Parse(line).RootElement;
            byte[] Field(string name) => Convert.FromHexString(sample.GetProperty(name).GetString());
            var password = sample.GetProperty("password").GetString();
            var proof = PasswordProof.Create(Parameters(Field("salt1"), Field("salt2"), Field("b")), password, new TestCrypto(Field("a")));
            Assert.Equal(Field("A"), proof.A);
            Assert.Equal(Field("M1"), proof.M1);
            Assert.Equal(7, proof.SrpId);
            Assert.Equal(Field("hash"), Reference.PasswordHash(password, Field("salt1"), Field("salt2")));
        }
    }

    [Fact]
    public void Unsafe_password_parameters_are_rejected()
    {
        byte[] good = [0x40, .. new byte[255]];
        Assert.NotNull(PasswordProof.Create(Parameters([1], [2], good), "123", new TestCrypto()));
        foreach (var b in new byte[][] { [], [1], new byte[256], HandshakeTests.ServerInner.DhPrime, [.. Enumerable.Repeat((byte)0xff, 256)] })
            Assert.Throws<MtpSecurityException>(() => { PasswordProof.Create(Parameters([1], [2], b), "123", new TestCrypto()); });

        var badGroup = Parameters([1], [2], good);
        var algorithm = (PasswordKdfAlgoSHA256SHA256PBKDF2HMACSHA512iter100000SHA256ModPow)badGroup.CurrentAlgo;
        algorithm.P = [.. algorithm.P];
        algorithm.P[^1] ^= 2;
        Assert.Throws<MtpSecurityException>(() => { PasswordProof.Create(badGroup, "123", new TestCrypto()); });
        Assert.Throws<NotSupportedException>(() => { PasswordProof.Create(new AccountPassword { CurrentAlgo = new PasswordKdfAlgoUnknown() }, "123", new TestCrypto()); });
    }

    static AccountPassword Parameters(byte[] salt1, byte[] salt2, byte[] b) => new()
    {
        SrpId = 7,
        SrpB = b,
        CurrentAlgo = new PasswordKdfAlgoSHA256SHA256PBKDF2HMACSHA512iter100000SHA256ModPow
        {
            Salt1 = salt1, Salt2 = salt2, G = 3, P = HandshakeTests.ServerInner.DhPrime,
        },
    };
}
