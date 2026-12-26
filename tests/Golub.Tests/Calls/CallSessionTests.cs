using System.Security.Cryptography;
using Golub.Calls;

namespace Golub.Tests;

/// <summary>
/// Звук в звонке идёт в темпе настоящего времени. Если процессор занят другими тестами, он рвётся, хотя сам звонок исправен,
/// поэтому эти тесты идут отдельно от остальных.
/// </summary>
[CollectionDefinition(nameof(RealTimeCollection), DisableParallelization = true)]
public class RealTimeCollection;

[Collection(nameof(RealTimeCollection))]
public sealed class CallSessionTests : IDisposable
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly byte[] _key = RandomNumberGenerator.GetBytes(256);
    readonly NetUdpSocket _socketA = new(), _socketB = new();
    readonly List<IDisposable> _garbage = [];
    readonly Random _random = new(5);

    /// <summary>Два телефона и сервер, который пересылает служебные пакеты.</summary>
    (CallSession Caller, CallSession Callee) Connect(bool isDirect = true, Reflector[] forA = null, Reflector[] forB = null, UdpAddress[] stun = null, Func<bool> loseSignal = null)
    {
        CallSession a = null, b = null;
        void Pass(Func<CallSession> to, byte[] packet)
        {
            lock (_random)
                if (loseSignal?.Invoke() == true)
                    return;
            _ = Task.Run(async () =>
            {
                await Task.Delay(5);
                to()?.ReceiveSignal(packet);
            }, Token);
        }
        a = new CallSession(new() { Key = _key, IsOutgoing = true, IsDirectAllowed = isDirect, Reflectors = forA ?? [], StunServers = stun ?? [] }, _socketA, p => Pass(() => b, p));
        b = new CallSession(new() { Key = _key, IsDirectAllowed = isDirect, Reflectors = forB ?? [], StunServers = stun ?? [] }, _socketB, p => Pass(() => a, p));
        _garbage.AddRange([a, b]);
        b.Start();
        a.Start();
        return (a, b);
    }

    bool Chance(double share)
    {
        lock (_random)
            return _random.NextDouble() < share;
    }

    static async Task Until(Func<bool> condition, string what = "")
    {
        for (var i = 0; i < 1500; i++)
        {
            if (condition())
                return;
            await Task.Delay(10, Token);
        }
        Assert.Fail("Не дождались: " + what);
    }

    static Task Connected((CallSession A, CallSession B) call) =>
        Until(() => call.A.State == CallState.Connected && call.B.State == CallState.Connected, $"{call.A.State} {call.B.State} {call.A.Quality}");

    /// <summary>Говорит тоном одной частоты и слушает, дошёл ли он. Идёт в темпе настоящего времени.</summary>
    static async Task<double> Talk(CallSession from, CallSession to, double frequency, double seconds = 1.5)
    {
        const int rate = 48000, step = rate / 50;
        var heard = new List<short>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < seconds * 50; i++)
        {
            from.Capture([.. Enumerable.Range(i * step, step).Select(n => (short)(8000 * Math.Sin(2 * Math.PI * frequency * n / rate)))], step, rate);
            var buffer = new short[step];
            to.Play(buffer, step, rate);
            heard.AddRange(buffer);
            var wait = (i + 1) * 20 - clock.ElapsedMilliseconds;
            if (wait > 0)
                await Task.Delay((int)wait, Token);
        }
        return Share(heard.TakeLast(rate / 2).ToArray(), frequency, rate);
    }

    /// <summary>Доля энергии звука на этой частоте.</summary>
    public static double Share(short[] samples, double frequency, int rate)
    {
        double re = 0, im = 0, all = 1e-9;
        for (var i = 0; i < samples.Length; i++)
        {
            re += samples[i] * Math.Cos(2 * Math.PI * frequency * i / rate);
            im += samples[i] * Math.Sin(2 * Math.PI * frequency * i / rate);
            all += (double)samples[i] * samples[i];
        }
        return 2 * (re * re + im * im) / samples.Length / all;
    }

    [Fact]
    public async Task Two_phones_hear_each_other()
    {
        var call = Connect();
        await Connected(call);
        var both = await Task.WhenAll(Talk(call.Caller, call.Callee, 440), Talk(call.Callee, call.Caller, 700));
        Assert.All(both, share => Assert.True(share > 0.8, $"слышно только {share:0.00}: {call.Caller.Quality}; {call.Callee.Quality}"));
        Assert.StartsWith("напрямую", call.Caller.Quality);
    }

    [Fact]
    public async Task Relay_connects_phones_that_do_not_see_each_other()
    {
        var tag = RandomNumberGenerator.GetBytes(16);
        using var relay = new FakeReflector(tag);
        var call = Connect(false, [new Reflector(3, relay.Address, tag)], [new Reflector(3, relay.Address, tag)]);
        await Connected(call);
        Assert.True(await Talk(call.Caller, call.Callee, 440) > 0.8);
        Assert.StartsWith("через посредника", call.Callee.Quality);
        Assert.True(relay.Forwarded > 20);
    }

    [Fact]
    public async Task Direct_path_is_preferred_and_the_relay_takes_over_when_it_breaks()
    {
        var tag = RandomNumberGenerator.GetBytes(16);
        using var relay = new FakeReflector(tag);
        var call = Connect(true, [new Reflector(1, relay.Address, tag)], [new Reflector(1, relay.Address, tag)]);
        await Until(() => call.Caller.State == CallState.Connected && call.Caller.Quality.StartsWith("напрямую") && call.Callee.Quality.StartsWith("напрямую"), "прямой путь");
        var direct = _socketB.Address;
        _socketA.Lose = () => false;
        _socketA.LocalIps = [];
        // Телефоны перестали видеть друг друга: остался только посредник.
        _socketA.Blocked = direct;
        _socketB.Blocked = _socketA.Address;
        await Until(() => call.Caller.Quality.StartsWith("через") && call.Callee.Quality.StartsWith("через") && call.Caller.State == CallState.Connected, "обход");
        Assert.True(await Talk(call.Callee, call.Caller, 500) > 0.8);
    }

    [Fact]
    public async Task Bad_network_does_not_break_the_call()
    {
        _socketA.Lose = _socketB.Lose = () => Chance(0.1);
        _socketA.DelayMs = _socketB.DelayMs = () => { lock (_random) return _random.Next(40); };
        var call = Connect(loseSignal: () => _random.NextDouble() < 0.2);
        await Connected(call);
        var share = await Talk(call.Caller, call.Callee, 440, 3);
        Assert.True(share > 0.5, $"слышно только {share:0.00}: {call.Callee.Quality}");
    }

    /// <summary>
    /// Рукопожатие одной из сторон поначалу не доходит. Библиотека DTLS в таком случае зацикливалась или ждала до 16 секунд.
    /// </summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Handshake_survives_lost_answers(bool isCallerMute)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        (isCallerMute ? _socketA : _socketB).LosePacket = packet => packet[0] is >= 20 and < 64 && clock.ElapsedMilliseconds < 1200;
        var call = Connect();
        await Connected(call);
        Assert.InRange(clock.ElapsedMilliseconds, 1200, 8000);
        Assert.True(await Talk(call.Caller, call.Callee, 440) > 0.8);
    }

    [Fact]
    public async Task Lost_connection_comes_back()
    {
        var call = Connect();
        await Connected(call);
        _socketA.IsCut = true;
        await Until(() => call.Caller.State == CallState.Lost && call.Callee.State == CallState.Lost, "потеря");
        _socketA.IsCut = false;
        await Connected(call);
        Assert.True(await Talk(call.Caller, call.Callee, 440) > 0.8);
    }

    [Fact]
    public async Task Muting_is_visible_and_silent()
    {
        var call = Connect();
        await Connected(call);
        call.Caller.IsMuted = true;
        await Until(() => call.Callee.IsRemoteMuted, "отметка");
        Assert.True(await Talk(call.Caller, call.Callee, 440, 1) < 0.1);
        call.Caller.IsMuted = false;
        await Until(() => !call.Callee.IsRemoteMuted, "отметка снята");
        Assert.True(await Talk(call.Caller, call.Callee, 440) > 0.8);
    }

    [Fact]
    public async Task Someone_else_with_another_key_cannot_join()
    {
        CallSession a = null, b = null;
        var alien = (byte[])_key.Clone();
        alien[130] ^= 1;
        a = new CallSession(new() { Key = _key, IsOutgoing = true, IsDirectAllowed = true }, _socketA, p => b?.ReceiveSignal(p));
        b = new CallSession(new() { Key = alien, IsDirectAllowed = true }, _socketB, p => a.ReceiveSignal(p));
        _garbage.AddRange([a, b]);
        b.Start();
        a.Start();
        await Task.Delay(1500, Token);
        Assert.Equal((CallState.Connecting, CallState.Connecting), (a.State, b.State));
    }

    public void Dispose()
    {
        foreach (var item in _garbage)
            item.Dispose();
        _socketA.Dispose();
        _socketB.Dispose();
    }
}
