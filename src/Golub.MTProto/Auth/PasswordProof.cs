using System;
using System.Numerics;
using System.Text;
using Golub.TL.Api;

namespace Golub.MTProto
{
    /// <summary>
    /// Доказывает серверу знание облачного пароля, не передавая сам пароль: https://core.telegram.org/api/srp
    /// Обозначения те же, что в документации.
    /// </summary>
    public static class PasswordProof
    {
        private const int Iterations = 100000;
        private const int SaltTail = 32;

        /// <param name="password">Свежий ответ account.getPassword: число B годится на одну попытку.</param>
        /// <param name="text">То, что ввёл пользователь.</param>
        /// <exception cref="MtpSecurityException">Сервер прислал небезопасные параметры.</exception>
        /// <exception cref="NotSupportedException">Пароль защищён способом, которого эта версия не знает.</exception>
        public static InputCheckPasswordSRP Create(AccountPassword password, string text, ICrypto crypto)
        {
            var algorithm = password.CurrentAlgo as PasswordKdfAlgoSHA256SHA256PBKDF2HMACSHA512iter100000SHA256ModPow;
            if (algorithm == null || password.SrpB == null || password.SrpId == null)
                throw new NotSupportedException("Неизвестный способ проверки облачного пароля");

            var p = Bytes.ToBigInteger(algorithm.P);
            var g = new BigInteger(algorithm.G);
            var gB = Bytes.ToBigInteger(password.SrpB);
            DhParameters.CheckGroup(p, algorithm.G, crypto);
            DhParameters.CheckPublicValue(gB, p);

            BigInteger a, gA, u;
            do
            {
                a = Bytes.ToBigInteger(crypto.RandomBytes(256));
                gA = BigInteger.ModPow(g, a, p);
                u = Bytes.ToBigInteger(crypto.Sha256(Pad(gA), Pad(gB)));
            }
            while (!DhParameters.IsPublicValue(gA, p) || u.IsZero);

            var x = Bytes.ToBigInteger(Hash(Encoding.UTF8.GetBytes(text), algorithm.Salt1, algorithm.Salt2, crypto));
            var k = Bytes.ToBigInteger(crypto.Sha256(Pad(p), Pad(g)));
            var t = (gB - k * BigInteger.ModPow(g, x, p)) % p;
            if (t.Sign < 0)
                t += p;
            DhParameters.CheckPublicValue(t, p);
            var kA = crypto.Sha256(Pad(BigInteger.ModPow(t, a + u * x, p)));

            var mix = crypto.Sha256(Pad(p));
            var hashG = crypto.Sha256(Pad(g));
            for (var i = 0; i < mix.Length; i++)
                mix[i] ^= hashG[i];
            return new InputCheckPasswordSRP
            {
                SrpId = password.SrpId.Value,
                A = Pad(gA),
                M1 = crypto.Sha256(mix, crypto.Sha256(algorithm.Salt1), crypto.Sha256(algorithm.Salt2), Pad(gA), Pad(gB), kA),
            };
        }

        /// <summary>Всё, что нужно серверу, чтобы проверять новый пароль. Сам пароль по этому не узнать.</summary>
        /// <param name="password">Свежий ответ account.getPassword.</param>
        /// <exception cref="NotSupportedException">Сервер просит способ, которого эта версия не знает.</exception>
        public static AccountPasswordInputSettings CreateNew(AccountPassword password, string text, string hint, ICrypto crypto)
        {
            var offered = password.NewAlgo as PasswordKdfAlgoSHA256SHA256PBKDF2HMACSHA512iter100000SHA256ModPow;
            if (offered == null)
                throw new NotSupportedException("Неизвестный способ проверки облачного пароля");
            var p = Bytes.ToBigInteger(offered.P);
            DhParameters.CheckGroup(p, offered.G, crypto);
            // Первую соль сервер просит дополнить своими случайными байтами.
            var salt = new byte[offered.Salt1.Length + SaltTail];
            offered.Salt1.CopyTo(salt, 0);
            crypto.RandomBytes(SaltTail).CopyTo(salt, offered.Salt1.Length);
            var x = Bytes.ToBigInteger(Hash(Encoding.UTF8.GetBytes(text), salt, offered.Salt2, crypto));
            return new AccountPasswordInputSettings
            {
                NewAlgo = new PasswordKdfAlgoSHA256SHA256PBKDF2HMACSHA512iter100000SHA256ModPow { Salt1 = salt, Salt2 = offered.Salt2, G = offered.G, P = offered.P },
                NewPasswordHash = Pad(BigInteger.ModPow(new BigInteger(offered.G), x, p)),
                Hint = hint,
            };
        }

        // PH2 из документации.
        private static byte[] Hash(byte[] password, byte[] salt1, byte[] salt2, ICrypto crypto)
        {
            var first = Salted(Salted(password, salt1, crypto), salt2, crypto);
            return Salted(crypto.Pbkdf2Sha512(first, salt1, Iterations), salt2, crypto);
        }

        private static byte[] Salted(byte[] data, byte[] salt, ICrypto crypto)
        {
            return crypto.Sha256(salt, data, salt);
        }

        private static byte[] Pad(BigInteger value)
        {
            return Bytes.FromBigInteger(value, 256);
        }
    }
}
