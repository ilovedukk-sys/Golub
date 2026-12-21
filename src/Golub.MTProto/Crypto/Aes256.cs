using System;

namespace Golub.MTProto
{
    /// <summary>
    /// Блочный шифр AES-256. Написан на C#, потому что режим IGE обрабатывает блоки по цепочке,
    /// а вызов системного шифра ради каждых 16 байт на телефоне слишком дорог.
    /// </summary>
    internal sealed class Aes256
    {
        private const int Rounds = 14;

        private static readonly byte[] SBox = new byte[256];
        private static readonly byte[] InverseSBox = new byte[256];
        private static readonly uint[][] EncryptTables = NewTables();
        private static readonly uint[][] DecryptTables = NewTables();

        private readonly uint[] _keys = new uint[4 * (Rounds + 1)];

        static Aes256()
        {
            // S-блок: обратный элемент в GF(2^8) и аффинное преобразование. p пробегает степени 3, q — обратные.
            byte p = 1, q = 1;
            do
            {
                p = (byte)(p ^ Double(p));
                q ^= (byte)(q << 1);
                q ^= (byte)(q << 2);
                q ^= (byte)(q << 4);
                if ((q & 0x80) != 0)
                    q ^= 0x09;
                SetSBox(p, (byte)(q ^ RotateLeft(q, 1) ^ RotateLeft(q, 2) ^ RotateLeft(q, 3) ^ RotateLeft(q, 4) ^ 0x63));
            } while (p != 1);
            SetSBox(0, 0x63);

            for (var i = 0; i < 256; i++)
            {
                var s = SBox[i];
                FillTables(EncryptTables, i, Word(Double(s), s, s, (byte)(s ^ Double(s))));
                var v = InverseSBox[i];
                byte v2 = Double(v), v4 = Double(v2), v8 = Double(v4);
                FillTables(DecryptTables, i,
                    Word((byte)(v8 ^ v4 ^ v2), (byte)(v8 ^ v), (byte)(v8 ^ v4 ^ v), (byte)(v8 ^ v2 ^ v)));
            }
        }

        /// <summary>Один экземпляр либо шифрует, либо расшифровывает: наборы ключей раундов разные.</summary>
        public Aes256(byte[] key, bool forEncryption)
        {
            if (key.Length != 32)
                throw new ArgumentException("Ключ AES-256 занимает 32 байта", nameof(key));
            for (var i = 0; i < 8; i++)
                _keys[i] = Word(key[4 * i], key[4 * i + 1], key[4 * i + 2], key[4 * i + 3]);
            byte round = 1;
            for (var i = 8; i < _keys.Length; i++)
            {
                var t = _keys[i - 1];
                if (i % 8 == 0)
                {
                    t = SubWord(t << 8 | t >> 24) ^ (uint)round << 24;
                    round = Double(round);
                }
                else if (i % 8 == 4)
                {
                    t = SubWord(t);
                }
                _keys[i] = _keys[i - 8] ^ t;
            }

            if (!forEncryption)
                InvertKeys();
        }

        public void Encrypt(ref uint a, ref uint b, ref uint c, ref uint d)
        {
            var k = _keys;
            uint[] t0 = EncryptTables[0], t1 = EncryptTables[1], t2 = EncryptTables[2], t3 = EncryptTables[3];
            uint a0 = a ^ k[0], b0 = b ^ k[1], c0 = c ^ k[2], d0 = d ^ k[3];
            var i = 4;
            for (; i < 4 * Rounds; i += 4)
            {
                var a1 = t0[a0 >> 24] ^ t1[(byte)(b0 >> 16)] ^ t2[(byte)(c0 >> 8)] ^ t3[(byte)d0] ^ k[i];
                var b1 = t0[b0 >> 24] ^ t1[(byte)(c0 >> 16)] ^ t2[(byte)(d0 >> 8)] ^ t3[(byte)a0] ^ k[i + 1];
                var c1 = t0[c0 >> 24] ^ t1[(byte)(d0 >> 16)] ^ t2[(byte)(a0 >> 8)] ^ t3[(byte)b0] ^ k[i + 2];
                var d1 = t0[d0 >> 24] ^ t1[(byte)(a0 >> 16)] ^ t2[(byte)(b0 >> 8)] ^ t3[(byte)c0] ^ k[i + 3];
                a0 = a1;
                b0 = b1;
                c0 = c1;
                d0 = d1;
            }
            a = LastRound(SBox, a0, b0, c0, d0) ^ k[i];
            b = LastRound(SBox, b0, c0, d0, a0) ^ k[i + 1];
            c = LastRound(SBox, c0, d0, a0, b0) ^ k[i + 2];
            d = LastRound(SBox, d0, a0, b0, c0) ^ k[i + 3];
        }

