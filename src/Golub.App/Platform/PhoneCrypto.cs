using System.Runtime.InteropServices.WindowsRuntime;
using Golub.MTProto;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.Core;

namespace Golub.App
{
    /// <summary>Криптография системы: она намного быстрее той же на C#.</summary>
    internal sealed class PhoneCrypto : ICrypto
    {
        private const uint Pbkdf2Size = 64;

        private readonly HashAlgorithmProvider _sha1 = HashAlgorithmProvider.OpenAlgorithm(HashAlgorithmNames.Sha1);
        private readonly HashAlgorithmProvider _sha256 = HashAlgorithmProvider.OpenAlgorithm(HashAlgorithmNames.Sha256);

        public byte[] RandomBytes(int count)
        {
            return count == 0 ? new byte[0] : CryptographicBuffer.GenerateRandom((uint)count).ToArray();
        }

        public byte[] Sha1(byte[] data, int offset, int count)
        {
            return _sha1.HashData(data.AsBuffer(offset, count)).ToArray();
        }

        public byte[] Sha256(byte[] data, int offset, int count)
        {
            return _sha256.HashData(data.AsBuffer(offset, count)).ToArray();
        }

        public byte[] Pbkdf2Sha512(byte[] password, byte[] salt, int iterations)
        {
            var algorithm = KeyDerivationAlgorithmProvider.OpenAlgorithm(KeyDerivationAlgorithmNames.Pbkdf2Sha512);
            var parameters = KeyDerivationParameters.BuildForPbkdf2(salt.AsBuffer(), (uint)iterations);
            return CryptographicEngine.DeriveKeyMaterial(algorithm.CreateKey(password.AsBuffer()), parameters, Pbkdf2Size).ToArray();
        }
    }
}
