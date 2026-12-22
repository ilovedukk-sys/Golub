using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Golub.MTProto;
using Golub.TL;

namespace Golub.Tests;

public class CryptoTests
{
    static readonly ICrypto Crypto = new TestCrypto();

    [Fact]
    public void Aes_matches_the_FIPS_197_example()
    {
        var key = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        var data = Convert.FromHexString("00112233445566778899aabbccddeeff");
        AesIge.Encrypt(data, 0, 16, key, new byte[32]);
        Assert.Equal("8ea2b7ca516745bfeafc49904b496089", Convert.ToHexStringLower(data));
    }

    [Fact]
    public void Ige_matches_dotnet_aes()
    {
        for (var blocks = 0; blocks < 40; blocks++)
        {
            byte[] key = Random(32), iv = Random(32), data = Random(blocks * 16);
            // Смещение: в реальных пакетах данные начинаются не с нуля.
            byte[] buffer = [1, 2, 3, .. data, 4, 5];
            AesIge.Encrypt(buffer, 3, data.Length, key, iv);
            Assert.Equal([1, 2, 3, .. Reference.Ige(data, key, iv, encrypt: true), 4, 5], buffer);
            AesIge.Decrypt(buffer, 3, data.Length, key, iv);
            Assert.Equal([1, 2, 3, .. data, 4, 5], buffer);
        }
    }

    [Fact]
    public void Ctr_continues_between_calls_and_carries_the_counter()
    {
        var key = Random(32);
        // Счётчик переполняет младшие 15 байт.
        byte[] iv = [7, .. Enumerable.Repeat((byte)255, 15)];
        var stream = Reference.CtrStream(key, iv, 5000);
        var ctr = new AesCtr(key, iv);
        var actual = new byte[5000];
        for (int position = 0, size = 0; position < actual.Length; position += size, size++)
            ctr.Transform(actual, position, Math.Min(size, actual.Length - position));
        Assert.Equal(stream, actual);
    }

    [Theory]
    [InlineData(1786331737, 1880278339)]
    [InlineData(3, 5)]
    [InlineData(3037000493, 3037000453)] // почти 2^63
    [InlineData(2147483647, 2147483647)] // квадрат простого
    [InlineData(3, 2147483647)]
    public void Pq_is_factorized(long a, long b)
    {
        PqFactorizer.Factorize(BigEndian((BigInteger)a * b), out var p, out var q);
        Assert.Equal(BigEndian(Math.Min(a, b)), p);
        Assert.Equal(BigEndian(Math.Max(a, b)), q);
    }

    [Fact]
    public void Random_pq_are_factorized()
    {
        for (var i = 0; i < 200; i++)
        {
            long a = Prime(), b = Prime();
            PqFactorizer.Factorize(BigEndian((BigInteger)a * b), out var p, out var q);
            Assert.Equal((Math.Min(a, b), Math.Max(a, b)), ((long)Bytes.ToBigInteger(p), (long)Bytes.ToBigInteger(q)));
        }

        static long Prime()
        {
            while (true)
            {
                var n = RandomNumberGenerator.GetInt32(1 << 29, 1 << 30) * 2L + 1;
                if (Enumerable.Range(1, 23170).Select(i => i * 2 + 1).All(d => n % d != 0))
                    return n;
            }
        }
    }

    [Theory]
    [InlineData("00")]
    [InlineData("06")] // чётное
    [InlineData("7fffffed")] // простое
    [InlineData("ffffffffffffffff")] // больше 2^63
    [InlineData("0100000000000000000001")]
    public void Bad_pq_is_rejected(string pq)
    {
        Assert.Throws<MtpSecurityException>(() => PqFactorizer.Factorize(Convert.FromHexString(pq), out _, out _));
    }

    [Fact]
    public void Server_keys_have_the_published_fingerprints()
    {
        Assert.Equal(unchecked((long)0xb25898df208d2603), RsaKey.ForServers(true, Crypto).Fingerprint);
        Assert.Equal(unchecked((long)0xd09d1d85de64fd85), RsaKey.ForServers(false, Crypto).Fingerprint);
    }

    [Fact]
    public void Rsa_pad_is_undone_by_the_private_key()
    {
        using var rsa = RSA.Create(2048);
        var secret = rsa.ExportParameters(true);
        var key = new RsaKey(secret.Modulus, secret.Exponent, Crypto);
        for (var length = 96; length <= 144; length += 4)
        {
            var data = Random(length);
            var encrypted = key.Encrypt(data, Crypto);
            Assert.Equal(256, encrypted.Length);
            Assert.Equal(data, Reference.UndoRsaPad(encrypted, secret)[..length]);
        }
        Assert.Throws<TLException>(() => key.Encrypt(new byte[145], Crypto));
    }

    [Fact]
    public void Dh_group_is_checked()
    {
        var p = SamplePrime();
        for (var g = -1; g < 10; g++)
        {
            // Критерий Эйлера: g — квадратичный вычет, если g^((p-1)/2) = 1.
            if (g is >= 2 and <= 7 && BigInteger.ModPow(g, p >> 1, p) == 1)
                DhParameters.CheckGroup(p, g, Crypto);
            else
                Rejected(() => DhParameters.CheckGroup(p, g, Crypto));
        }

        Rejected(() => DhParameters.CheckGroup(p >> 1, 4, Crypto)); // простое, но 2047 бит
        Rejected(() => DhParameters.CheckGroup(p + 2, 4, Crypto)); // составное
        Rejected(() => DhParameters.CheckGroup(p * 2 + 1, 4, Crypto)); // 2049 бит
        // Простое, но (p - 1) / 2 составное: секрет можно было бы частично вычислить.
        var unsafePrime = BigInteger.Pow(2, 2048) - 1557;
        Assert.Equal(1, BigInteger.ModPow(2, unsafePrime - 1, unsafePrime));
        Rejected(() => DhParameters.CheckGroup(unsafePrime, 4, Crypto));
    }

