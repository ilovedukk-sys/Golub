using System.Numerics;
using Golub.TL;

namespace Golub.MTProto
{
    /// <summary>Открытый ключ сервера. Именно он доказывает, что ответил настоящий Telegram.</summary>
    public sealed class RsaKey
    {
        private const int Size = 256;

        private const string ProductionModulus =
            "e8bb3305c0b52c6cf2afdf7637313489e63e05268e5badb601af417786472e5f93b85438968e20e6729a301c0afc121b" +
            "f7151f834436f7fda680847a66bf64accec78ee21c0b316f0edafe2f41908da7bd1f4a5107638eeb67040ace472a14f9" +
            "0d9f7c2b7def99688ba3073adb5750bb02964902a359fe745d8170e36876d4fd8a5d41b2a76cbff9a13267eb9580b2d0" +
            "6d10357448d20d9da2191cb5d8c93982961cdfdeda629e37f1fb09a0722027696032fe61ed663db7a37f6f263d370f69" +
            "db53a0dc0a1748bdaaff6209d5645485e6e001d1953255757e4b8e42813347b11da6ab500fd0ace7e6dfa3736199ccaf" +
            "9397ed0745a427dcfa6cd67bcb1acff3";

        private const string TestModulus =
            "c8c11d635691fac091dd9489aedced2932aa8a0bcefef05fa800892d9b52ed03200865c9e97211cb2ee6c7ae96d3fb0e" +
            "15aeffd66019b44a08a240cfdd2868a85e1f54d6fa5deaa041f6941ddf302690d61dc476385c2fa655142353cb4e4b59" +
            "f6e5b6584db76fe8b1370263246c010c93d011014113ebdf987d093f9d37c2be48352d69a1683f8f6e6c2167983c761e" +
            "3ab169fde5daaa12123fa1beab621e4da5935e9c198f82f35eae583a99386d8110ea6bd1abb0f568759f62694419ea5f" +
            "69847c43462abef858b4cb5edc84e7b9226cd7bd7e183aa974a712c079dde85b9dc063b8a5c08e8f859c0ee5dcd824c7" +
            "807f20153361a7f63cfd2a433a1be7f5";

        private readonly BigInteger _modulus;
        private readonly BigInteger _exponent;

        public RsaKey(byte[] modulus, byte[] exponent, ICrypto crypto)
        {
            _modulus = Bytes.ToBigInteger(modulus);
            _exponent = Bytes.ToBigInteger(exponent);
            var w = new TLWriter();
            w.WriteBytes(modulus, "n");
            w.WriteBytes(exponent, "e");
            Fingerprint = Bytes.ToInt64(crypto.Sha1(w.ToArray()), 12);
        }

        public long Fingerprint { get; }

        /// <summary>Ключ рабочих или тестовых серверов (из TDLib, PublicRsaKeySharedMain.cpp).</summary>
        public static RsaKey ForServers(bool isTest, ICrypto crypto)
        {
            return new RsaKey(Hex.Parse(isTest ? TestModulus : ProductionModulus), new byte[] { 1, 0, 1 }, crypto);
        }

        /// <summary>RSA_PAD из описания создания ключа, пункт 4.1.</summary>
        internal byte[] Encrypt(byte[] data, ICrypto crypto)
        {
            if (data.Length > 144)
                throw new TLException("Слишком длинные данные для RSA_PAD: " + data.Length);
            var padded = Bytes.Concat(data, crypto.RandomBytes(192 - data.Length));
            var reversed = (byte[])padded.Clone();
            System.Array.Reverse(reversed);
            while (true)
            {
                var key = crypto.RandomBytes(32);
                var encrypted = Bytes.Concat(reversed, crypto.Sha256(key, padded));
                AesIge.Encrypt(encrypted, 0, encrypted.Length, key, new byte[32]);
                var hash = crypto.Sha256(encrypted);
                for (var i = 0; i < key.Length; i++)
                    key[i] ^= hash[i];
                var value = Bytes.ToBigInteger(Bytes.Concat(key, encrypted));
                if (value < _modulus)
                    return Bytes.FromBigInteger(BigInteger.ModPow(value, _exponent, _modulus), Size);
            }
        }
    }
}
