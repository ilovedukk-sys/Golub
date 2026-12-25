namespace Golub.Media
{
    /// <summary>Как раскодировать картинку WebP.</summary>
    public sealed class WebPOptions
    {
        /// <summary>
        /// Сколько точек может быть в файле. Точка занимает четыре байта в готовой картинке и ещё от двух до восьми, пока та
        /// раскодируется. По умолчанию 4 мегапикселя: столько не страшно и телефону с 512 МБ, где приложению положено 185.
        /// </summary>
        public int MaxPixels { get; set; } = 4 * 1024 * 1024;

        /// <summary>До какой ширины уменьшить готовую картинку; 0 — оставить как есть. Меньшая не увеличивается.</summary>
        public int DecodePixelWidth { get; set; }

        /// <summary>Показывать то, что уцелело, если файл оборван. Иначе это ошибка <see cref="MediaError.Corrupt"/>.</summary>
        public bool AcceptDamaged { get; set; }
    }
}
