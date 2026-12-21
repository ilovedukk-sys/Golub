namespace Golub.MTProto
{
    /// <summary>Ключ авторизации: 256 секретных байт, общих для клиента и одного дата-центра.</summary>
    internal sealed class AuthKey
    {
        public const int Size = 256;

        public AuthKey(byte[] data, ICrypto crypto)
        {
            MtpSecurityException.Check(data.Length == Size, "Неверная длина ключа авторизации");
            Data = data;
            var hash = crypto.Sha1(data);
            AuxHash = Bytes.Slice(hash, 0, 8);
            Id = Bytes.ToInt64(hash, 12);
        }

        public byte[] Data { get; }
        public long Id { get; }

        /// <summary>Первые 8 байт SHA1; нужны только при создании ключа.</summary>
        public byte[] AuxHash { get; }
    }
}
