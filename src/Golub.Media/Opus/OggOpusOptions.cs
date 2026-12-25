using System;

namespace Golub.Media
{
    /// <summary>Как раскодировать запись Ogg Opus.</summary>
    public sealed class OggOpusOptions
    {
        /// <summary>
        /// Самая длинная запись, которую <see cref="OggOpusDecoder"/> возьмёт в память целиком. Минута стерео занимает 11 МБ,
        /// минута моно — 5,5 МБ. По умолчанию 5 минут. На <see cref="OggOpusReader"/> не влияет: он читает по частям.
        /// </summary>
        public TimeSpan MaxDuration { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>Свести стерео в один канал: памяти нужно вдвое меньше.</summary>
        public bool Mono { get; set; }

        /// <summary>Испорченные места заменять тишиной, а оборванную запись играть до обрыва. Иначе это ошибка <see cref="MediaError.Corrupt"/>.</summary>
        public bool AcceptDamaged { get; set; }
    }
}
