using System;
using System.Numerics;

namespace Golub.MTProto
{
    /// <summary>Раскладывает pq на два простых множителя: ро-метод Полларда, умножение по Монтгомери.</summary>
    internal static class PqFactorizer
    {
        public static void Factorize(byte[] pq, out byte[] p, out byte[] q)
        {
            var value = Bytes.ToBigInteger(pq);
            MtpSecurityException.Check(value > 3 && value <= long.MaxValue && !value.IsEven, "Недопустимое значение pq");
            var n = (ulong)value;
            var factor = FindFactor(n);
            MtpSecurityException.Check(factor > 1 && factor < n, "Число pq не раскладывается на множители");
            p = Bytes.FromBigInteger(new BigInteger(Math.Min(factor, n / factor)));
            q = Bytes.FromBigInteger(new BigInteger(Math.Max(factor, n / factor)));
        }

        private static ulong FindFactor(ulong n)
        {
            // Обратное к n по модулю 2^64 методом Ньютона.
            var inverse = n;
            for (var i = 0; i < 5; i++)
                inverse *= 2 - n * inverse;

            for (ulong c = 1; c < 20; c++)
            {
                ulong x = 2, y = 2, d = 1;
                while (d == 1)
                {
                    // НОД дорог, поэтому разности перемножаются, а при неудаче пачка проходится по одной.
                    ulong product = 1, x0 = x, y0 = y;
                    for (var i = 0; i < 128; i++)
                    {
                        x = Next(x, c, n, inverse);
                        y = Next(Next(y, c, n, inverse), c, n, inverse);
                        product = Multiply(product, Difference(x, y), n, inverse);
                    }
                    d = Gcd(product, n);
                    if (d != n)
                        continue;
                    x = x0;
                    y = y0;
                    do
                    {
                        x = Next(x, c, n, inverse);
                        y = Next(Next(y, c, n, inverse), c, n, inverse);
                        d = Gcd(Difference(x, y), n);
                    } while (d == 1);
                }
                if (d != n)
                    return d;
            }
            return n;
        }

        private static ulong Next(ulong x, ulong c, ulong n, ulong inverse)
        {
            x = Multiply(x, x, n, inverse) + c; // n < 2^63, переполнения нет
            return x >= n ? x - n : x;
        }

        private static ulong Difference(ulong x, ulong y)
        {
            return x > y ? x - y : y - x;
        }

        // a * b / 2^64 mod n. Лишний множитель ро-методу не мешает.
        private static ulong Multiply(ulong a, ulong b, ulong n, ulong inverse)
        {
            var high = MultiplyHigh(a, b);
            var correction = MultiplyHigh(unchecked(a * b * inverse), n);
            return high >= correction ? high - correction : high - correction + n;
        }

        private static ulong MultiplyHigh(ulong a, ulong b)
        {
            ulong a0 = (uint)a, a1 = a >> 32, b0 = (uint)b, b1 = b >> 32;
            var middle = a1 * b0 + (a0 * b0 >> 32);
            var carry = (uint)middle + a0 * b1;
            return a1 * b1 + (middle >> 32) + (carry >> 32);
        }

        private static ulong Gcd(ulong a, ulong b)
        {
            while (b != 0)
            {
                var t = a % b;
                a = b;
                b = t;
            }
            return a;
        }
    }
}
