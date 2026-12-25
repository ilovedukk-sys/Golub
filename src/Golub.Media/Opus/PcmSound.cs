using System;

namespace Golub.Media
{
    /// <summary>Несжатый звук: 16 бит на отсчёт.</summary>
    public sealed class PcmSound
    {
        internal PcmSound(int channels, short[] samples)
        {
            Channels = channels;
            Samples = samples;
        }

        /// <summary>Отсчётов в секунду на канал: всегда 48000.</summary>
        public int Rate
        {
            get { return OggOpusReader.Rate; }
        }

        /// <summary>1 или 2.</summary>
        public int Channels { get; }

        /// <summary>Отсчёты по порядку; в стерео левый и правый каналы чередуются.</summary>
        public short[] Samples { get; }

        /// <summary>Сколько звучит запись.</summary>
        public TimeSpan Duration
        {
            get { return TimeSpan.FromSeconds((double)(Samples.Length / Channels) / Rate); }
        }
    }
}
