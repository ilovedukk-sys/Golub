using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;

namespace Golub.MTProto
{
    /// <summary>
    /// Маскировка под обычный сайт (секрет прокси начинается с ee). Соединение выглядит как TLS 1.3, но настоящего TLS в нём нет:
    /// прокси узнаёт своих по подписи, спрятанной в поле «случайные байты», а дальше внутри записей TLS идёт тот же поток, что и всегда.
    /// </summary>
    internal sealed class TlsDisguise : ISocket
    {
        // Прокси ждут приветствие ровно такой длины: столько же занимало приветствие Chrome.
        private const int HelloSize = 517;
        private const int RandomOffset = 11;
        private const int RandomSize = 32;
        private const int HeaderSize = 5;
        private const byte HandshakeRecord = 22;
        private const byte CipherRecord = 20;
        private const byte DataRecord = 23;
        private const int MaxAnswer = 1 << 16;

        // Большие записи первыми пакетами браузеры не отправляют.
        private const int MaxRecord = 2878;

        private static readonly byte[] CipherChange = { CipherRecord, 3, 3, 0, 1, 1 };

        private readonly ISocket _socket;
        private bool _isStarted;
        private int _left; // сколько осталось прочесть из нынешней записи

        private TlsDisguise(ISocket socket)
        {
            _socket = socket;
        }

