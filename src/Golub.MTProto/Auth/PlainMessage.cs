using Golub.TL;

namespace Golub.MTProto
{
    /// <summary>Незашифрованное сообщение. Используется только при создании ключа.</summary>
    internal static class PlainMessage
    {
        public static byte[] Pack(long msgId, byte[] body)
        {
            var w = new TLWriter();
            w.WriteInt64(0); // auth_key_id
            w.WriteInt64(msgId);
            w.WriteInt32(body.Length);
            w.WriteRaw(body, 0, body.Length);
            return w.ToArray();
        }

        public static byte[] Unpack(byte[] packet)
        {
            var r = new TLReader(packet);
            if (r.ReadInt64() != 0)
                throw new TLException("Ожидалось незашифрованное сообщение");
            r.ReadInt64();
            return r.ReadFixed(r.ReadInt32());
        }
    }
}
