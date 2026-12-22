using System.Numerics;

namespace Golub.MTProto
{
    /// <summary>Обязательные проверки параметров Диффи — Хеллмана, которые прислал сервер.</summary>
    internal static class DhParameters
    {
        // 15 раундов дают вероятность ошибки меньше одной миллиардной, но проверка редкая, запас не помешает.
        private const int PrimalityRounds = 30;

        // Число, которое серверы используют сейчас. Проверено заранее: на телефоне проверка заняла бы секунды.
        private const string KnownPrime =
            "c71caeb9c6b1c9048e6c522f70f13f73980d40238e3e21c14934d037563d930f48198a0aa7c14058229493d22530f4db" +
            "fa336f6e0ac925139543aed44cce7c3720fd51f69458705ac68cd4fe6b6b13abdc9746512969328454f18faf8c595f64" +
            "2477fe96bb2a941d5bcd1d4ac8cc49880708fa9b378e3c4f3a9060bee67cf9a4a4a695811051907e162753b56b0f6b41" +
            "0dba74d8a84b2a14b3144e0ef1284754fd17ed950d5965b4b9dd46582db1178d169c6bc465b0d6ff9ca3928fef5b9ae4" +
            "e418fc15e83ebea0f87fa9ff5eed70050ded2849f47bf959d956850ce929851f0d8115f635b105ee2e4e15d04b2454bf" +
            "6f4fadf034b10403119cd8e3b92fcc5b";

        private static readonly BigInteger Known = Bytes.ToBigInteger(Hex.Parse(KnownPrime));
        /// <summary>Обычное число dh_prime.</summary>
        public static BigInteger KnownPrimeValue
        {
            get { return Known; }
        }

        private static readonly BigInteger Margin = BigInteger.One << 2048 - 64;

        public static void CheckGroup(BigInteger p, int g, ICrypto crypto)
        {
            MtpSecurityException.Check(p >> 2047 == BigInteger.One, "Число dh_prime должно занимать ровно 2048 бит");
            MtpSecurityException.Check(IsGenerator(p, g), "Число g не подходит к dh_prime");
            if (p != Known)
                MtpSecurityException.Check(IsPrime(p, crypto) && IsPrime(p >> 1, crypto), "Число dh_prime не является безопасным простым");
        }

        /// <summary>Проверяет g_a или g_b.</summary>
        public static void CheckPublicValue(BigInteger value, BigInteger p)
        {
            MtpSecurityException.Check(IsPublicValue(value, p), "Открытое значение Диффи — Хеллмана вне допустимых границ");
        }

        public static bool IsPublicValue(BigInteger value, BigInteger p)
        {
            return value >= Margin && value <= p - Margin;
        }

        // g должно быть квадратичным вычетом по модулю p.
        private static bool IsGenerator(BigInteger p, int g)
        {
            switch (g)
            {
                case 2: return p % 8 == 7;
                case 3: return p % 3 == 2;
                case 4: return true;
                case 5: return p % 5 == 1 || p % 5 == 4;
                case 6: return p % 24 == 19 || p % 24 == 23;
                case 7: return p % 7 == 3 || p % 7 == 5 || p % 7 == 6;
                default: return false;
            }
        }

        // Тест Миллера — Рабина.
        private static bool IsPrime(BigInteger n, ICrypto crypto)
        {
            foreach (var small in new[] { 2, 3, 5, 7, 11, 13, 17, 19, 23, 29, 31, 37 })
                if (n % small == 0)
                    return n == small;

            var d = n - 1;
            var shift = 0;
            for (; d.IsEven; shift++)
                d >>= 1;
            for (var round = 0; round < PrimalityRounds; round++)
            {
                var a = Bytes.ToBigInteger(crypto.RandomBytes(255)) % (n - 3) + 2;
                var x = BigInteger.ModPow(a, d, n);
                if (x == 1 || x == n - 1)
                    continue;
                var isComposite = true;
                for (var i = 1; i < shift && isComposite; i++)
                {
                    x = BigInteger.ModPow(x, 2, n);
                    isComposite = x != n - 1;
                }
                if (isComposite)
                    return false;
            }
            return true;
        }
    }
}
