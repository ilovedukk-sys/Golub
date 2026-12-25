using System;

namespace Golub.Media
{
    /// <summary>
    /// Картинки WebP: https://developers.google.com/speed/webp/docs/riff_container
    /// Windows Phone 8.1 такого формата не знает, а стикеры Telegram хранятся в нём.
    /// </summary>
    public static class WebPFile
    {
        // Стикеры не больше 512 точек. Предел нужен, чтобы чужой файл не занял всю память телефона.
        private const int MaxPixels = 4096 * 4096;

        public static bool IsWebP(byte[] data)
        {
            return data.Length >= 16 && Is(data, 0, "RIFF") && Is(data, 8, "WEBP");
        }

        /// <summary>Раскодирует картинку; от движущейся берётся первый кадр.</summary>
        /// <exception cref="FormatException">Файл повреждён или это не WebP.</exception>
        public static Picture Decode(byte[] data)
        {
            var picture = DecodeStraight(data);
            var p = picture.Pixels;
            for (var i = 0; i < p.Length; i += 4)
            {
                int alpha = p[i + 3];
                if (alpha == 255)
                    continue;
                p[i] = (byte)((p[i] * alpha + 127) / 255);
                p[i + 1] = (byte)((p[i + 1] * alpha + 127) / 255);
                p[i + 2] = (byte)((p[i + 2] * alpha + 127) / 255);
            }
            return picture;
        }

        /// <summary>То же, но цвет ещё не умножен на прозрачность.</summary>
        internal static Picture DecodeStraight(byte[] data)
        {
            if (!IsWebP(data))
                throw new FormatException("Это не WebP");
            try
            {
                return ReadParts(data, 12, data.Length, false);
            }
            catch (IndexOutOfRangeException)
            {
                throw new FormatException("Файл WebP повреждён");
            }
        }

        /// <param name="isFrame">Внутри кадра анимации других кадров не бывает. Без этой проверки вложенные друг в друга кадры переполнили бы стек.</param>
        private static Picture ReadParts(byte[] data, int position, int end, bool isFrame)
        {
            var alphaStart = 0;
            var alphaLength = 0;
            while (position + 8 <= end)
            {
                var start = position + 8;
                var length = Number(data, position + 4);
                if (length < 0 || length > end - start)
                    length = end - start; // файл оборван: покажем то, что есть
                if (Is(data, position, "VP8 "))
                    return ReadLossy(data, start, length, alphaStart, alphaLength);
                if (Is(data, position, "VP8L"))
                    return ReadLossless(data, start, length);
                if (Is(data, position, "ANMF") && length > 16 && !isFrame)
                    return ReadParts(data, start + 16, start + length, true);
                if (Is(data, position, "ALPH"))
                {
                    alphaStart = start;
                    alphaLength = length;
                }
                position = start + length + (length & 1);
            }
            throw new FormatException("В файле WebP нет картинки");
        }

        private static Picture ReadLossy(byte[] data, int start, int length, int alphaStart, int alphaLength)
        {
            CheckSize(data, start, length);
            var decoder = new Vp8Decoder(data, start, length);
            decoder.Decode();
            var pixels = new byte[decoder.Width * decoder.Height * 4];
            decoder.WriteColors(pixels);
            var alpha = alphaLength == 0 ? null : ReadAlpha(data, alphaStart, alphaLength, decoder.Width, decoder.Height);
            for (var i = 0; i < decoder.Width * decoder.Height; i++)
                pixels[i * 4 + 3] = alpha == null ? (byte)255 : alpha[i];
            return new Picture(decoder.Width, decoder.Height, pixels);
        }

        private static void CheckSize(byte[] data, int start, int length)
        {
            if (length < 10)
                throw new FormatException("Файл WebP повреждён");
            var width = (data[start + 6] | data[start + 7] << 8) & 0x3FFF;
            var height = (data[start + 8] | data[start + 9] << 8) & 0x3FFF;
            if (width * height > MaxPixels)
                throw new FormatException("Слишком большая картинка");
        }

        private static Picture ReadLossless(byte[] data, int start, int length)
        {
            if (length < 5)
                throw new FormatException("Файл WebP повреждён");
            var size = Number(data, start + 1);
            if (((size & 0x3FFF) + 1) * ((size >> 14 & 0x3FFF) + 1) > MaxPixels)
                throw new FormatException("Слишком большая картинка");
            var decoder = new Vp8LDecoder(data, start, length);
            var decoded = decoder.Decode();
            var hasAlpha = (size >> 28 & 1) != 0;
            var pixels = new byte[decoded.Length * 4];
            for (var i = 0; i < decoded.Length; i++)
            {
                var pixel = decoded[i];
                pixels[i * 4] = (byte)pixel;
                pixels[i * 4 + 1] = (byte)(pixel >> 8);
                pixels[i * 4 + 2] = (byte)(pixel >> 16);
                pixels[i * 4 + 3] = hasAlpha ? (byte)(pixel >> 24) : (byte)255;
            }
            return new Picture(decoder.Width, decoder.Height, pixels);
        }

        private static byte[] ReadAlpha(byte[] data, int start, int length, int width, int height)
        {
            var alpha = new byte[width * height];
            var isPacked = (data[start] & 3) == 1;
            if (isPacked)
            {
                var pixels = new Vp8LDecoder(data, start + 1, length - 1).Decode(width, height);
                for (var i = 0; i < alpha.Length; i++)
                    alpha[i] = (byte)(pixels[i] >> 8);
            }
            else
            {
                Array.Copy(data, start + 1, alpha, 0, Math.Min(alpha.Length, length - 1));
            }

            var filter = data[start] >> 2 & 3;
            if (filter == 0)
                return alpha;
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var at = y * width + x;
                    alpha[at] += (byte)PredictAlpha(alpha, at, x, y, width, filter);
                }
            return alpha;
        }

        private static int PredictAlpha(byte[] alpha, int at, int x, int y, int width, int filter)
        {
            if (y == 0)
                return x == 0 ? 0 : alpha[at - 1];
            if (x == 0 || filter == 2)
                return alpha[at - width];
            if (filter == 1)
                return alpha[at - 1];
            var value = alpha[at - 1] + alpha[at - width] - alpha[at - width - 1];
            return value < 0 ? 0 : value > 255 ? 255 : value;
        }

        private static bool Is(byte[] data, int position, string name)
        {
            for (var i = 0; i < 4; i++)
                if (data[position + i] != name[i])
                    return false;
            return true;
        }

        private static int Number(byte[] data, int position)
        {
            return data[position] | data[position + 1] << 8 | data[position + 2] << 16 | data[position + 3] << 24;
        }
    }
}
