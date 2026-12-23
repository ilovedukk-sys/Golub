using System;
using System.Threading;
using System.Threading.Tasks;

namespace Golub.MTProto
{
    /// <summary>
    /// Обмен пакетами: транспорт padded intermediate под обфускацией. Снаружи поток выглядит случайным,
    /// а длина пакетов скрыта заполнением. https://core.telegram.org/mtproto/mtproto-transports
    /// </summary>
    internal sealed class PacketConnection : IDisposable
    {
        private const int HeaderSize = 64;
        private const uint Protocol = 0xdddddddd;

        // Без заполнения: старые прокси другого не понимают.
        private const uint PlainProtocol = 0xeeeeeeee;
        private const int TestDcShift = 10000;
        private const int MaxPacketSize = 1 << 24;

        // Короче любого сообщения MTProto: 4 байта кода ошибки и до 15 байт заполнения.
        private const int MaxErrorSize = 19;

        // Запись по кускам показывает, что связь жива, даже когда большой пакет уходит минуту.
        private const int WriteSize = 1 << 14;

        private readonly ISocket _socket;
        private readonly ICrypto _crypto;
        private readonly AesCtr _encryptor;
        private readonly AesCtr _decryptor;
        private readonly bool _isPadded;
        private byte[] _header;
        private long _moved;

        /// <param name="secret">Ключ прокси MTProto; null — соединение идёт прямо в дата-центр.</param>
        /// <param name="dc">Куда прокси должен передать поток.</param>
        /// <param name="isPadded">Скрывать длину пакетов.</param>
        public PacketConnection(ISocket socket, ICrypto crypto, byte[] secret = null, DataCenter dc = null, bool isPadded = true)
        {
            _socket = socket;
            _crypto = crypto;
            _isPadded = isPadded;

            var header = CreateHeader(crypto);
            Bytes.WriteInt32(header, 56, unchecked((int)(isPadded ? Protocol : PlainProtocol)));
            if (dc != null)
            {
                var id = dc.IsTest ? dc.Id + TestDcShift : dc.Id;
                header[60] = (byte)id;
                header[61] = (byte)(id >> 8);
            }
            var reversed = (byte[])header.Clone();
            Array.Reverse(reversed);
            _encryptor = new AesCtr(KeyOf(header, secret), Bytes.Slice(header, 40, 16));
            _decryptor = new AesCtr(KeyOf(reversed, secret), Bytes.Slice(reversed, 40, 16));

            var encrypted = (byte[])header.Clone();
            _encryptor.Transform(encrypted, 0, HeaderSize);
            Buffer.BlockCopy(encrypted, 56, header, 56, 8);
            _header = header;
        }

        /// <summary>Сколько байт прошло в обе стороны. Если число растёт, связь есть, хотя пакет ещё не дошёл целиком.</summary>
        public long Moved
        {
            get { return Interlocked.Read(ref _moved); }
        }

        /// <summary>Отправляет пакет. Вызовы не должны пересекаться: порядок байтов в потоке важен.</summary>
        public async Task SendAsync(byte[] payload)
        {
            var padding = _isPadded ? _crypto.RandomBytes(_crypto.RandomBytes(1)[0] % 16) : new byte[0];
            var length = new byte[4];
            Bytes.WriteInt32(length, 0, payload.Length + padding.Length);
            var packet = Bytes.Concat(length, payload, padding);
            _encryptor.Transform(packet, 0, packet.Length);
            if (_header != null)
            {
                packet = Bytes.Concat(_header, packet);
                _header = null;
            }
            for (var sent = 0; sent < packet.Length; sent += WriteSize)
            {
                var count = Math.Min(WriteSize, packet.Length - sent);
                await _socket.WriteAsync(packet, sent, count).ConfigureAwait(false);
                Interlocked.Add(ref _moved, count);
            }
        }

        /// <returns>Содержимое пакета, в конце которого может быть до 15 байт заполнения.</returns>
        public async Task<byte[]> ReceiveAsync()
        {
            var length = Bytes.ToInt32(await ReadExactlyAsync(4).ConfigureAwait(false), 0);
            if (length < 4 || length > MaxPacketSize)
                throw new MtpTransportException("Неверная длина пакета: " + length);
            var packet = await ReadExactlyAsync(length).ConfigureAwait(false);
            if (length > MaxErrorSize)
                return packet;
            var code = Bytes.ToInt32(packet, 0);
            throw new MtpTransportException("Сервер вернул ошибку транспорта " + code, code);
        }

        public void Dispose()
        {
            _socket.Dispose();
        }

        private byte[] KeyOf(byte[] header, byte[] secret)
        {
            var key = Bytes.Slice(header, 8, 32);
            return secret == null ? key : _crypto.Sha256(key, secret);
        }

        // Начало потока не должно быть похоже на HTTP, TLS и другие варианты транспорта.
        private static byte[] CreateHeader(ICrypto crypto)
        {
            while (true)
            {
                var header = crypto.RandomBytes(HeaderSize);
                var first = unchecked((uint)Bytes.ToInt32(header, 0));
                if (header[0] != 0xef && first != 0x44414548 && first != 0x54534f50 && first != 0x20544547 &&
                    first != 0x4954504f && first != 0x02010316 && first != Protocol && first != 0xeeeeeeee &&
                    Bytes.ToInt32(header, 4) != 0)
                    return header;
            }
        }

        private async Task<byte[]> ReadExactlyAsync(int count)
        {
            // Память выделяется по мере получения: длина пришла из сети и может быть неверной.
            var buffer = new byte[Math.Min(count, 1 << 16)];
            var read = 0;
            while (read < count)
            {
                if (read == buffer.Length)
                    Array.Resize(ref buffer, (int)Math.Min(count, 2L * buffer.Length));
                var n = await _socket.ReadAsync(buffer, read, buffer.Length - read).ConfigureAwait(false);
                if (n <= 0)
                    throw new MtpTransportException("Сервер закрыл соединение");
                read += n;
                Interlocked.Add(ref _moved, n);
            }
            _decryptor.Transform(buffer, 0, count);
            return buffer;
        }
    }
}
