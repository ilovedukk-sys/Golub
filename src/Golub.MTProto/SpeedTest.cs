using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;

namespace Golub.MTProto
{
    /// <summary>Что измеряется.</summary>
    public enum SpeedTestKind
    {
        /// <summary>AES-IGE: им шифруются сообщения и файлы.</summary>
        Messages,

        /// <summary>AES-CTR: маскировка всего потока.</summary>
        Obfuscation,

        /// <summary>SHA-256: проверка каждого пакета.</summary>
        Hash,

        /// <summary>Создание ключа при первом запуске.</summary>
        KeyExchange,

        /// <summary>PBKDF2: вход с облачным паролем.</summary>
        Password,
    }

    /// <summary>
    /// Замеряет расчёты, от которых зависит скорость на телефоне: на компьютере они в десятки раз быстрее,
    /// и по нему ничего не поймёшь.
    /// </summary>
    public static class SpeedTest
    {
        private const int Size = 1 << 20;

        // Значения нужны только для того, чтобы числа были обычной длины.
        private const string Pq = "17ED48941A08F981";

        /// <summary>Названия замеров и сами расчёты. Каждый занимает от долей секунды до нескольких секунд.</summary>
        public static IEnumerable<KeyValuePair<SpeedTestKind, Action>> Tests(ICrypto crypto)
        {
            var data = crypto.RandomBytes(Size);
            var key = crypto.RandomBytes(32);
            yield return Test(SpeedTestKind.Messages, () => AesIge.Decrypt(data, 0, Size, key, crypto.RandomBytes(32)));
            yield return Test(SpeedTestKind.Obfuscation, () => new AesCtr(key, crypto.RandomBytes(16)).Transform(data, 0, Size));
            yield return Test(SpeedTestKind.Hash, () => crypto.Sha256(data, 0, Size));
            yield return Test(SpeedTestKind.KeyExchange, () => CreateKey(crypto));
            yield return Test(SpeedTestKind.Password, () => crypto.Pbkdf2Sha512(key, key, 100000));
        }

        /// <summary>Сколько времени занимает расчёт.</summary>
        public static TimeSpan Measure(Action test)
        {
            var time = Stopwatch.StartNew();
            test();
            return time.Elapsed;
        }

        private static KeyValuePair<SpeedTestKind, Action> Test(SpeedTestKind kind, Action action)
        {
            return new KeyValuePair<SpeedTestKind, Action>(kind, action);
        }

        // То же, что при создании ключа, но без ожидания сервера.
        private static void CreateKey(ICrypto crypto)
        {
            byte[] p, q;
            PqFactorizer.Factorize(Hex.Parse(Pq), out p, out q);
            var prime = DhParameters.KnownPrimeValue;
            var secret = Bytes.ToBigInteger(crypto.RandomBytes(256));
            var ours = BigInteger.ModPow(3, secret, prime);
            BigInteger.ModPow(ours, secret, prime);
        }
    }
}
