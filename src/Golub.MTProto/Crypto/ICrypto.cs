namespace Golub.MTProto
{
    /// <summary>То, что даёт платформа: на телефоне — Windows.Security.Cryptography, в тестах — .NET.</summary>
    public interface ICrypto
    {
        /// <summary>Криптостойкие случайные байты.</summary>
        byte[] RandomBytes(int count);

        byte[] Sha1(byte[] data, int offset, int count);

        byte[] Sha256(byte[] data, int offset, int count);
    }

    internal static class CryptoExtensions
    {
        public static byte[] Sha1(this ICrypto crypto, params byte[][] parts)
        {
            var data = Bytes.Concat(parts);
            return crypto.Sha1(data, 0, data.Length);
        }

        public static byte[] Sha256(this ICrypto crypto, params byte[][] parts)
        {
            var data = Bytes.Concat(parts);
            return crypto.Sha256(data, 0, data.Length);
        }

        public static long RandomInt64(this ICrypto crypto)
        {
            return Bytes.ToInt64(crypto.RandomBytes(8), 0);
        }
    }
}
