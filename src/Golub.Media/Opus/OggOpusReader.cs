using System;
using System.IO;
using System.Text;
using System.Threading;
using Concentus.Structs;

namespace Golub.Media
{
    /// <summary>
    /// Раскодирует запись Ogg Opus (RFC 7845) по частям, поэтому даже часовая не занимает память целиком. Если в файле несколько
    /// записей подряд, читается первая. Работает в вызвавшем потоке; обращаться к одному объекту сразу из нескольких нельзя.
    /// </summary>
    public sealed class OggOpusReader
    {
        /// <summary>Отсчётов в секунду. Меньше просить нельзя: при других частотах Concentus 1.1.7 и 2.2.2 портит звук речи.</summary>
        public const int Rate = 48000;

        private const int LongestPacket = Rate * 120 / 1000;

        // После перемотки декодеру нужно немного звука, чтобы прийти в себя: 100 мс.
        private const int WarmUp = Rate / 10;

        private readonly OggReader _file;
        private readonly OpusDecoder _decoder;
        private readonly bool _acceptsDamaged;
        private readonly short[] _buffer;
        private readonly int _start; // столько отсчётов в начале нужны только самому декодеру

        private int _next; // какой пакет страницы следующий
        private long _pageEnd; // отметка времени на прошлой странице
        private long _loaded; // сколько отсчётов во всех прочитанных страницах
        private long _end; // где кончается звук: последний пакет дополнен тишиной
        private long _decoded;
        private long _skip;
        private long _position;

        /// <summary>Открывает запись и читает её заголовок.</summary>
        /// <param name="stream">Файл; закрывать его должен вызывающий.</param>
        /// <param name="options">null — настройки по умолчанию.</param>
        /// <exception cref="MediaFormatException">Это не Ogg Opus, или заголовок повреждён.</exception>
        public OggOpusReader(Stream stream, OggOpusOptions options = null)
        {
            if (stream == null)
                throw new ArgumentNullException(nameof(stream));
            options = options ?? new OggOpusOptions();
            _acceptsDamaged = options.AcceptDamaged;
            _file = new OggReader(stream, _acceptsDamaged);

            var head = ReadHead();
            var channels = head[9];
            if (head[8] >> 4 != 0)
                throw new MediaFormatException(MediaError.Unsupported, "Unknown version of Ogg Opus.");
            if (head[18] != 0)
                throw new MediaFormatException(MediaError.Unsupported, "Only mono and stereo recordings are supported.");
            if (channels < 1 || channels > 2)
                throw new MediaFormatException(MediaError.Corrupt, "The Ogg Opus header is corrupt.");
            _start = head[10] | head[11] << 8;
            Channels = options.Mono ? 1 : channels;
            _buffer = new short[LongestPacket * Channels];
            _decoder = OpusDecoder.Create(Rate, Channels);
            _decoder.Gain = (short)(head[16] | head[17] << 8);
            StartSound();
        }

        /// <summary>Каналов в готовом звуке: 1 или 2.</summary>
        public int Channels { get; }

        /// <summary>Сколько уже прочитано.</summary>
        public TimeSpan Position
        {
            get { return TimeSpan.FromSeconds((double)_position / Rate); }
        }

        /// <summary>Раскодирует следующий кусок, не длиннее 120 мс.</summary>
        /// <returns>Отсчёты; в стерео левый и правый каналы чередуются. null — запись кончилась.</returns>
        /// <exception cref="MediaFormatException">Файл повреждён.</exception>
        public short[] Read()
        {
            int from, count;
            if (!DecodeNext(out from, out count))
                return null;
            var samples = new short[count * Channels];
            Array.Copy(_buffer, from * Channels, samples, 0, samples.Length);
            return samples;
        }

        /// <summary>Переходит к любому месту записи. Файл для этого должен уметь перематываться.</summary>
        /// <param name="position">За концом записи <see cref="Read"/> сразу вернёт null.</param>
        /// <exception cref="MediaFormatException">Файл повреждён.</exception>
        public void Seek(TimeSpan position)
        {
            Restart();
            _position = (long)(Math.Max(0, position.TotalSeconds) * Rate);
            var goal = _position + _start;
            // Ненужное не раскодируем, а только отсчитываем.
            while (goal - _decoded > WarmUp + LongestPacket)
            {
                var packet = NextPacket();
                if (packet == null)
                    break;
                _decoded += LengthOf(packet);
            }
            _skip = goal - _decoded;
        }

