using System;
using System.Threading;
using System.Threading.Tasks;

namespace Golub.Media
{
    /// <summary>
    /// Раскодирует картинки WebP: с потерями, без потерь и с прозрачностью. От движущейся берётся первый кадр.
    /// Формат: https://developers.google.com/speed/webp/docs/riff_container
    /// </summary>
    public static class WebPDecoder
    {
        private const int HeaderSize = 16;

        /// <summary>Похоже ли начало файла на WebP. Хватит первых 16 байт.</summary>
        public static bool IsWebP(byte[] data)
        {
            return data != null && data.Length >= HeaderSize && Is(data, 0, "RIFF") && Is(data, 8, "WEBP");
        }

        /// <summary>Раскодирует картинку в фоновом потоке.</summary>
        /// <param name="data">Файл целиком. Пока картинка раскодируется, менять его нельзя.</param>
        /// <param name="options">null — настройки по умолчанию.</param>
        /// <param name="cancellation">Отмена срабатывает и посреди работы.</param>
        /// <exception cref="MediaFormatException">Файл повреждён, слишком большой, или это не WebP.</exception>
        public static Task<Picture> DecodeAsync(byte[] data, WebPOptions options = null, CancellationToken cancellation = default(CancellationToken))
        {
            return Task.Run(() => Decode(data, options, cancellation), cancellation);
        }

        /// <summary>То же, но сразу, в вызвавшем потоке. В главном потоке приложение на это время замрёт.</summary>
        /// <param name="data">Файл целиком.</param>
        /// <param name="options">null — настройки по умолчанию.</param>
        /// <param name="cancellation">Отмена срабатывает и посреди работы.</param>
        /// <exception cref="MediaFormatException">Файл повреждён, слишком большой, или это не WebP.</exception>
        public static Picture Decode(byte[] data, WebPOptions options = null, CancellationToken cancellation = default(CancellationToken))
        {
            options = options ?? new WebPOptions();
            var picture = DecodeStraight(data, options, cancellation);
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
            cancellation.ThrowIfCancellationRequested();
            return options.DecodePixelWidth > 0 ? picture.Shrink(options.DecodePixelWidth) : picture;
        }

        /// <summary>Цвет ещё не умножен на прозрачность, а размер — как в файле.</summary>
        internal static Picture DecodeStraight(byte[] data, WebPOptions options, CancellationToken cancellation)
        {
            if (data == null)
                throw new ArgumentNullException(nameof(data));
            if (!IsWebP(data))
                throw new MediaFormatException(MediaError.WrongFormat, "This is not a WebP file.");
            cancellation.ThrowIfCancellationRequested();
            try
            {
                return new File(data, options, cancellation).Read(12, data.Length, false);
            }
            catch (IndexOutOfRangeException e)
            {
                throw new MediaFormatException(MediaError.Corrupt, "The WebP file is corrupt.", e);
            }
            catch (OutOfMemoryException e)
            {
                throw new MediaFormatException(MediaError.TooLarge, "Not enough memory to decode the WebP file.", e);
            }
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

        /// <summary>Один файл: части RIFF и то, что из них собирается.</summary>
        private sealed class File
        {
            private readonly byte[] _data;
            private readonly WebPOptions _options;
            private readonly CancellationToken _cancellation;

            public File(byte[] data, WebPOptions options, CancellationToken cancellation)
            {
                _data = data;
                _options = options;
                _cancellation = cancellation;
            }

            /// <param name="isFrame">Внутри кадра анимации других кадров не бывает. Без этой проверки вложенные друг в друга кадры переполнили бы стек.</param>
            public Picture Read(int position, int end, bool isFrame)
            {
                var alphaStart = 0;
                var alphaLength = 0;
                while (position + 8 <= end)
                {
                    var start = position + 8;
                    var length = Number(_data, position + 4);
                    if (length < 0 || length > end - start)
                    {
                        CheckDamage(true);
                        length = end - start;
                    }
                    if (Is(_data, position, "VP8 "))
                        return ReadLossy(start, length, alphaStart, alphaLength);
                    if (Is(_data, position, "VP8L"))
                        return ReadLossless(start, length);
                    if (Is(_data, position, "ANMF") && length > 16 && !isFrame)
                        return Read(start + 16, start + length, true);
                    if (Is(_data, position, "ALPH"))
                    {
                        alphaStart = start;
                        alphaLength = length;
                    }
                    position = start + length + (length & 1);
                }
                throw new MediaFormatException(MediaError.Corrupt, "There is no picture in the WebP file.");
            }

            /// <summary>Если файл оборван, это или ошибка, или, по желанию, повод показать то, что есть.</summary>
            private void CheckDamage(bool isDamaged)
            {
                if (isDamaged && !_options.AcceptDamaged)
                    throw new MediaFormatException(MediaError.Corrupt, "The WebP file is truncated.");
            }

            private void CheckSize(int width, int height)
            {
                if (width * height > _options.MaxPixels)
                    throw new MediaFormatException(MediaError.TooLarge,
                        "The picture is " + width + "×" + height + ", the limit is " + _options.MaxPixels + " pixels.");
            }

            private Picture ReadLossy(int start, int length, int alphaStart, int alphaLength)
            {
                if (length < 10)
                    throw new MediaFormatException(MediaError.Corrupt, "The WebP file is truncated.");
                CheckSize((_data[start + 6] | _data[start + 7] << 8) & 0x3FFF, (_data[start + 8] | _data[start + 9] << 8) & 0x3FFF);
                var decoder = new Vp8Decoder(_data, start, length, _options.AcceptDamaged, _cancellation);
                decoder.Decode();
                var pixels = new byte[decoder.Width * decoder.Height * 4];
                decoder.WriteColors(pixels);
                var alpha = alphaLength == 0 ? null : ReadAlpha(alphaStart, alphaLength, decoder.Width, decoder.Height);
                for (var i = 0; i < decoder.Width * decoder.Height; i++)
                    pixels[i * 4 + 3] = alpha == null ? (byte)255 : alpha[i];
                return new Picture(decoder.Width, decoder.Height, pixels);
            }

            private Picture ReadLossless(int start, int length)
            {
                if (length < 5)
                    throw new MediaFormatException(MediaError.Corrupt, "The WebP file is truncated.");
                var size = Number(_data, start + 1);
                CheckSize((size & 0x3FFF) + 1, (size >> 14 & 0x3FFF) + 1);
                var decoder = new Vp8LDecoder(_data, start, length, _cancellation);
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

            private byte[] ReadAlpha(int start, int length, int width, int height)
            {
                var alpha = new byte[width * height];
                var kind = _data[start] & 3;
                if (kind > 1)
                    throw new MediaFormatException(MediaError.Unsupported, "Unknown compression of the alpha channel.");
                if (kind == 1)
                {
                    var pixels = new Vp8LDecoder(_data, start + 1, length - 1, _cancellation).Decode(width, height);
                    for (var i = 0; i < alpha.Length; i++)
                        alpha[i] = (byte)(pixels[i] >> 8);
                }
                else
                {
                    CheckDamage(length - 1 < alpha.Length);
                    Array.Copy(_data, start + 1, alpha, 0, Math.Min(alpha.Length, length - 1));
                }

                var filter = _data[start] >> 2 & 3;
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
        }
    }
}
