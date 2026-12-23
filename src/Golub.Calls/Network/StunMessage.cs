using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Parameters;

namespace Golub.Calls
{
    /// <summary>
    /// Сообщение STUN (RFC 8489): «ты меня слышишь?» и ответ на него. Из ответа видно и свой внешний адрес.
    /// </summary>
    internal sealed class StunMessage
    {
        public const int Request = 0x0001;
        public const int Success = 0x0101;
        public const int Failure = 0x0111;

        public const int UserName = 0x0006;
        public const int ErrorCode = 0x0009;
        public const int MappedAddress = 0x0001;
        public const int XorMappedAddress = 0x0020;
        public const int Priority = 0x0024;
        public const int UseCandidate = 0x0025;
        public const int Controlled = 0x8029;
        public const int Controlling = 0x802A;
        private const int Integrity = 0x0008;
        private const int Checksum = 0x8028;

        public const int TransactionSize = 12;
        private const int HeaderSize = 20;
        private const int IntegritySize = 20;
        private const uint Cookie = 0x2112A442;
        private const uint ChecksumMask = 0x5354554E;

        private readonly List<KeyValuePair<int, byte[]>> _attributes = new List<KeyValuePair<int, byte[]>>();
        private byte[] _source;
        private int _signedLength = -1;

        public StunMessage(int type, byte[] transaction)
        {
            Type = type;
            Transaction = transaction;
        }

        public int Type { get; }
        public byte[] Transaction { get; }

        /// <returns>null, если такого поля нет.</returns>
        public byte[] this[int attribute]
        {
            get { return _attributes.Where(a => a.Key == attribute).Select(a => a.Value).FirstOrDefault(); }
        }

        public StunMessage With(int attribute, byte[] value)
        {
            _attributes.Add(new KeyValuePair<int, byte[]>(attribute, value));
            return this;
        }

        public StunMessage With(int attribute, string value)
        {
            return With(attribute, Encoding.UTF8.GetBytes(value));
        }

        /// <summary>Похоже ли на STUN: на том же порту приходят и другие пакеты.</summary>
        public static bool IsStun(byte[] data)
        {
            return data.Length >= HeaderSize && data[0] < 4 && Bits.Read32(data, 4) == Cookie && Bits.Read16(data, 2) == data.Length - HeaderSize;
        }

        /// <returns>null, если сообщение испорчено.</returns>
        public static StunMessage Read(byte[] data)
        {
            if (!IsStun(data))
                return null;
            var message = new StunMessage(Bits.Read16(data, 0), Bits.Slice(data, 8, TransactionSize)) { _source = data };
            for (var at = HeaderSize; at + 4 <= data.Length;)
            {
                var type = Bits.Read16(data, at);
                var length = Bits.Read16(data, at + 2);
                if (at + 4 + length > data.Length)
                    return null;
                if (type == Integrity && message._signedLength < 0)
                    message._signedLength = at;
                message.With(type, Bits.Slice(data, at + 4, length));
                at += 4 + (length + 3) / 4 * 4;
            }
            return message;
        }

        /// <summary>Подпись верна: сообщение отправил тот, кто знает пароль.</summary>
        public bool IsSignedWith(string password)
        {
            var signature = this[Integrity];
            if (_signedLength < 0 || signature == null || signature.Length != IntegritySize)
                return false;
            // При подписи длина в заголовке считалась так, будто за подписью ничего нет.
            var signed = Bits.Slice(_source, 0, _signedLength);
            Bits.Write16(signed, 2, _signedLength - HeaderSize + 4 + IntegritySize);
            return Bits.AreEqual(Sign(signed, password), 0, signature, 0, IntegritySize);
        }

        /// <param name="password">null — не подписывать: так спрашивают свой адрес у сервера.</param>
        public byte[] ToBytes(string password)
        {
            var body = new MemoryStream();
            var header = new byte[HeaderSize];
            Bits.Write16(header, 0, Type);
            Bits.Write32(header, 4, Cookie);
            Transaction.CopyTo(header, 8);
            body.Write(header, 0, HeaderSize);
            foreach (var attribute in _attributes)
                Write(body, attribute.Key, attribute.Value);
            if (password == null)
                return WithLength(body.ToArray(), 0);
            Write(body, Integrity, Sign(WithLength(body.ToArray(), 4 + IntegritySize), password));
            var checksum = new byte[4];
            Bits.Write32(checksum, 0, Crc32(WithLength(body.ToArray(), 8)) ^ ChecksumMask);
            Write(body, Checksum, checksum);
            return WithLength(body.ToArray(), 0);
        }

        private static byte[] WithLength(byte[] message, int more)
        {
            Bits.Write16(message, 2, message.Length - HeaderSize + more);
            return message;
        }

        private static void Write(Stream to, int type, byte[] value)
        {
            var padded = new byte[4 + (value.Length + 3) / 4 * 4];
            Bits.Write16(padded, 0, type);
            Bits.Write16(padded, 2, value.Length);
            value.CopyTo(padded, 4);
            to.Write(padded, 0, padded.Length);
        }

        #region Адрес

        /// <summary>Адрес, с которого сообщение пришло к отвечающему; прячется, чтобы его не переписали по пути маршрутизаторы.</summary>
        /// <returns>null, если его нет или это IPv6.</returns>
        public UdpAddress ReadAddress()
        {
            var hidden = this[XorMappedAddress];
            var value = hidden ?? this[MappedAddress];
            if (value == null || value.Length != 8 || value[1] != 1)
                return null;
            var port = Bits.Read16(value, 2);
            var ip = Bits.Read32(value, 4);
            if (hidden != null)
            {
                port ^= (ushort)(Cookie >> 16);
                ip ^= Cookie;
            }
            return new UdpAddress((ip >> 24) + "." + (ip >> 16 & 255) + "." + (ip >> 8 & 255) + "." + (ip & 255), port);
        }

        public StunMessage WithAddress(UdpAddress address)
        {
            var value = new byte[8];
            value[1] = 1;
            Bits.Write16(value, 2, address.Port ^ (int)(Cookie >> 16));
            Bits.Write32(value, 4, address.ToNumber() ^ Cookie);
            return With(XorMappedAddress, value);
        }

        #endregion

        private static byte[] Sign(byte[] data, string password)
        {
            var mac = new HMac(new Sha1Digest());
            mac.Init(new KeyParameter(Encoding.UTF8.GetBytes(password)));
            mac.BlockUpdate(data, 0, data.Length);
            var signature = new byte[IntegritySize];
            mac.DoFinal(signature, 0);
            return signature;
        }

        internal static uint Crc32(byte[] data)
        {
            var crc = uint.MaxValue;
            foreach (var b in data)
            {
                crc ^= b;
                for (var i = 0; i < 8; i++)
                    crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
            }
            return ~crc;
        }
    }
}
