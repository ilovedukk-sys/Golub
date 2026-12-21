using System;
using System.Numerics;

namespace Golub.MTProto
{
    internal static class Bytes
    {
        public static byte[] Concat(params byte[][] parts)
        {
            var length = 0;
            foreach (var part in parts)
                length += part.Length;
            var result = new byte[length];
            var position = 0;
            foreach (var part in parts)
            {
                Buffer.BlockCopy(part, 0, result, position, part.Length);
                position += part.Length;
            }
            return result;
        }

        public static byte[] Slice(byte[] data, int offset, int count)
        {
            var result = new byte[count];
            Buffer.BlockCopy(data, offset, result, 0, count);
            return result;
        }

        public static bool AreEqual(byte[] a, byte[] b)
        {
            return a.Length == b.Length && AreEqual(a, 0, b);
        }

        /// <summary>Сравнивает b с частью a. Время не зависит от того, где найдено различие.</summary>
        public static bool AreEqual(byte[] a, int offset, byte[] b)
        {
            var difference = 0;
            for (var i = 0; i < b.Length; i++)
                difference |= a[offset + i] ^ b[i];
            return difference == 0;
        }

        public static long ToInt64(byte[] data, int offset)
        {
            var result = 0L;
            for (var i = 7; i >= 0; i--)
                result = result << 8 | data[offset + i];
            return result;
        }

        public static int ToInt32(byte[] data, int offset)
        {
            return data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24;
        }

        public static void WriteInt32(byte[] data, int offset, int value)
        {
            for (var i = 0; i < 4; i++)
                data[offset + i] = (byte)(value >> 8 * i);
        }

        /// <summary>Большие числа в протоколе беззнаковые и записаны старшим байтом вперёд.</summary>
        public static BigInteger ToBigInteger(byte[] bigEndian)
        {
            var little = new byte[bigEndian.Length + 1]; // последний нулевой байт — знак «плюс»
            for (var i = 0; i < bigEndian.Length; i++)
                little[i] = bigEndian[bigEndian.Length - 1 - i];
            return new BigInteger(little);
        }

        /// <param name="length">Длина с ведущими нулями; 0 — наименьшая возможная.</param>
        public static byte[] FromBigInteger(BigInteger value, int length = 0)
        {
            var little = value.ToByteArray();
            var significant = little.Length;
            while (significant > 1 && little[significant - 1] == 0)
                significant--;
            var result = new byte[Math.Max(length, significant)];
            for (var i = 0; i < significant; i++)
                result[result.Length - 1 - i] = little[i];
            return result;
        }
    }
}
