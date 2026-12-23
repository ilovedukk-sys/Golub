using Golub.Calls;
using Golub.Client;
using Golub.Screens;
using Golub.TL.Api;

namespace Golub.Tests;

[Collection(nameof(LanguageCollection))]
public sealed class CallTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly UiThread _ui = new();
    readonly PeerId _anna, _boris;
    readonly FakeDevice _device = new();
    readonly List<IDisposable> _garbage = [];

    public CallTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        _boris = Telegram.AddUser(102, "Борис");
        Telegram.Receive(_anna, "привет");
        Telegram.Receive(_boris, "привет");
        ClientTimings.Second = TimeSpan.FromMilliseconds(100);
    }

    /// <summary>Телефон, у которого вместо микрофона и динамика — тишина.</summary>
    sealed class FakeDevice : ICallDevice
    {
        public string AudioError;
        public bool IsSpeaker, IsAudioOn;
        public Action<Exception> Fail;

        public IUdpSocket OpenSocket() => new NetUdpSocket();

        public Task<IDisposable> StartAudioAsync(CallSession session, Action<Exception> failed)
        {
            Fail = failed;
            if (AudioError != null)
                throw new InvalidOperationException(AudioError);
            IsAudioOn = true;
            return Task.FromResult<IDisposable>(new Off(this));
        }

        public void SetSpeaker(bool isOn) => IsSpeaker = isOn;

        sealed class Off(FakeDevice device) : IDisposable
        {
            public void Dispose() => device.IsAudioOn = false;
        }
    }

    async Task<TelegramClient> OpenClientAsync()
    {
        var client = await LogInAsync();
        client.Calls.Versions = CallSession.Versions;
        return client;
    }

    /// <summary>Телефон собеседника: настоящий разговор на второй стороне.</summary>
    CallSession ConnectPeer(bool isOutgoing)
    {
        var peer = new CallSession(new() { Key = Telegram.CallKey, IsOutgoing = isOutgoing, IsDirectAllowed = true }, new NetUdpSocket(), Telegram.SignalCall);
        _garbage.Add(peer);
        Telegram.OnCallSignal = peer.ReceiveSignal;
        peer.Start();
        return peer;
    }

    string Status(CallScreen screen) => _ui.Run(() => screen.Status);

    [Fact]
    public void Emoji_are_the_same_as_in_other_apps() =>
        // Посчитано библиотекой ntgcalls: tools/call-interop.
        Assert.Equal("👟💍💅🎂", string.Concat(CallEmoji.Of(Convert.FromHexString("aaa72821a729e1cc0edfe20a62d7f784006c9a1684774ac6211a56fd33717c11"))));

    [Fact]
    public async Task Outgoing_call_rings_connects_and_ends()
    {
        var client = await OpenClientAsync();
        var screen = _ui.Run(() => new CallScreen(client, _device, _anna));
        Assert.Equal(("Анна", "звоним…"), (screen.Header.Title, Status(screen)));
        await _ui.Run(screen.StartAsync);
        await Until(() => Status(screen) == "ждём ответа…");
        Telegram.AnswerCall();
        await Until(() => _ui.Run(() => screen.Emoji) != null);
        Assert.Equal(string.Join(" ", CallEmoji.Of(System.Security.Cryptography.SHA256.HashData([.. Telegram.CallKey, .. Telegram.CallerPublic]))), screen.Emoji);
        var peer = ConnectPeer(false);
        await Until(() => Status(screen).StartsWith("0:0"));
        Assert.True(_device.IsAudioOn);

        _ui.Run(screen.ToggleMuted);
        await Until(() => peer.IsRemoteMuted);
        peer.IsMuted = true;
        await Until(() => Status(screen).EndsWith("у собеседника выключен микрофон"));
        _device.Fail(new InvalidOperationException("отключили наушники"));
        await Until(() => _ui.Run(() => screen.Error) == "Звук прервался.\nотключили наушники");
        _ui.Run(screen.ToggleSpeaker);
        Assert.True(_device.IsSpeaker && _ui.Run(() => screen.IsSpeaker));

        _ui.Run(screen.HangUp);
        await Until(() => _ui.Run(() => screen.IsEnded));
        Assert.StartsWith("звонок завершён, 0:0", Status(screen));
        Assert.False(_device.IsAudioOn);
        await Until(() => Server.Locked(() => Telegram.CallLog.Count) == 3);
        Assert.Equal(["вызов 101", "ключ", "отбой Hangup"], Telegram.CallLog.Select((line, i) => i < 2 ? line : line[..12]));
        Assert.Null(client.Calls.Current);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Incoming_call_is_answered()
    {
        var client = await OpenClientAsync();
        var incoming = new TaskCompletionSource<TelegramCall>();
        client.Events.CallChanged += (call, stage) =>
        {
            if (stage == CallStage.Incoming)
                incoming.TrySetResult(call);
        };
        Telegram.Call(102);
        var call = await incoming.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        var screen = _ui.Run(() => new CallScreen(client, _device, call.Peer, call));
        Assert.Equal(("Борис", "входящий звонок", true), (screen.Header.Title, Status(screen), screen.CanAnswer));
        await _ui.Run(screen.AnswerAsync);
        await Until(() => _ui.Run(() => screen.Emoji) != null);
        ConnectPeer(true);
        await Until(() => Status(screen).StartsWith("0:0"));
        Assert.False(_ui.Run(() => screen.CanAnswer));
        Telegram.EndCall(new PhoneCallDiscardReasonHangup());
        await Until(() => _ui.Run(() => screen.IsEnded));
        Assert.StartsWith("звонок завершён", Status(screen));
        Assert.Equal(["звонит", "ответ"], Telegram.CallLog); // повесили там, и сообщать об этом не нужно
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Caller_who_changes_the_key_is_refused()
    {
        Telegram.IsCallerCheating = true;
        var client = await OpenClientAsync();
        Telegram.Call(102);
        await Until(() => client.Calls.Current != null);
        var call = client.Calls.Current;
        await client.Calls.AcceptAsync(call);
        await Until(() => call.Stage == CallStage.Ended);
        Assert.Equal((CallEnd.Disconnected, null), (call.End, call.Key));
        await Until(() => Server.Locked(() => Telegram.CallLog.Contains("отбой Disconnect 0")));
        Errors.Clear();
    }

    [Fact]
    public async Task Declined_busy_and_missed_calls()
    {
        var client = await OpenClientAsync();
        // Отклонили мы.
        Telegram.Call(102);
        await Until(() => client.Calls.Current != null);
        var call = client.Calls.Current;
        client.Calls.HangUp(call);
        await Until(() => Server.Locked(() => Telegram.CallLog.Contains("отбой Busy 0")));
        Assert.Equal(CallStage.Ended, call.Stage);

        // Отклонил собеседник.
        var screen = _ui.Run(() => new CallScreen(client, _device, _anna));
        await _ui.Run(screen.StartAsync);
        Telegram.EndCall(new PhoneCallDiscardReasonBusy());
        await Until(() => _ui.Run(() => screen.IsEnded));
        Assert.Equal("занято или звонок отклонён", Status(screen));

        // Не ответил.
        screen = _ui.Run(() => new CallScreen(client, _device, _anna));
        await _ui.Run(screen.StartAsync);
        await Until(() => _ui.Run(() => screen.IsEnded));
        Assert.Equal("нет ответа", Status(screen));
        await Until(() => Server.Locked(() => Telegram.CallLog[^1] == "отбой Missed 0"));

        // Старый вызов, о котором узнали с опозданием, уже ни к чему.
        Telegram.Call(102, age: 600);
        Telegram.Receive(_boris, "ты где?");
        await Synced(client);
        Assert.Null(client.Calls.Current);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Call_that_the_server_refuses_shows_why()
    {
        Telegram.Override = call => call.Method == Golub.TL.Api.Methods.PhoneRequestCall.TLId ? new RpcErrorObject(403, "USER_PRIVACY_RESTRICTED") : null;
        var client = await OpenClientAsync();
        var screen = _ui.Run(() => new CallScreen(client, _device, _anna));
        await _ui.Run(screen.StartAsync);
        await Until(() => _ui.Run(() => screen.IsEnded));
        Assert.Equal("Собеседник запретил себе звонить.", screen.Error);
        Assert.Null(client.Calls.Current);
    }

    [Fact]
    public async Task Leaving_the_page_hangs_up_and_broken_audio_is_explained()
    {
        _device.AudioError = "нет микрофона";
        var client = await OpenClientAsync();
        var screen = _ui.Run(() => new CallScreen(client, _device, _anna));
        await _ui.Run(screen.StartAsync);
        Telegram.AnswerCall();
        await Until(() => _ui.Run(() => screen.Error) != null);
        Assert.Equal("Не удалось включить микрофон или динамик.\nнет микрофона", screen.Error);
        _ui.Run(screen.Dispose);
        await Until(() => client.Calls.Current == null && Server.Locked(() => Telegram.CallLog[^1].StartsWith("отбой")));
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public void Servers_are_numbered_like_in_other_apps()
    {
        static PhoneConnection Relay(long id, string ip, bool isTcp = false) => new() { Id = id, Ip = ip, Ipv6 = "", Port = 599, PeerTag = new byte[16], Tcp = isTcp };
        var call = new TelegramCall(_anna, true)
        {
            Key = new byte[256],
            Connections =
            [
                Relay(30, "1.1.1.3"), Relay(10, "1.1.1.1", isTcp: true), Relay(20, "1.1.1.2"), Relay(20, "::1"),
                new PhoneConnectionWebrtc { Id = 1, Ip = "2.2.2.2", Ipv6 = "", Port = 1400, Stun = true, Username = "", Password = "" },
                new PhoneConnectionWebrtc { Id = 2, Ip = "2.2.2.3", Ipv6 = "", Port = 1400, Turn = true, Username = "a", Password = "b" },
            ],
        };
        var options = CallScreen.OptionsOf(call);
        Assert.Equal([(3, "1.1.1.3:599"), (2, "1.1.1.2:599")], options.Reflectors.Select(r => (r.Id, r.Address.ToString())));
        Assert.Equal(["2.2.2.2:1400"], options.StunServers.Select(s => s.ToString()));
    }

    public override void Dispose()
    {
        foreach (var item in _garbage)
            item.Dispose();
        base.Dispose();
        _ui.Dispose();
    }
}
