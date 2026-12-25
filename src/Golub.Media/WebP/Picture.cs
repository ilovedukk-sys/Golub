using System;

namespace Golub.Media
{
    /// <summary>Раскодированная картинка.</summary>
    public sealed class Picture
    {
        internal Picture(int width, int height, byte[] pixels)
        {
            Width = width;
            Height = height;
            Pixels = pixels;
        }

        /// <summary>Ширина в точках.</summary>
        public int Width { get; }

        /// <summary>Высота в точках.</summary>
        public int Height { get; }

        /// <summary>
        /// Точки по строкам, сверху вниз. Точка — четыре байта BGRA, цвет уже умножен на прозрачность: так их ждёт
        /// WriteableBitmap.
        /// </summary>
        public byte[] Pixels { get; }

        /// <summary>Уменьшает картинку до такой ширины. Меньшую не увеличивает.</summary>
        internal Picture Shrink(int width)
        {
            if (Width <= width)
                return this;
            var height = Math.Max(1, (int)((long)Height * width / Width));
            var result = new byte[width * height * 4];
            for (var y = 0; y < height; y++)
            {
                int top = (int)((long)y * Height / height), bottom = Math.Max(top + 1, (int)((long)(y + 1) * Height / height));
                for (var x = 0; x < width; x++)
                {
                    int left = (int)((long)x * Width / width), right = Math.Max(left + 1, (int)((long)(x + 1) * Width / width));
                    long b = 0, g = 0, r = 0, a = 0;
                    for (var i = top; i < bottom; i++)
                        for (var j = left; j < right; j++)
                        {
                            var from = (i * Width + j) * 4;
                            b += Pixels[from];
                            g += Pixels[from + 1];
                            r += Pixels[from + 2];
                            a += Pixels[from + 3];
                        }
                    var count = (long)(bottom - top) * (right - left);
                    var to = (y * width + x) * 4;
                    result[to] = (byte)(b / count);
                    result[to + 1] = (byte)(g / count);
                    result[to + 2] = (byte)(r / count);
                    result[to + 3] = (byte)(a / count);
                }
            }
            return new Picture(width, height, result);
        }
    }
}
