using System;
using System.IO;
using System.Text;
using Concentus;
using Concentus.Structs;

namespace Golub.Media
{
    /// <summary>
    /// Раскодирует голосовое сообщение: Opus внутри Ogg (RFC 7845). Отдаёт звук кусками по мере надобности, поэтому
    /// даже часовая запись не занимает память целиком.
    /// </summary>
    public sealed class VoiceReader
    {
        /// <summary>Отсчётов в секунду. Меньше просить нельзя: при других частотах Concentus 1.1.7 и 2.2.2 портит звук речи.</summary>
        public const int Rate = 48000;

        private const int LongestPacket = Rate * 120 / 1000;

        // После перемотки декодеру нужно немного звука, чтобы прийти в себя.
        private static readonly TimeSpan WarmUp = TimeSpan.FromMilliseconds(100);

        private readonly OggReader _file;
        private readonly OpusDecoder _decoder = OpusDecoder.Create(Rate, 1);
        private readonly short[] _buffer = new short[LongestPacket];
        private readonly int _start;
        private int _skip;
        private long _position;

        /// <param name="stream">Файл; закрывать его должен вызывающий.</param>
        /// <exception cref="FormatException">Это не Ogg Opus.</exception>
        public VoiceReader(Stream stream)
        {
            _file = new OggReader(stream);
            var head = _file.ReadPacket();
            if (head == null || head.Length < 19 || Encoding.UTF8.GetString(head, 0, 8) != "OpusHead" || head[18] != 0)
                throw new FormatException("Это не голосовое сообщение");
            _skip = _start = head[10] | head[11] << 8;
            _file.ReadPacket(); // сведения о программе, которая сделала запись
        }

        /// <summary>Сколько уже прочитано.</summary>
        public TimeSpan Position
        {
            get { return TimeSpan.FromSeconds((double)_position / Rate); }
        }

        /// <returns>Следующий кусок звука, один канал; null — запись кончилась.</returns>
        public short[] Read()
        {
            while (true)
            {
                var packet = _file.ReadPacket();
                if (packet == null)
                    return null;
                var count = Decode(packet);
                var from = Math.Min(count, _skip);
                _skip -= from;
                if (from == count)
                    continue;
                var samples = new short[count - from];
                Array.Copy(_buffer, from, samples, 0, samples.Length);
                _position += samples.Length;
                return samples;
            }
        }

        public void Seek(TimeSpan position)
        {
            _file.Restart();
            _file.ReadPacket();
            _file.ReadPacket();
            _decoder.ResetState();
            var target = (long)(Math.Max(0, position.TotalSeconds) * Rate);
            var skipped = 0L;
            var warmUp = (long)(WarmUp.TotalSeconds * Rate);
            var left = target + _start;
            // Ненужное не раскодируем, а только отсчитываем.
            while (left > warmUp + LongestPacket)
            {
                var packet = _file.ReadPacket();
                if (packet == null)
                    break;
                var length = LengthOf(packet);
                left -= length;
                skipped += length;
            }
            _skip = (int)left;
            _position = target;
        }

        private static int LengthOf(byte[] packet)
        {
            var length = packet.Length == 0 ? 0 : OpusPacketInfo.GetNumSamples(packet, 0, packet.Length, Rate);
            return length < 0 || length > LongestPacket ? 0 : length;
        }

        private int Decode(byte[] packet)
        {
            var length = LengthOf(packet);
            if (length == 0)
                return 0;
            try
            {
                return Math.Max(0, _decoder.Decode(packet, 0, packet.Length, _buffer, 0, length));
            }
            catch (Exception)
            {
                Array.Clear(_buffer, 0, length); // один испорченный пакет — короткая тишина, а не конец записи
                return length;
            }
        }
    }
}
