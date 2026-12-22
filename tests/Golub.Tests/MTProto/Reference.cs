using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Golub.MTProto;

namespace Golub.Tests;

/// <summary>Платформенная часть криптографии для тестов. Случайные байты можно задать заранее.</summary>
sealed class TestCrypto(params byte[][] scripted) : ICrypto
{
    readonly Queue<byte[]> _scripted = new(scripted);

    public byte[] RandomBytes(int count)
    {
        if (_scripted.Count == 0)
            return RandomNumberGenerator.GetBytes(count);
        var next = _scripted.Dequeue();
        Assert.Equal(next.Length, count);
        return [.. next];
    }

    public byte[] Sha1(byte[] data, int offset, int count) => SHA1.HashData(data.AsSpan(offset, count));

    public byte[] Sha256(byte[] data, int offset, int count) => SHA256.HashData(data.AsSpan(offset, count));

    public byte[] Pbkdf2Sha512(byte[] password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA512, 64);
}

/// <summary>
/// Вторая, независимая реализация на System.Security.Cryptography. На ней работают эталоны и имитация сервера:
/// одинаковая ошибка в клиенте и сервере осталась бы незамеченной.
/// </summary>
static class Reference
{
    public static byte[] Ige(ReadOnlySpan<byte> data, byte[] key, byte[] iv, bool encrypt)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var result = new byte[data.Length];
        byte[] previousCipher = iv[..16], previousPlain = iv[16..];
        for (var i = 0; i < data.Length; i += 16)
        {
            var block = data.Slice(i, 16).ToArray();
            var (before, after) = encrypt ? (previousCipher, previousPlain) : (previousPlain, previousCipher);
            var x = Xor(block, before);
            x = Xor(encrypt ? aes.EncryptEcb(x, PaddingMode.None) : aes.DecryptEcb(x, PaddingMode.None), after);
            x.CopyTo(result, i);
            (previousCipher, previousPlain) = encrypt ? (x, block) : (block, x);
        }
        return result;
    }

    /// <summary>AES-CTR: гамма для <paramref name="length"/> байт с начала потока.</summary>
    public static byte[] CtrStream(byte[] key, byte[] iv, int length)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var counter = new UInt128(BinaryPrimitives.ReadUInt64BigEndian(iv), BinaryPrimitives.ReadUInt64BigEndian(iv.AsSpan(8)));
        var blocks = new byte[(length + 15) / 16 * 16];
        for (var i = 0; i < blocks.Length; i += 16)
            BinaryPrimitives.WriteUInt128BigEndian(blocks.AsSpan(i), counter++);
        return aes.EncryptEcb(blocks, PaddingMode.None)[..length];
    }

    /// <summary>Обратное к RSA_PAD: возвращает данные с заполнением, 192 байта.</summary>
    public static byte[] UndoRsaPad(byte[] encrypted, RSAParameters key)
    {
        static BigInteger Number(byte[] value) => new(value, isUnsigned: true, isBigEndian: true);
        var plain = BigInteger.ModPow(Number(encrypted), Number(key.D), Number(key.Modulus)).ToByteArray(isUnsigned: true, isBigEndian: true);
        plain = [.. new byte[256 - plain.Length], .. plain];
        var tempKey = Xor(plain.AsSpan(0, 32), SHA256.HashData(plain.AsSpan(32)));
        var withHash = Ige(plain.AsSpan(32), tempKey, new byte[32], encrypt: false);
        byte[] data = [.. withHash[..192].Reverse()];
        Assert.Equal(SHA256.HashData([.. tempKey, .. data]), withHash[192..]);
        return data;
    }

    /// <summary>Ключ и вектор AES для одного сообщения; x — 0 от клиента, 8 от сервера.</summary>
    public static (byte[] Key, byte[] Iv) MessageKeys(byte[] key, byte[] msgKey, int x)
    {
        var a = SHA256.HashData([.. msgKey, .. key[x..(x + 36)]]);
        var b = SHA256.HashData([.. key[(40 + x)..(76 + x)], .. msgKey]);
        return ([.. a[..8], .. b[8..24], .. a[24..]], [.. b[..8], .. a[8..24], .. b[24..]]);
    }

    /// <param name="data">Сообщение с заголовком и заполнением.</param>
    public static byte[] EncryptFromServer(byte[] key, byte[] data)
    {
        var msgKey = SHA256.HashData([.. key[96..128], .. data])[8..24];
        var (aesKey, aesIv) = MessageKeys(key, msgKey, 8);
        return [.. SHA1.HashData(key)[12..], .. msgKey, .. Ige(data, aesKey, aesIv, encrypt: true)];
    }

    /// <summary>Облачный пароль: число x из https://core.telegram.org/api/srp</summary>
    public static byte[] PasswordHash(string password, byte[] salt1, byte[] salt2)
    {
        static byte[] Salted(byte[] data, byte[] salt) => SHA256.HashData([.. salt, .. data, .. salt]);
        var first = Salted(Salted(Encoding.UTF8.GetBytes(password), salt1), salt2);
        return Salted(Rfc2898DeriveBytes.Pbkdf2(first, salt1, 100000, HashAlgorithmName.SHA512, 64), salt2);
    }

    public static byte[] Xor(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        var result = new byte[a.Length];
        for (var i = 0; i < result.Length; i++)
            result[i] = (byte)(a[i] ^ b[i]);
        return result;
    }
}