        /// <summary>Обменивается приветствиями и проверяет, что на той стороне действительно этот прокси.</summary>
        public static async Task<ISocket> OpenAsync(ISocket socket, Proxy proxy, ICrypto crypto, DateTime now)
        {
            var hello = CreateHello(proxy.Domain, crypto);
            var sign = HmacSha256(crypto, proxy.Key, hello);
            // В последних четырёх байтах подписи — время: приветствие старше 10–20 минут прокси не примет.
            var time = BitConverter.GetBytes((int)(now - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds);
            for (var i = 0; i < 4; i++)
                sign[RandomSize - 4 + i] ^= time[i];
            sign.CopyTo(hello, RandomOffset);
            await ProxyConnector.WriteAsync(socket, hello).ConfigureAwait(false);

            // Ответ: приветствие, смена шифра и запись со случайными данными вместо сертификата.
            var answer = new MemoryStream();
            foreach (var type in new[] { HandshakeRecord, CipherRecord, DataRecord })
            {
                var header = await ProxyConnector.ReadAsync(socket, HeaderSize).ConfigureAwait(false);
                if (header[0] != type || header[1] != 3 || header[2] != 3)
                    throw new ProxyException(ProxyError.WrongSecret, "Прокси не узнал секрет");
                var body = await ProxyConnector.ReadAsync(socket, header[3] << 8 | header[4]).ConfigureAwait(false);
                answer.Write(header, 0, header.Length);
                answer.Write(body, 0, body.Length);
                if (answer.Length > MaxAnswer)
                    throw new ProxyException(ProxyError.WrongKind, "Прокси прислал слишком длинный ответ");
            }
            var data = answer.ToArray();
            if (data.Length < RandomOffset + RandomSize)
                throw new ProxyException(ProxyError.WrongSecret, "Прокси не узнал секрет");
            var received = Bytes.Slice(data, RandomOffset, RandomSize);
            Array.Clear(data, RandomOffset, RandomSize);
            if (!Bytes.AreEqual(received, HmacSha256(crypto, proxy.Key, Bytes.Concat(sign, data))))
                throw new ProxyException(ProxyError.WrongSecret, "Прокси не узнал секрет");
            return new TlsDisguise(socket);
        }

        #region Приветствие

        // Поля и их порядок такие же, как у Chrome с TLS 1.3.
        private static byte[] CreateHello(string domain, ICrypto crypto)
        {
            var grease = crypto.RandomBytes(5).Select(b => (byte)(b & 0xF0 | 0x0A)).ToArray();
            if (grease[3] == grease[2])
                grease[3] ^= 0x10; // одинаковых расширений в приветствии быть не может
            var name = Encoding.UTF8.GetBytes(domain);
            var hello = new HelloWriter();
            hello.Add(HandshakeRecord, 3, 1, 2, 0, 1, 0, 1, 0xFC, 3, 3);
            hello.Add(new byte[RandomSize]); // сюда ляжет подпись
            hello.Add(32);
            hello.Add(crypto.RandomBytes(32));
            hello.Add(0, 0x20, grease[0], grease[0], 0x13, 1, 0x13, 2, 0x13, 3, 0xC0, 0x2B, 0xC0, 0x2F, 0xC0, 0x2C, 0xC0, 0x30, 0xCC, 0xA9, 0xCC, 0xA8,
                0xC0, 0x13, 0xC0, 0x14, 0, 0x9C, 0, 0x9D, 0, 0x2F, 0, 0x35);
            hello.Add(1, 0);
            hello.AddShort(HelloSize - hello.Length - 2);
            hello.Extension(grease[2] << 8 | grease[2]);
            hello.Extension(0, Bytes.Concat(Short(name.Length + 3), new byte[] { 0 }, Short(name.Length), name)); // имя сайта
            hello.Extension(0x17);
            hello.Extension(0xFF01, 0);
            hello.Extension(0x0A, 0, 8, grease[4], grease[4], 0, 0x1D, 0, 0x17, 0, 0x18);
            hello.Extension(0x0B, 1, 0);
            hello.Extension(0x23);
            hello.Extension(0x10, Bytes.Concat(new byte[] { 0, 0x0C, 2 }, Encoding.UTF8.GetBytes("h2"), new byte[] { 8 }, Encoding.UTF8.GetBytes("http/1.1")));
            hello.Extension(0x05, 1, 0, 0, 0, 0);
            hello.Extension(0x0D, 0, 0x10, 4, 3, 8, 4, 4, 1, 5, 3, 8, 5, 5, 1, 8, 6, 6, 1);
            hello.Extension(0x12);
            hello.Extension(0x33, Bytes.Concat(new byte[] { 0, 0x29, grease[4], grease[4], 0, 1, 0, 0, 0x1D, 0, 0x20 }, CreatePublicKey(crypto)));
            hello.Extension(0x2D, 1, 1);
            hello.Extension(0x2B, 0x0A, grease[1], grease[1], 3, 4, 3, 3, 3, 2, 3, 1);
            hello.Extension(0x1B, 2, 0, 2);
            hello.Extension(grease[3] << 8 | grease[3], 0);
            hello.Extension(0x15, new byte[HelloSize - hello.Length - 4]); // до нужной длины
            return hello.ToArray();
        }

        /// <summary>Похоже на настоящий ключ X25519: случайные байты в половине случаев выдали бы подделку.</summary>
        internal static byte[] CreatePublicKey(ICrypto crypto)
        {
            var p = (BigInteger.One << 255) - 19;
            while (true)
            {
                var x = Bytes.ToBigInteger(crypto.RandomBytes(32)) % p;
                // Точка с такой координатой есть на кривой, если y² — полный квадрат.
                var square = (x * x % p * x + 486662 * x * x + x) % p;
                if (BigInteger.ModPow(square, (p - 1) / 2, p) != BigInteger.One)
                    continue;
                var key = Bytes.FromBigInteger(x, 32);
                Array.Reverse(key);
                return key;
            }
        }

        private static byte[] Short(int value)
        {
            return new[] { (byte)(value >> 8), (byte)value };
        }

        private sealed class HelloWriter
        {
            private readonly MemoryStream _stream = new MemoryStream();

            public int Length
            {
                get { return (int)_stream.Length; }
            }

            public void Add(params byte[] bytes)
            {
                _stream.Write(bytes, 0, bytes.Length);
            }

            public void AddShort(int value)
            {
                Add(Short(value));
            }

            public void Extension(int type, params byte[] content)
            {
                AddShort(type);
                AddShort(content.Length);
                Add(content);
            }

            public byte[] ToArray()
            {
                return _stream.ToArray();
            }
        }

        internal static byte[] HmacSha256(ICrypto crypto, byte[] key, byte[] data)
        {
            var inner = new byte[64];
            key.CopyTo(inner, 0);
            var outer = (byte[])inner.Clone();
            for (var i = 0; i < 64; i++)
            {
                inner[i] ^= 0x36;
                outer[i] ^= 0x5C;
            }
            return crypto.Sha256(outer, crypto.Sha256(inner, data));
        }

        #endregion

        public async Task<int> ReadAsync(byte[] buffer, int offset, int count)
        {
            while (_left == 0)
            {
                var header = new byte[HeaderSize];
                for (var read = 0; read < HeaderSize;)
                {
                    var n = await _socket.ReadAsync(header, read, HeaderSize - read).ConfigureAwait(false);
                    if (n <= 0)
                        return 0;
                    read += n;
                }
                var length = header[3] << 8 | header[4];
                if (header[0] == CipherRecord)
                    await ProxyConnector.ReadAsync(_socket, length).ConfigureAwait(false);
                else if (header[0] == DataRecord)
                    _left = length;
                else
                    throw new ProxyException(ProxyError.WrongKind, "Прокси прислал непонятный ответ");
            }
            var got = await _socket.ReadAsync(buffer, offset, Math.Min(count, _left)).ConfigureAwait(false);
            _left -= got;
            return got;
        }

        public async Task WriteAsync(byte[] buffer, int offset, int count)
        {
            for (var sent = 0; sent < count; sent += MaxRecord)
            {
                var size = Math.Min(MaxRecord, count - sent);
                var record = Bytes.Concat(new byte[] { DataRecord, 3, 3 }, Short(size), Bytes.Slice(buffer, offset + sent, size));
                if (!_isStarted)
                    record = Bytes.Concat(CipherChange, record);
                _isStarted = true;
                await ProxyConnector.WriteAsync(_socket, record).ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            _socket.Dispose();
        }
    }
}
