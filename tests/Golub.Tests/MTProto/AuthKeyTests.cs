using System.Numerics;
using Golub.MTProto;
using Golub.TL.Proto;

namespace Golub.Tests;

/// <summary>Создание ключа с имитацией сервера, в том числе с поддельными ответами.</summary>
public class AuthKeyTests : ClientFixture
{
    [Fact]
    public async Task Key_is_created_once_and_reused_after_restart()
    {
        await Call(NewClient(), 1);
        var saved = Store.States[2];
        Assert.Equal(256, saved.AuthKey.Length);
        Assert.Equal(Server.Salt, saved.Salt);
        Assert.Equal(2, Server.LastHandshakeDc);

        await Call(NewClient(), 2);
        Assert.Equal(1, Server.KeysCreated);
    }

    [Fact]
    public async Task Test_servers_have_their_own_dc_numbers()
    {
        IsTest = true;
        await Call(NewClient(), 1);
        Assert.Equal(10002, Server.LastHandshakeDc);
    }

    [Fact]
    public async Task Server_may_ask_for_another_b()
    {
        Server.DhResult = attempt => attempt < 3 ? 2 : 1;
        await Call(NewClient(), 1);
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Refusal_starts_the_exchange_again()
    {
        var refusals = 2;
        Server.DhResult = _ => refusals-- > 0 ? 3 : 1;
        await Call(NewClient(), 1);
        Assert.Equal(2, Errors.Count);
        Assert.All(Errors, e => Assert.IsType<MtpTransportException>(e));
    }

    static readonly BigInteger P = new(HandshakeTests.ServerInner.DhPrime, isUnsigned: true, isBigEndian: true);

    public static TheoryData<string> Forgeries => [.. Forge.Keys];

    static readonly Dictionary<string, Action<FakeServer>> Forge = new()
    {
        ["resPQ: чужой nonce"] = s => s.OnResPQ = m => m.Nonce = Flip(m.Nonce),
        ["resPQ: неизвестный ключ RSA"] = s => s.OnResPQ = m => m.ServerPublicKeyFingerprints = [1, 2, 3],
        ["resPQ: pq простое"] = s => s.OnResPQ = m => m.Pq = [0x7f, 0xff, 0xff, 0xed],
        ["параметры: чужой nonce"] = s => s.OnDHParams = m => m.Nonce = Flip(m.Nonce),
        ["параметры: чужой server_nonce"] = s => s.OnDHParams = m => m.ServerNonce = Flip(m.ServerNonce),
        ["параметры: изменён хеш"] = s => s.OnDHParams = m => m.EncryptedAnswer = Flip(m.EncryptedAnswer),
        ["параметры: изменён последний блок"] = s => s.OnDHParams = m => m.EncryptedAnswer[^17] ^= 1,
        ["параметры: обрезаны"] = s => s.OnDHParams = m => m.EncryptedAnswer = m.EncryptedAnswer[..^1],
        ["внутри: чужой nonce"] = s => s.OnDHInner = m => m.Nonce = Flip(m.Nonce),
        ["внутри: чужой server_nonce"] = s => s.OnDHInner = m => m.ServerNonce = Flip(m.ServerNonce),
        ["внутри: составное dh_prime"] = s => s.OnDHInner = m => m.DhPrime = Big(P + 24),
        ["внутри: короткое dh_prime"] = s => s.OnDHInner = m => m.DhPrime = [23],
        ["внутри: неподходящее g"] = s => s.OnDHInner = m => m.G = 2,
        ["внутри: g_a = 0"] = s => s.OnDHInner = m => m.GA = [0],
        ["внутри: g_a = 1"] = s => s.OnDHInner = m => m.GA = [1],
        ["внутри: g_a = p - 1"] = s => s.OnDHInner = m => m.GA = Big(P - 1),
        ["внутри: g_a слишком мало"] = s => s.OnDHInner = m => m.GA = Big(BigInteger.One << 1983),
        ["итог: чужой nonce"] = s => s.OnDHAnswer = (_, m) => With((DhGenOk)m, a => a.Nonce = Flip(a.Nonce)),
        ["итог: чужой server_nonce"] = s => s.OnDHAnswer = (_, m) => With((DhGenOk)m, a => a.ServerNonce = Flip(a.ServerNonce)),
        ["итог: неверный хеш"] = s => s.OnDHAnswer = (_, m) => With((DhGenOk)m, a => a.NewNonceHash1 = Flip(a.NewNonceHash1)),
        ["итог: повтор с неверным хешем"] = s => s.OnDHAnswer = (_, m) =>
            new DhGenRetry { Nonce = ((DhGenOk)m).Nonce, ServerNonce = ((DhGenOk)m).ServerNonce, NewNonceHash2 = ((DhGenOk)m).NewNonceHash1 },
        ["итог: отказ с неверным хешем"] = s => s.OnDHAnswer = (_, m) =>
            new DhGenFail { Nonce = ((DhGenOk)m).Nonce, ServerNonce = ((DhGenOk)m).ServerNonce, NewNonceHash3 = ((DhGenOk)m).NewNonceHash1 },
    };

    [Theory]
    [MemberData(nameof(Forgeries))]
    public async Task Forged_answer_never_becomes_a_key(string forgery)
    {
        Forge[forgery](Server);
        var client = NewClient();
        var call = Call(client, 1);
        await Until(() => Errors.Count >= 2);
        Assert.All(Errors, e => Assert.IsType<MtpSecurityException>(e));
        Assert.Empty(Store.States);
        Assert.False(call.IsCompleted);
        Assert.Empty(Server.Calls);
        // Подделку нужно заметить сразу, а не на последнем шаге, когда ключ уже согласован.
        Assert.Equal(forgery.StartsWith("итог"), Server.KeysCreated > 0);
    }

    [Fact]
    public async Task Client_recovers_when_the_forger_is_gone()
    {
        Server.OnDHInner = m => m.GA = [1];
        var call = Call(NewClient(), 1);
        await Until(() => !Errors.IsEmpty);
        Server.OnDHInner = _ => { };
        await call;
        AssertExecutedOnce(1);
    }

    static byte[] Flip(byte[] value)
    {
        byte[] result = [.. value];
        result[^1] ^= 0x80;
        return result;
    }

    static byte[] Big(BigInteger value) => value.ToByteArray(isUnsigned: true, isBigEndian: true);

    static T With<T>(T value, Action<T> change)
    {
        change(value);
        return value;
    }
}