        public void Decrypt(ref uint a, ref uint b, ref uint c, ref uint d)
        {
            var k = _keys;
            uint[] t0 = DecryptTables[0], t1 = DecryptTables[1], t2 = DecryptTables[2], t3 = DecryptTables[3];
            uint a0 = a ^ k[0], b0 = b ^ k[1], c0 = c ^ k[2], d0 = d ^ k[3];
            var i = 4;
            for (; i < 4 * Rounds; i += 4)
            {
                var a1 = t0[a0 >> 24] ^ t1[(byte)(d0 >> 16)] ^ t2[(byte)(c0 >> 8)] ^ t3[(byte)b0] ^ k[i];
                var b1 = t0[b0 >> 24] ^ t1[(byte)(a0 >> 16)] ^ t2[(byte)(d0 >> 8)] ^ t3[(byte)c0] ^ k[i + 1];
                var c1 = t0[c0 >> 24] ^ t1[(byte)(b0 >> 16)] ^ t2[(byte)(a0 >> 8)] ^ t3[(byte)d0] ^ k[i + 2];
                var d1 = t0[d0 >> 24] ^ t1[(byte)(c0 >> 16)] ^ t2[(byte)(b0 >> 8)] ^ t3[(byte)a0] ^ k[i + 3];
                a0 = a1;
                b0 = b1;
                c0 = c1;
                d0 = d1;
            }
            a = LastRound(InverseSBox, a0, d0, c0, b0) ^ k[i];
            b = LastRound(InverseSBox, b0, a0, d0, c0) ^ k[i + 1];
            c = LastRound(InverseSBox, c0, b0, a0, d0) ^ k[i + 2];
            d = LastRound(InverseSBox, d0, c0, b0, a0) ^ k[i + 3];
        }

        public static uint Load(byte[] data, int offset)
        {
            return Word(data[offset], data[offset + 1], data[offset + 2], data[offset + 3]);
        }

        public static void Store(byte[] data, int offset, uint value)
        {
            data[offset] = (byte)(value >> 24);
            data[offset + 1] = (byte)(value >> 16);
            data[offset + 2] = (byte)(value >> 8);
            data[offset + 3] = (byte)value;
        }

        // Для расшифровки раунды идут в обратном порядке, а средние ключи проходят обратный MixColumns.
        private void InvertKeys()
        {
            for (int i = 0, j = 4 * Rounds; i < j; i += 4, j -= 4)
            {
                for (var n = 0; n < 4; n++)
                {
                    var t = _keys[i + n];
                    _keys[i + n] = _keys[j + n];
                    _keys[j + n] = t;
                }
            }
            for (var i = 4; i < 4 * Rounds; i++)
            {
                var t = SubWord(_keys[i]);
                _keys[i] = DecryptTables[0][t >> 24] ^ DecryptTables[1][(byte)(t >> 16)] ^
                           DecryptTables[2][(byte)(t >> 8)] ^ DecryptTables[3][(byte)t];
            }
        }

        private static uint LastRound(byte[] box, uint a, uint b, uint c, uint d)
        {
            return Word(box[a >> 24], box[(byte)(b >> 16)], box[(byte)(c >> 8)], box[(byte)d]);
        }

        private static uint SubWord(uint x)
        {
            return LastRound(SBox, x, x, x, x);
        }

        private static uint Word(byte a, byte b, byte c, byte d)
        {
            return (uint)a << 24 | (uint)b << 16 | (uint)c << 8 | d;
        }

        private static byte Double(byte x)
        {
            return (byte)(x << 1 ^ ((x & 0x80) != 0 ? 0x1b : 0));
        }

        private static byte RotateLeft(byte x, int n)
        {
            return (byte)(x << n | x >> 8 - n);
        }

        private static void SetSBox(byte x, byte s)
        {
            SBox[x] = s;
            InverseSBox[s] = x;
        }

        private static uint[][] NewTables()
        {
            return new[] { new uint[256], new uint[256], new uint[256], new uint[256] };
        }

        private static void FillTables(uint[][] tables, int index, uint value)
        {
            foreach (var table in tables)
            {
                table[index] = value;
                value = value >> 8 | value << 24;
            }
        }
    }
}
