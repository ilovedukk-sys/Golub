using System;
using Golub.TL;

namespace Golub.MTProto
{
    internal struct ServerMessage
    {
        public long SessionId;
        public long MsgId;
        public int SeqNo;
        public TLReader Body;
    }

    /// <summary>Шифрование сообщений MTProto 2.0: https://core.telegram.org/mtproto/description</summary>
    internal sealed class MessageCipher
    {
        private const int OuterHeader = 24; // auth_key_id, msg_key
        private const int InnerHeader = 32; // salt, session_id, msg_id, seq_no, длина
        private const int MinPadding = 12;
        private const int MaxPadding = 1024;
        private const int FromClient = 0;
        private const int FromServer = 8;

        private readonly AuthKey _key;
        private readonly ICrypto _crypto;

        public MessageCipher(AuthKey key, ICrypto crypto)
        {
            _key = key;
            _crypto = crypto;
        }

        public byte[] Encrypt(long salt, long sessionId, long msgId, int seqNo, byte[] body)
        {
            var padding = MinPadding + (16 - (InnerHeader + body.Length + MinPadding) % 16) % 16;
            var w = new TLWriter();
            w.WriteInt64(salt);
            w.WriteInt64(sessionId);
            w.WriteInt64(msgId);
            w.WriteInt32(seqNo);
            w.WriteInt32(body.Length);
            w.WriteRaw(body, 0, body.Length);
            w.WriteRaw(_crypto.RandomBytes(padding), 0, padding);
            var data = w.ToArray();

            byte[] aesKey, aesIv;
            var messageKey = MessageKey(data, 0, data.Length, FromClient);
            DeriveKeys(messageKey, FromClient, out aesKey, out aesIv);
            AesIge.Encrypt(data, 0, data.Length, aesKey, aesIv);

            w = new TLWriter();
            w.WriteInt64(_key.Id);
            w.WriteRaw(messageKey, 0, messageKey.Length);
            w.WriteRaw(data, 0, data.Length);
            return w.ToArray();
        }

        /// <param name="packet">Пакет; после сообщения может идти заполнение транспорта. Расшифровывается на месте.</param>
        public ServerMessage Decrypt(byte[] packet)
        {
            var length = (packet.Length - OuterHeader) / 16 * 16;
            MtpSecurityException.Check(length >= InnerHeader + MinPadding && Bytes.ToInt64(packet, 0) == _key.Id,
                "Сообщение зашифровано другим ключом");

            byte[] aesKey, aesIv;
            var messageKey = Bytes.Slice(packet, 8, 16);
            DeriveKeys(messageKey, FromServer, out aesKey, out aesIv);
            AesIge.Decrypt(packet, OuterHeader, length, aesKey, aesIv);
            // До этой проверки ни одно поле расшифрованного сообщения использовать нельзя.
            MtpSecurityException.Check(Bytes.AreEqual(messageKey, MessageKey(packet, OuterHeader, length, FromServer)),
                "Сообщение повреждено или подделано");

            var r = new TLReader(packet, OuterHeader + 8, length - 8);
            var message = new ServerMessage { SessionId = r.ReadInt64(), MsgId = r.ReadInt64(), SeqNo = r.ReadInt32() };
            var bodyLength = r.ReadInt32();
            var padding = (long)length - InnerHeader - bodyLength;
            MtpSecurityException.Check(bodyLength >= 4 && bodyLength % 4 == 0 && padding >= MinPadding && padding <= MaxPadding,
                "Неверная длина сообщения");
            message.Body = new TLReader(packet, OuterHeader + InnerHeader, bodyLength);
            return message;
        }

        private byte[] MessageKey(byte[] data, int offset, int count, int direction)
        {
            var input = new byte[32 + count];
            Buffer.BlockCopy(_key.Data, 88 + direction, input, 0, 32);
            Buffer.BlockCopy(data, offset, input, 32, count);
            return Bytes.Slice(_crypto.Sha256(input), 8, 16);
        }

        private void DeriveKeys(byte[] messageKey, int direction, out byte[] key, out byte[] iv)
        {
            var a = _crypto.Sha256(messageKey, Bytes.Slice(_key.Data, direction, 36));
            var b = _crypto.Sha256(Bytes.Slice(_key.Data, 40 + direction, 36), messageKey);
            key = Bytes.Concat(Bytes.Slice(a, 0, 8), Bytes.Slice(b, 8, 16), Bytes.Slice(a, 24, 8));
            iv = Bytes.Concat(Bytes.Slice(b, 0, 8), Bytes.Slice(a, 8, 16), Bytes.Slice(b, 24, 8));
        }
    }
}
