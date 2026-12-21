using System;

namespace Golub.MTProto
{
    /// <summary>AES-256 в режиме IGE. Данные изменяются на месте.</summary>
    internal static class AesIge
    {
        public static void Encrypt(byte[] data, int offset, int count, byte[] key, byte[] iv)
        {
            Transform(data, offset, count, key, iv, true);
        }

        public static void Decrypt(byte[] data, int offset, int count, byte[] key, byte[] iv)
        {
            Transform(data, offset, count, key, iv, false);
        }

        // Шифрование:   C[i] = E(P[i] ^ C[i-1]) ^ P[i-1].
        // Расшифровка:  P[i] = D(C[i] ^ P[i-1]) ^ C[i-1].
        // Отличаются только ролью половин iv: сначала в нём C[-1], затем P[-1].
        private static void Transform(byte[] data, int offset, int count, byte[] key, byte[] iv, bool encrypt)
        {
            if (count % 16 != 0 || iv.Length != 32)
                throw new ArgumentException("Данные должны делиться на блоки по 16 байт, вектор — занимать 32 байта");
            var aes = new Aes256(key, encrypt);
            int output = encrypt ? 0 : 16, input = 16 - output;
            uint o0 = Aes256.Load(iv, output), o1 = Aes256.Load(iv, output + 4);
            uint o2 = Aes256.Load(iv, output + 8), o3 = Aes256.Load(iv, output + 12);
            uint i0 = Aes256.Load(iv, input), i1 = Aes256.Load(iv, input + 4);
            uint i2 = Aes256.Load(iv, input + 8), i3 = Aes256.Load(iv, input + 12);

            for (var end = offset + count; offset < end; offset += 16)
            {
                uint x0 = Aes256.Load(data, offset), x1 = Aes256.Load(data, offset + 4);
                uint x2 = Aes256.Load(data, offset + 8), x3 = Aes256.Load(data, offset + 12);
                o0 ^= x0;
                o1 ^= x1;
                o2 ^= x2;
                o3 ^= x3;
                if (encrypt)
                    aes.Encrypt(ref o0, ref o1, ref o2, ref o3);
                else
                    aes.Decrypt(ref o0, ref o1, ref o2, ref o3);
                Aes256.Store(data, offset, o0 ^= i0);
                Aes256.Store(data, offset + 4, o1 ^= i1);
                Aes256.Store(data, offset + 8, o2 ^= i2);
                Aes256.Store(data, offset + 12, o3 ^= i3);
                i0 = x0;
                i1 = x1;
                i2 = x2;
                i3 = x3;
            }
        }
    }
}
