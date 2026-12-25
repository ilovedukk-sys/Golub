using System;

namespace Golub.Media
{
    /// <summary>Почему файл не раскодирован.</summary>
    public enum MediaError
    {
        /// <summary>Это файл другого формата.</summary>
        WrongFormat,

        /// <summary>Формат тот, но такой его разновидности библиотека не знает.</summary>
        Unsupported,

        /// <summary>Файл повреждён или оборван.</summary>
        Corrupt,

        /// <summary>Картинка или запись больше, чем разрешено в настройках, или на неё не хватило памяти.</summary>
        TooLarge,
    }

    /// <summary>Файл не раскодирован. Причина для программы — в <see cref="Error"/>, для журнала — в тексте.</summary>
    public sealed class MediaFormatException : FormatException
    {
        internal MediaFormatException(MediaError error, string message, Exception inner = null)
            : base(message, inner)
        {
            Error = error;
        }

        /// <summary>Почему файл не раскодирован.</summary>
        public MediaError Error { get; }
    }
}
