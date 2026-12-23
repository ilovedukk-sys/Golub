using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace Golub.Calls
{
    /// <summary>
    /// Служебные сообщения звонка: шифрует их ключом звонка и следит, чтобы каждое дошло. Сервер Telegram пересылает пакеты,
    /// но может их потерять, повторить или переставить. Формат — версии 8.0.0 и 9.0.0 из официальных приложений.
    /// Объект не рассчитан на одновременные вызовы.
    /// </summary>
    /// <remarks>
    /// Пакет: 16 байт ключа сообщения, затем шифр. Внутри — одно или несколько: номер с двумя признаками в старших битах,
    /// вид и содержимое. Признаки: «это всё содержимое пакета» и «нужно подтверждение».
    /// </remarks>
    internal sealed class SignalingChannel
    {
        private const uint NeedsAck = 1u << 30;
        private const uint CounterMask = NeedsAck - 1;
        private const byte AckKind = 255;
        private const byte EmptyKind = 254;
        private const byte DataKind = 127;
        private const int KeySize = 16;
        private const int MaxPacket = 16 * 1024;
        private const int MaxIncoming = 128 * 1024;
        private const uint Window = 64;

        private static readonly TimeSpan ResendAfter = TimeSpan.FromSeconds(3);

        private readonly byte[] _key;
        private readonly bool _isOutgoing;
        private readonly HashSet<uint> _packets = new HashSet<uint>();
        private readonly HashSet<uint> _messages = new HashSet<uint>();
        private readonly List<Waiting> _waiting = new List<Waiting>();
        private readonly List<uint> _acks = new List<uint>();
        private uint _largest;
        private uint _counter;

        /// <param name="key">Общий ключ звонка, 256 байт.</param>
        /// <param name="isOutgoing">Звоним мы.</param>
        public SignalingChannel(byte[] key, bool isOutgoing)
        {
            _key = key;
            _isOutgoing = isOutgoing;
        }

        /// <summary>Есть что повторить или подтвердить.</summary>
        public bool HasPending
        {
            get { return _waiting.Count > 0 || _acks.Count > 0; }
        }

        /// <summary>Готовит пакет с сообщением и всем, что ещё не подтверждено.</summary>
        public byte[] Send(byte[] message, DateTime now)
        {
            _waiting.Add(new Waiting { Sequence = ++_counter | NeedsAck, Data = message });
            return Flush(now, true);
        }

        /// <param name="isHurry">Повторить и то, что отправлено только что: порядок сообщений важен.</param>
        /// <returns>null, если отправлять нечего.</returns>
        public byte[] Flush(DateTime now, bool isHurry = false)
        {
            var due = _waiting.TakeWhile(m => isHurry || now - m.SentAt >= ResendAfter).ToList();
            if (due.Count == 0 && _acks.Count == 0)
                return null;
            var packet = new MemoryStream();
            Write(packet, ++_counter);
            packet.WriteByte(EmptyKind);
            foreach (var ack in _acks)
            {
                Write(packet, ack);
                packet.WriteByte(AckKind);
            }
            _acks.Clear();
            foreach (var message in due)
            {
                if (KeySize + packet.Length + 9 + message.Data.Length > MaxPacket)
                    break;
                Write(packet, message.Sequence);
                packet.WriteByte(DataKind);
                Write(packet, (uint)message.Data.Length);
                packet.Write(message.Data, 0, message.Data.Length);
                message.SentAt = now;
            }
            return Encrypt(packet.ToArray());
        }

        /// <summary>Разбирает полученный пакет.</summary>
        /// <returns>Новые сообщения по порядку. Испорченный, чужой или повторный пакет даёт пустой список.</returns>
        public List<byte[]> Receive(byte[] packet)
        {
            var result = new List<byte[]>();
            var plain = Decrypt(packet);
            if (plain == null || !Register(_packets, Bits.Read32(plain, 0) & CounterMask))
                return result;
            var isFirst = true;
            for (var at = 0; plain.Length - at >= 5; isFirst = false)
            {
                var sequence = Bits.Read32(plain, at);
                var kind = plain[at + 4];
                at += 5;
                if (kind == AckKind)
                {
                    _waiting.RemoveAll(m => m.Sequence == sequence);
                    continue;
                }
                if (kind == EmptyKind)
                    continue;
                if (kind != DataKind)
                    break; // дальше разбирать нечем: длины неизвестного сообщения мы не знаем
                if (plain.Length - at < 4)
                    break;
                var length = Bits.Read32(plain, at);
                at += 4;
                if (length > plain.Length - at)
                    break;
                var isNew = true;
                if ((sequence & NeedsAck) != 0)
                {
                    isNew = _messages.Add(sequence & CounterMask);
                    if (!_acks.Contains(sequence))
                        _acks.Add(sequence);
                }
                else if (!isFirst)
                {
                    isNew = Register(_packets, sequence & CounterMask);
                }
                if (isNew)
                    result.Add(Bits.Slice(plain, at, (int)length));
                at += (int)length;
            }
            return result;
        }

        private bool Register(HashSet<uint> known, uint counter)
        {
            if (counter + Window <= _largest || !known.Add(counter))
                return false;
            _largest = Math.Max(_largest, counter);
            known.RemoveWhere(old => old + Window <= _largest);
            return true;
        }

        #region Шифр

        private byte[] Encrypt(byte[] plain)
        {
            var x = 128 + (_isOutgoing ? 0 : 8);
            var messageKey = Bits.Slice(Sha256(Bits.Slice(_key, 88 + x, 32), plain), 8, KeySize);
            var packet = new byte[KeySize + plain.Length];
            messageKey.CopyTo(packet, 0);
            Crypt(messageKey, x, plain, 0, plain.Length).CopyTo(packet, KeySize);
            return packet;
        }

        private byte[] Decrypt(byte[] packet)
        {
            if (packet.Length < KeySize + 5 || packet.Length > MaxIncoming)
                return null;
            var x = 128 + (_isOutgoing ? 8 : 0);
            var plain = Crypt(Bits.Slice(packet, 0, KeySize), x, packet, KeySize, packet.Length - KeySize);
            var hash = Sha256(Bits.Slice(_key, 88 + x, 32), plain);
            return Bits.AreEqual(hash, 8, packet, 0, KeySize) ? plain : null;
        }

        private byte[] Crypt(byte[] messageKey, int x, byte[] data, int from, int length)
        {
            var a = Sha256(messageKey, Bits.Slice(_key, x, 36));
            var b = Sha256(Bits.Slice(_key, 40 + x, 36), messageKey);
            var key = new byte[32];
            Array.Copy(a, 0, key, 0, 8);
            Array.Copy(b, 8, key, 8, 16);
            Array.Copy(a, 24, key, 24, 8);
            var iv = new byte[16];
            Array.Copy(b, 0, iv, 0, 4);
            Array.Copy(a, 8, iv, 4, 8);
            Array.Copy(b, 24, iv, 12, 4);
            var cipher = new SicBlockCipher(new AesEngine());
            cipher.Init(true, new ParametersWithIV(new KeyParameter(key), iv));
            var result = new byte[length];
            var block = new byte[16];
            for (var i = 0; i < length; i += 16)
            {
                var count = Math.Min(16, length - i);
                Array.Clear(block, 0, 16);
                Array.Copy(data, from + i, block, 0, count);
                cipher.ProcessBlock(block, 0, block, 0);
                Array.Copy(block, 0, result, i, count);
            }
            return result;
        }

        private static byte[] Sha256(byte[] a, byte[] b)
        {
            var digest = new Sha256Digest();
            digest.BlockUpdate(a, 0, a.Length);
            digest.BlockUpdate(b, 0, b.Length);
            var hash = new byte[32];
            digest.DoFinal(hash, 0);
            return hash;
        }

        #endregion

        private static void Write(Stream to, uint value)
        {
            var bytes = new byte[4];
            Bits.Write32(bytes, 0, value);
            to.Write(bytes, 0, 4);
        }

        private sealed class Waiting
        {
            public uint Sequence;
            public byte[] Data;
            public DateTime SentAt;
        }
    }
}
