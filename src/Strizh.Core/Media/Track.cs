using System;

namespace Strizh.Media
{
    /// <summary>Чем закодирована дорожка. Берётся из начала файла MP4.</summary>
    public sealed class Track
    {
        public bool IsVideo { get; internal set; }

        public int Width { get; internal set; }

        public int Height { get; internal set; }

        public int SampleRate { get; internal set; }

        public int Channels { get; internal set; }

        /// <summary>Профиль H.264: 66 — Baseline, 77 — Main, 100 — High.</summary>
        public int Profile { get; internal set; }

        /// <summary>Настройки H.264 (SPS и PPS), каждая с меткой начала 00 00 00 01. Они нужны перед каждым опорным кадром.</summary>
        internal byte[] Start { get; set; }

        /// <summary>Сколько байтов занимает длина каждой части кадра.</summary>
        internal int LengthSize { get; set; }

        /// <summary>Настройки AAC, как они записаны в файле (AudioSpecificConfig).</summary>
        internal byte[] AudioConfig { get; set; }

        internal uint Id { get; set; }

        internal uint Timescale { get; set; }

        /// <summary>С какого времени дорожки начинается показ: из-за перестановки кадров первый стоит не на нуле.</summary>
        internal long Shift { get; set; }

        internal uint DefaultDuration { get; set; }

        internal uint DefaultSize { get; set; }

        internal uint DefaultFlags { get; set; }

        internal TimeSpan TimeOf(long units)
        {
            // Умножение на 10 миллионов переполнило бы long на записи длиннее суток, поэтому секунды отдельно.
            return TimeSpan.FromTicks(units / Timescale * TimeSpan.TicksPerSecond + units % Timescale * TimeSpan.TicksPerSecond / Timescale);
        }
    }

    /// <summary>Кусок файла, который загружается целиком: несколько секунд, первый кадр опорный.</summary>
    public struct Segment
    {
        public long Offset;
        public int Size;
        public TimeSpan Start;
        public TimeSpan Duration;
    }

    /// <summary>Один кадр или кусочек звука, готовый для проигрывателя.</summary>
    public sealed class MediaPacket
    {
        public byte[] Data { get; internal set; }

        public int Offset { get; internal set; }

        public int Count { get; internal set; }

        /// <summary>Когда показать. Кадры идут в порядке раскодирования, поэтому время может идти и назад.</summary>
        public TimeSpan Time { get; internal set; }

        public TimeSpan Duration { get; internal set; }

        public bool IsKey { get; internal set; }

        /// <summary>
        /// Тот же кусочек AAC с заголовком ADTS: некоторым проигрывателям нужен он, а не голые данные.
        /// </summary>
        public byte[] ToAdts(Track track)
        {
            var config = track.AudioConfig;
            var profile = (config[0] >> 3) - 1; // 1 — AAC LC
            var rate = (config[0] & 7) << 1 | config[1] >> 7;
            var channels = config[1] >> 3 & 15;
            var size = Count + 7;
            var result = new byte[size];
            result[0] = 0xFF;
            result[1] = 0xF1; // MPEG-4, без контрольной суммы
            result[2] = (byte)(profile << 6 | rate << 2 | channels >> 2);
            result[3] = (byte)((channels & 3) << 6 | size >> 11);
            result[4] = (byte)(size >> 3);
            result[5] = (byte)((size & 7) << 5 | 0x1F);
            result[6] = 0xFC;
            Buffer.BlockCopy(Data, Offset, result, 7, Count);
            return result;
        }
    }
}