    [Fact]
    public void Unknown_safe_prime_is_accepted()
    {
        // Группа 14 из RFC 3526: безопасное простое на 2048 бит, которого нет в приложении.
        var p = Bytes.ToBigInteger(Convert.FromHexString(
            "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DD" +
            "EF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED" +
            "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3DC2007CB8A163BF0598DA48361C55D39A69163FA8FD24CF5F" +
            "83655D23DCA3AD961C62F356208552BB9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B" +
            "E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF6955817183995497CEA956AE515D2261898FA0510" +
            "15728E5A8AACAA68FFFFFFFFFFFFFFFF"));
        DhParameters.CheckGroup(p, 2, Crypto);
    }

    [Fact]
    public void Dh_public_value_is_checked()
    {
        var p = SamplePrime();
        var margin = BigInteger.Pow(2, 2048 - 64);
        DhParameters.CheckPublicValue(margin, p);
        DhParameters.CheckPublicValue(p - margin, p);
        foreach (var bad in new[] { 0, 1, margin - 1, p - margin + 1, p - 1, p, p + margin })
            Rejected(() => DhParameters.CheckPublicValue(bad, p));
    }

    [Fact]
    public void Messages_match_telethon()
    {
        foreach (var line in Repository.Fixture("telethon-crypto.jsonl"))
        {
            var v = JsonDocument.Parse(line).RootElement;
            byte[] Hex(string name) => Convert.FromHexString(v.GetProperty(name).GetString());
            long Long(string name) => v.GetProperty(name).GetInt64();

            var key = new AuthKey(Hex("key"), Crypto);
            byte[] packet = [.. BitConverter.GetBytes(key.Id), .. Hex("packet")];
            if (v.GetProperty("client").GetBoolean())
            {
                var cipher = new MessageCipher(key, new TestCrypto(Hex("padding")));
                Assert.Equal(packet, cipher.Encrypt(Long("salt"), Long("session"), Long("msg_id"), (int)Long("seq_no"), Hex("body")));
                continue;
            }
            // Транспорт добавляет до 15 байт в конец пакета.
            var message = new MessageCipher(key, Crypto).Decrypt([.. packet, .. Random(line.Length % 16)]);
            Assert.Equal((Long("session"), Long("msg_id"), (int)Long("seq_no")), (message.SessionId, message.MsgId, message.SeqNo));
            Assert.Equal(Hex("body"), message.Body.ReadFixed(message.Body.Remaining));
        }
    }

    [Fact]
    public void Any_changed_bit_in_a_message_is_detected()
    {
        var v = JsonDocument.Parse(Repository.Fixture("telethon-crypto.jsonl")[1]).RootElement;
        var key = new AuthKey(Convert.FromHexString(v.GetProperty("key").GetString()), Crypto);
        byte[] packet = [.. BitConverter.GetBytes(key.Id), .. Convert.FromHexString(v.GetProperty("packet").GetString())];
        var cipher = new MessageCipher(key, Crypto);
        cipher.Decrypt([.. packet]);
        for (var i = 0; i < packet.Length; i++)
        {
            byte[] changed = [.. packet];
            changed[i] ^= (byte)(1 << i % 8);
            Assert.Throws<MtpSecurityException>(() => cipher.Decrypt(changed));
        }
        for (var length = 0; length < packet.Length; length++)
            Assert.Throws<MtpSecurityException>(() => cipher.Decrypt(packet[..length]));
    }

    [Theory]
    [InlineData(20, 20, 12, true)]
    [InlineData(20, 20, 1020, true)]
    [InlineData(20, 20, 1036, false)] // заполнение длиннее 1024
    [InlineData(28, 28, 4, false)] // короче 12
    [InlineData(20, 40, 12, false)] // длина больше самого сообщения
    [InlineData(20, 18, 12, false)] // не кратна четырём
    [InlineData(20, 0, 12, false)]
    [InlineData(20, -4, 12, false)]
    [InlineData(20, int.MinValue, 12, false)]
    public void Length_and_padding_are_checked_even_if_msg_key_is_right(int size, int declared, int padding, bool isValid)
    {
        var key = new AuthKey(Random(256), Crypto);
        byte[] data = [.. new byte[28], .. BitConverter.GetBytes(declared), .. new byte[size + padding]];
        Assert.Equal(0, data.Length % 16);
        var packet = Reference.EncryptFromServer(key.Data, data);
        if (isValid)
            Assert.Equal(size, new MessageCipher(key, Crypto).Decrypt(packet).Body.Remaining);
        else
            Rejected(() => new MessageCipher(key, Crypto).Decrypt(packet));
    }

    static BigInteger SamplePrime() =>
        Bytes.ToBigInteger(HandshakeTests.ServerInner.DhPrime);

    static void Rejected(Action check) => Assert.Throws<MtpSecurityException>(check);

    static byte[] Random(int count) => RandomNumberGenerator.GetBytes(count);

    static byte[] BigEndian(BigInteger value) => value.ToByteArray(isUnsigned: true, isBigEndian: true);

    [Fact]
    public void Speed_can_be_measured()
    {
        var tests = SpeedTest.Tests(new TestCrypto()).ToList();
        Assert.Equal(5, tests.Select(t => t.Key).Distinct().Count());
        Assert.All(tests, t => Assert.True(SpeedTest.Measure(t.Value) > TimeSpan.Zero));
    }
}
