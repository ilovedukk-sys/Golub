using System;

namespace Golub.Calls
{
    /// <summary>Числа в сетевом порядке байтов: старший впереди.</summary>
    internal static class Bits
    {
        public static ushort Read16(byte[] data, int at)
        {
            return (ushort)(data[at] << 8 | data[at + 1]);
        }

        public static uint Read32(byte[] data, int at)
        {
            return (uint)data[at] << 24 | (uint)data[at + 1] << 16 | (uint)data[at + 2] << 8 | data[at + 3];
        }

        public static void Write16(byte[] data, int at, int value)
        {
            data[at] = (byte)(value >> 8);
            data[at + 1] = (byte)value;
        }

        public static void Write32(byte[] data, int at, uint value)
        {
            Write16(data, at, (int)(value >> 16));
            Write16(data, at + 2, (int)value);
        }

        public static byte[] Slice(byte[] data, int from, int length)
        {
            var result = new byte[length];
            Array.Copy(data, from, result, 0, length);
            return result;
        }

        /// <summary>Сравнивает за одинаковое время, где бы ни было расхождение: по времени нельзя угадать подпись.</summary>
        public static bool AreEqual(byte[] a, int fromA, byte[] b, int fromB, int length)
        {
            var difference = 0;
            for (var i = 0; i < length; i++)
                difference |= a[fromA + i] ^ b[fromB + i];
            return difference == 0;
        }
    }
}
