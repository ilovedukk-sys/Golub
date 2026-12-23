using System;

namespace Golub.Calls
{
    /// <summary>
    /// Посредник Telegram: пересылает пакеты, если напрямую телефоны друг друга не видят. Содержимое он прочесть не может.
    /// </summary>
    public sealed class Reflector
    {
        private const int TagSize = 16;
        private const int HeaderSize = TagSize + 8;
        private const int HelloSize = TagSize + 24;

        private readonly byte[] _tag;

        /// <param name="id">Порядковый номер, одинаковый у обоих собеседников.</param>
        /// <param name="tag">16 байт, по которым посредник узнаёт этот звонок.</param>
        public Reflector(int id, UdpAddress address, byte[] tag)
        {
            Id = id;
            Address = address;
            _tag = tag;
        }

        internal int Id { get; }
        internal UdpAddress Address { get; }

        /// <summary>По этому числу посредник отличает нас от собеседника.</summary>
        internal uint OwnTag { get; set; }

        /// <summary>Посредник ответил.</summary>
        internal bool IsReady { get; set; }

        internal DateTime HelloAt { get; set; }

        /// <summary>Под этим именем посредника указывают среди адресов.</summary>
        internal string HostName
        {
            get { return Prefix + OwnTag + Suffix; }
        }

        private string Prefix
        {
            get { return "reflector-" + Id + "-"; }
        }

        private const string Suffix = ".reflector";

        /// <returns>0, если это другой посредник.</returns>
        internal uint TagOf(string hostName, int port)
        {
            uint tag;
            return port == Address.Port && hostName.StartsWith(Prefix, StringComparison.Ordinal) && hostName.EndsWith(Suffix, StringComparison.Ordinal)
                && uint.TryParse(hostName.Substring(Prefix.Length, hostName.Length - Prefix.Length - Suffix.Length), out tag) ? tag : 0;
        }

        internal byte[] Hello()
        {
            var packet = new byte[HelloSize];
            PutTag(packet, OwnTag);
            for (var i = TagSize; i < TagSize + 16; i++)
                packet[i] = 0xFF;
            packet[TagSize + 12] = 0xFE;
            packet[HelloSize - 1] = 123;
            return packet;
        }

        internal byte[] Wrap(uint to, byte[] data)
        {
            var packet = new byte[HeaderSize + (data.Length + 3) / 4 * 4];
            PutTag(packet, to);
            BitConverter.GetBytes(OwnTag).CopyTo(packet, TagSize);
            Bits.Write32(packet, TagSize + 4, (uint)data.Length);
            data.CopyTo(packet, HeaderSize);
            return packet;
        }

        /// <summary>Разбирает пакет, пришедший от посредника.</summary>
        /// <param name="from">От кого он.</param>
        /// <returns>null, если внутри ничего нет: это ответ самого посредника или мусор.</returns>
        internal byte[] Unwrap(byte[] packet, out uint from)
        {
            from = 0;
            if (packet.Length < TagSize || !Bits.AreEqual(packet, 0, _tag, 0, TagSize - 4))
                return null;
            IsReady = true;
            if (packet.Length <= HeaderSize)
                return null;
            if (packet.Length >= TagSize + 12 && Bits.Read32(packet, TagSize) == uint.MaxValue && Bits.Read32(packet, TagSize + 4) == uint.MaxValue && Bits.Read32(packet, TagSize + 8) == uint.MaxValue)
                return null;
            var length = Bits.Read32(packet, TagSize + 4);
            if (length > packet.Length - HeaderSize)
                return null;
            from = BitConverter.ToUInt32(packet, TagSize);
            return Bits.Slice(packet, HeaderSize, (int)length);
        }

        private void PutTag(byte[] packet, uint last)
        {
            Array.Copy(_tag, packet, TagSize - 4);
            BitConverter.GetBytes(last).CopyTo(packet, TagSize - 4);
        }
    }
}
