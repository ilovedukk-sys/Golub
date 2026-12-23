using System;

namespace Golub.Media
{
    /// <summary>Раскодированная картинка. Точка — четыре байта BGRA, цвет уже умножен на прозрачность: так их ждёт Windows.</summary>
    public sealed class Picture
    {
        internal Picture(int width, int height, byte[] pixels)
        {
            Width = width;
            Height = height;
            Pixels = pixels;
        }

        public int Width { get; }
        public int Height { get; }
        public byte[] Pixels { get; }

        /// <summary>Уменьшает картинку так, чтобы она поместилась в квадрат. Меньшую не увеличивает.</summary>
        public Picture Shrink(int side)
        {
            var longest = Math.Max(Width, Height);
            if (longest <= side)
                return this;
            var width = Math.Max(1, Width * side / longest);
            var height = Math.Max(1, Height * side / longest);
            var result = new byte[width * height * 4];
            for (var y = 0; y < height; y++)
            {
                int top = y * Height / height, bottom = Math.Max(top + 1, (y + 1) * Height / height);
                for (var x = 0; x < width; x++)
                {
                    int left = x * Width / width, right = Math.Max(left + 1, (x + 1) * Width / width);
                    int b = 0, g = 0, r = 0, a = 0;
                    for (var i = top; i < bottom; i++)
                        for (var j = left; j < right; j++)
                        {
                            var from = (i * Width + j) * 4;
                            b += Pixels[from];
                            g += Pixels[from + 1];
                            r += Pixels[from + 2];
                            a += Pixels[from + 3];
                        }
                    var count = (bottom - top) * (right - left);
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
