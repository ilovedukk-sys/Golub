using System;

namespace Strizh.YouTube
{
    /// <summary>YouTube ответил отказом. Текст можно показать на экране.</summary>
    public sealed class YouTubeException : Exception
    {
        public YouTubeException(string message)
            : base(message)
        {
        }
    }
}
