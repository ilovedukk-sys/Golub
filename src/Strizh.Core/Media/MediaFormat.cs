namespace Strizh.Media
{
    /// <summary>Одна дорожка видео на сервере: её ссылка и то, что о ней известно до загрузки.</summary>
    public sealed class MediaFormat
    {
        /// <summary>Номер вида дорожки у YouTube: 134 — видео 360p, 140 — звук AAC и так далее.</summary>
        public int Itag { get; internal set; }

        public string Url { get; internal set; }

        /// <summary>С каким User-Agent выдана ссылка. Загружать лучше с ним же.</summary>
        public string UserAgent { get; internal set; }

        /// <summary>Размер файла в байтах.</summary>
        public long Size { get; internal set; }

        /// <summary>Сколько байтов занимает начало файла: описание дорожки и оглавление.</summary>
        public int HeaderSize { get; internal set; }

        /// <summary>Битов в секунду.</summary>
        public int Bitrate { get; internal set; }

        public bool IsVideo { get; internal set; }

        public int Width { get; internal set; }

        public int Height { get; internal set; }

        public int FramesPerSecond { get; internal set; }

        /// <summary>Когда файл изменён. По нему и размеру видно, что новая ссылка ведёт на тот же файл.</summary>
        internal string Version { get; set; }

        /// <summary>Основная звуковая дорожка, а не дубляж и не вариант с выровненной громкостью.</summary>
        internal bool IsMain { get; set; }
    }
}
