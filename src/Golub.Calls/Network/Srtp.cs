using System;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Parameters;

namespace Golub.Calls
{
    /// <summary>
    /// Шифрует пакеты со звуком в одну сторону (SRTP, RFC 3711): AES-128 в режиме счётчика и подпись HMAC-SHA1 в 80 бит.
    /// </summary>
    internal sealed class Srtp
    {
        public const int KeySize = 16;
        public const int SaltSize = 14;
        private const int TagSize = 10;
        private const int AuthenticationKeySize = 20;
        private const int WindowSize = 64;

        private readonly AesEngine _aes = new AesEngine();
        private readonly HMac _mac = new HMac(new Sha1Digest());
        private readonly byte[] _salt;
        private readonly byte[] _counter = new byte[16];
        private readonly byte[] _stream = new byte[16];
        private uint _rollovers;
        private int _lastSequence = -1;
        private long _newest = -1;
        private ulong _seen; // какие из последних пакетов уже приходили

        public Srtp(byte[] masterKey, byte[] masterSalt)
        {
            _aes.Init(true, new KeyParameter(masterKey));
            var key = Derive(masterSalt, 0, KeySize);
            var authentication = Derive(masterSalt, 1, AuthenticationKeySize);
            _salt = Derive(masterSalt, 2, SaltSize);
            _aes.Init(true, new KeyParameter(key));
            _mac.Init(new KeyParameter(authentication));
        }

        // Рабочие ключи получаются из главного: им самим ничего не шифруют.
        private byte[] Derive(byte[] masterSalt, byte label, int size)
        {
            var x = new byte[16];
            masterSalt.CopyTo(x, 0);
            x[7] ^= label;
            var result = new byte[size];
            var block = new byte[16];
            for (var i = 0; i < size; i += 16)
            {
                x[15] = (byte)(i / 16);
                _aes.ProcessBlock(x, 0, block, 0);
                Array.Copy(block, 0, result, i, Math.Min(16, size - i));
            }
            return result;
        }

        /// <param name="packet">Пакет RTP. Номера пакетов должны идти подряд.</param>
        public byte[] Protect(byte[] packet)
        {
            var sequence = Bits.Read16(packet, 2);
            if (_lastSequence >= 0 && sequence < _lastSequence)
                _rollovers++;
            _lastSequence = sequence;
            var result = new byte[packet.Length + TagSize];
            packet.CopyTo(result, 0);
            Crypt(result, HeaderSize(packet, packet.Length), packet.Length, _rollovers);
            Array.Copy(Sign(result, packet.Length, _rollovers), 0, result, packet.Length, TagSize);
            return result;
        }

        /// <returns>Пакет RTP; null, если он подделан, испорчен или уже приходил.</returns>
        public byte[] Unprotect(byte[] packet)
        {
            var length = packet.Length - TagSize;
            var header = length < 12 ? -1 : HeaderSize(packet, length);
            if (header < 0)
                return null;
            var sequence = Bits.Read16(packet, 2);
            var rollovers = GuessRollovers(sequence);
            var index = (long)rollovers << 16 | sequence;
            if (_newest >= 0 && (index + WindowSize <= _newest || index <= _newest && (_seen >> (int)(_newest - index) & 1) != 0))
                return null;
            if (!Bits.AreEqual(Sign(packet, length, rollovers), 0, packet, length, TagSize))
                return null;
            if (index > _newest)
            {
                var shift = _newest < 0 ? WindowSize : index - _newest;
                _seen = shift >= WindowSize ? 1 : _seen << (int)shift | 1;
                _newest = index;
            }
            else
            {
                _seen |= 1UL << (int)(_newest - index);
            }
            var result = Bits.Slice(packet, 0, length);
            Crypt(result, header, length, rollovers);
            return result;
        }

        // Номер пакета — всего 16 бит. Сколько раз он уже переполнился, получатель восстанавливает сам.
        private uint GuessRollovers(int sequence)
        {
            if (_newest < 0)
                return 0;
            var last = (int)(_newest & 0xFFFF);
            var rollovers = (uint)(_newest >> 16);
            if (last < 0x8000)
                return sequence - last > 0x8000 && rollovers > 0 ? rollovers - 1 : rollovers;
            return last - 0x8000 > sequence ? rollovers + 1 : rollovers;
        }

        /// <returns>-1, если пакет обрывается.</returns>
        internal static int HeaderSize(byte[] packet, int length)
        {
            var size = 12 + (packet[0] & 15) * 4;
            if ((packet[0] & 16) != 0)
            {
                if (size + 4 > length)
                    return -1;
                size += 4 + Bits.Read16(packet, size + 2) * 4;
            }
            return size > length ? -1 : size;
        }

        private void Crypt(byte[] packet, int from, int to, uint rollovers)
        {
            Array.Clear(_counter, 0, 16);
            _salt.CopyTo(_counter, 0);
            for (var i = 0; i < 4; i++)
                _counter[4 + i] ^= packet[8 + i];
            _counter[8] ^= (byte)(rollovers >> 24);
            _counter[9] ^= (byte)(rollovers >> 16);
            _counter[10] ^= (byte)(rollovers >> 8);
            _counter[11] ^= (byte)rollovers;
            _counter[12] ^= packet[2];
            _counter[13] ^= packet[3];
            for (var block = 0; from < to; block++)
            {
                Bits.Write16(_counter, 14, block);
                _aes.ProcessBlock(_counter, 0, _stream, 0);
                for (var i = 0; i < 16 && from < to; i++)
                    packet[from++] ^= _stream[i];
            }
        }

        private byte[] Sign(byte[] packet, int length, uint rollovers)
        {
            var tail = new byte[4];
            Bits.Write32(tail, 0, rollovers);
            _mac.BlockUpdate(packet, 0, length);
            _mac.BlockUpdate(tail, 0, 4);
            var signature = new byte[AuthenticationKeySize];
            _mac.DoFinal(signature, 0);
            return signature;
        }
    }
}
