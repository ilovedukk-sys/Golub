using System;

namespace Golub.Screens
{
    /// <summary>Рисунок громкости голосового: до ста чисел от 0 до 31, по пять бит на число.</summary>
    public static class Waveform
    {
        public const int Max = 31;

        private const int Count = 100;

        // Тихую запись не растягиваем до полной высоты: шум выглядел бы как речь.
        private const double QuietPeak = 2500;

        public static byte[] Of(short[] samples)
        {
            var peaks = new int[Math.Min(Count, samples.Length)];
            var sum = 0.0;
            for (var i = 0; i < peaks.Length; i++)
            {
                var end = (long)samples.Length * (i + 1) / peaks.Length;
                for (var j = (long)samples.Length * i / peaks.Length; j < end; j++)
                    peaks[i] = Math.Max(peaks[i], Math.Abs((int)samples[j]));
                sum += peaks[i];
            }
            var full = Math.Max(QuietPeak, peaks.Length == 0 ? 0 : sum / peaks.Length * 1.8);
            var values = new byte[peaks.Length];
            for (var i = 0; i < values.Length; i++)
                values[i] = (byte)Math.Min(Max, peaks[i] * Max / full);
            return Pack(values);
        }

        internal static byte[] Pack(byte[] values)
        {
            var packed = new byte[(values.Length * 5 + 7) / 8];
            for (var i = 0; i < values.Length; i++)
            {
                var value = values[i] << i * 5 % 8;
                packed[i * 5 / 8] |= (byte)value;
                if (value > 255)
                    packed[i * 5 / 8 + 1] |= (byte)(value >> 8);
            }
            return packed;
        }

        /// <param name="packed">Как хранит Telegram; может быть null.</param>
        public static byte[] Unpack(byte[] packed)
        {
            var values = new byte[(packed?.Length ?? 0) * 8 / 5];
            for (var i = 0; i < values.Length; i++)
            {
                var at = i * 5 / 8;
                var pair = packed[at] | (at + 1 < packed.Length ? packed[at + 1] << 8 : 0);
                values[i] = (byte)(pair >> i * 5 % 8 & Max);
            }
            return values;
        }
    }
}
