using System;

namespace Golub.MTProto
{
    internal static class Hex
    {
        public static byte[] Parse(string hex)
        {
            var result = new byte[hex.Length / 2];
            for (var i = 0; i < result.Length; i++)
                result[i] = Convert.ToByte(hex.Substring(2 * i, 2), 16);
            return result;
        }
    }
}