        /// <summary>Раскодирует всю запись. Длина известна заранее, поэтому лишней памяти на это не уходит.</summary>
        internal short[] ReadAll(TimeSpan longest, CancellationToken cancellation)
        {
            // В один массив больше шести часов стерео не поместится, что бы ни было написано в настройках.
            var max = Math.Min(int.MaxValue / 2, (long)(Math.Max(0, longest.TotalSeconds) * Rate));
            while (NextPacket() != null)
            {
                cancellation.ThrowIfCancellationRequested();
                if (Math.Min(_loaded, _end) - _start > max)
                    throw new MediaFormatException(MediaError.TooLarge, "The recording is longer than " + TimeSpan.FromSeconds(max / Rate) + ".");
            }
            var samples = new short[Math.Max(0, Math.Min(_loaded, _end) - _start) * Channels];

            Restart();
            var done = 0;
            int from, count;
            while (DecodeNext(out from, out count))
            {
                cancellation.ThrowIfCancellationRequested();
                var length = Math.Min(count * Channels, samples.Length - done);
                Array.Copy(_buffer, from * Channels, samples, done, length);
                done += length;
            }
            return samples;
        }

        #region Файл

        private byte[] ReadHead()
        {
            // Пока не ясно, что это вообще Ogg, говорить о повреждении рано.
            bool isRead;
            try
            {
                isRead = _file.ReadPage();
            }
            catch (MediaFormatException e)
            {
                throw new MediaFormatException(MediaError.WrongFormat, "This is not an Ogg Opus file.", e);
            }
            var head = isRead && _file.Packets.Count > 0 ? _file.Packets[0] : new byte[0];
            if (head.Length < 8 || Encoding.UTF8.GetString(head, 0, 8) != "OpusHead")
                throw new MediaFormatException(MediaError.WrongFormat, "This is not an Ogg Opus file.");
            if (head.Length < 19)
                throw new MediaFormatException(MediaError.Corrupt, "The Ogg Opus header is corrupt.");
            return head;
        }

        private void Restart()
        {
            _file.Restart();
            _file.ReadPage();
            _decoder.ResetState();
            StartSound();
        }

        // За заголовком идут сведения о программе, которая сделала запись, иногда на несколько страниц. Они не нужны.
        private void StartSound()
        {
            _pageEnd = _loaded = _decoded = _position = 0;
            _end = long.MaxValue;
            _skip = _start;
            _next = 0;
            do
            {
                if (_file.ReadPage())
                    continue;
                if (!_acceptsDamaged)
                    throw new MediaFormatException(MediaError.Corrupt, "The Ogg Opus file is truncated.");
                return;
            }
            while (_file.Packets.Count == 0);
            _next = 1;
            CountPage();
        }

        private byte[] NextPacket()
        {
            while (_next >= _file.Packets.Count)
            {
                if (!_file.ReadPage())
                    return null;
                _next = 0;
                CountPage();
            }
            return _file.Packets[_next++];
        }

        // На последней странице отметка времени говорит, где кончается сам звук, а не последний пакет.
        private void CountPage()
        {
            var samples = 0L;
            for (var i = _next; i < _file.Packets.Count; i++)
                samples += LengthOf(_file.Packets[i]);
            var length = _file.Position - _pageEnd;
            if (_file.IsLast && _file.Position >= 0 && length >= 0 && length < samples)
                _end = _loaded + length;
            _loaded += samples;
            if (_file.Position >= 0)
                _pageEnd = _file.Position;
        }

        #endregion

        #region Звук

        /// <summary>Раскодирует пакет, в котором есть что слушать.</summary>
        /// <param name="from">С какого отсчёта буфера начинается звук.</param>
        /// <param name="count">Сколько в нём отсчётов на канал.</param>
        /// <returns>false — запись кончилась.</returns>
        private bool DecodeNext(out int from, out int count)
        {
            from = count = 0;
            while (_decoded < _end)
            {
                var packet = NextPacket();
                if (packet == null)
                    return false;
                var length = Decode(packet);
                from = (int)Math.Min(length, _skip);
                count = (int)Math.Min(length, _end - _decoded) - from;
                _decoded += length;
                _skip -= from;
                if (count <= 0)
                    continue;
                _position += count;
                return true;
            }
            return false;
        }

        private static int LengthOf(byte[] packet)
        {
            var length = packet.Length == 0 ? 0 : OpusPacketInfo.GetNumSamples(packet, 0, packet.Length, Rate);
            return length < 0 || length > LongestPacket ? 0 : length;
        }

        private int Decode(byte[] packet)
        {
            var length = LengthOf(packet);
            Exception error = null;
            if (length > 0)
                try
                {
                    var decoded = _decoder.Decode(packet, 0, packet.Length, _buffer, 0, length);
                    if (decoded == length)
                        return length;
                }
                catch (Exception e)
                {
                    error = e; // на испорченном пакете кодек ошибается по-разному, вплоть до выхода за границы массива
                }
            if (!_acceptsDamaged)
                throw new MediaFormatException(MediaError.Corrupt, "An Opus packet is corrupt.", error);
            Array.Clear(_buffer, 0, length * Channels); // один испорченный пакет — короткая тишина, а не конец записи
            return length;
        }

        #endregion
    }
}
