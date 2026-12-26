using System;
using System.Collections.Generic;
using Strizh.Media;

namespace Strizh.YouTube
{
    /// <summary>Открытое видео: сведения и ссылки на дорожки.</summary>
    public sealed class Video
    {
        public string Id { get; internal set; }

        public string Title { get; internal set; }

        public string Author { get; internal set; }

        public TimeSpan Length { get; internal set; }

        /// <summary>Идёт прямо сейчас.</summary>
        public bool IsLive { get; internal set; }

        /// <summary>Каким клиентом YouTube нас посчитал. Нужно, чтобы после отказа взять другого.</summary>
        public string Client { get; internal set; }

        public IReadOnlyList<MediaFormat> Formats { get; internal set; }

        /// <summary>Куда сообщить о начале просмотра и о просмотренном: по ним YouTube подбирает ленту.</summary>
        internal string PlaybackUrl { get; set; }

        internal string WatchtimeUrl { get; set; }

        /// <summary>Видео H.264 не выше заданной высоты. Если все выше, то самое маленькое.</summary>
        public MediaFormat FindVideo(int maxHeight)
        {
            MediaFormat best = null;
            foreach (var format in Formats)
                if (format.IsVideo && (best == null || IsBetter(format, best, maxHeight)))
                    best = format;
            return best;
        }

        // Сторона считается по меньшей: у вертикального видео 480p — это 480 точек в ширину.
        private static bool IsBetter(MediaFormat format, MediaFormat best, int maxHeight)
        {
            var side = Math.Min(format.Width, format.Height);
            var bestSide = Math.Min(best.Width, best.Height);
            return bestSide > maxHeight ? side < bestSide : side <= maxHeight && side > bestSide;
        }

        /// <summary>Звук AAC: основная дорожка, а не дубляж.</summary>
        public MediaFormat FindAudio()
        {
            MediaFormat best = null;
            foreach (var format in Formats)
                if (!format.IsVideo && (best == null || (format.IsMain && !best.IsMain) || (format.IsMain == best.IsMain && format.Bitrate > best.Bitrate)))
                    best = format;
            return best;
        }

        internal MediaFormat Find(int itag, string version)
        {
            MediaFormat found = null;
            foreach (var format in Formats)
                if (format.Itag == itag && (found == null || format.Version == version))
                    found = format;
            return found;
        }
    }
}
