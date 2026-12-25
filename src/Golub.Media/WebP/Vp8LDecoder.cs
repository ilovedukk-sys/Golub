using System;
using System.Threading;

namespace Golub.Media
{
    /// <summary>
    /// Картинка без потерь: VP8L (RFC 9649). Точка — число ARGB. Этим же способом хранится прозрачность картинок с потерями.
    /// </summary>
    internal sealed class Vp8LDecoder
    {
        private const int LengthCodes = 24;
        private const int DistanceCodes = 40;
        private const int MaxCacheBits = 11;

        // Групп кодов в файле может быть 65536. Обычный кодировщик делает их не больше трёх тысяч, и это до 15 МБ.
        private const int MaxCodesSize = 24 * 1024 * 1024;

        // Коды в группе: зелёный вместе с длинами и кэшем, красный, синий, прозрачность, расстояния.
        private const int Green = 0;
        private const int Red = 1;
        private const int Blue = 2;
        private const int Alpha = 3;
        private const int Distance = 4;

        private const int Black = unchecked((int)0xFF000000);

        private static readonly byte[] LengthOrder = { 17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 };

        // Короткие расстояния — это соседние точки: столбец и строка каждой, считая влево и вверх.
        private static readonly sbyte[] Neighbours =
        {
            0, 1, 1, 0, 1, 1, -1, 1, 0, 2, 2, 0, 1, 2, -1, 2,
            2, 1, -2, 1, 2, 2, -2, 2, 0, 3, 3, 0, 1, 3, -1, 3,
            3, 1, -3, 1, 2, 3, -2, 3, 3, 2, -3, 2, 0, 4, 4, 0,
            1, 4, -1, 4, 4, 1, -4, 1, 3, 3, -3, 3, 2, 4, -2, 4,
            4, 2, -4, 2, 0, 5, 3, 4, -3, 4, 4, 3, -4, 3, 5, 0,
            1, 5, -1, 5, 5, 1, -5, 1, 2, 5, -2, 5, 5, 2, -5, 2,
            4, 4, -4, 4, 3, 5, -3, 5, 5, 3, -5, 3, 0, 6, 6, 0,
            1, 6, -1, 6, 6, 1, -6, 1, 2, 6, -2, 6, 6, 2, -6, 2,
            4, 5, -4, 5, 5, 4, -5, 4, 3, 6, -3, 6, 6, 3, -6, 3,
            0, 7, 7, 0, 1, 7, -1, 7, 5, 5, -5, 5, 7, 1, -7, 1,
            4, 6, -4, 6, 6, 4, -6, 4, 2, 7, -2, 7, 7, 2, -7, 2,
            3, 7, -3, 7, 7, 3, -7, 3, 5, 6, -5, 6, 6, 5, -6, 5,
            8, 0, 4, 7, -4, 7, 7, 4, -7, 4, 8, 1, 8, 2, 6, 6,
            -6, 6, 8, 3, 5, 7, -5, 7, 7, 5, -7, 5, 8, 4, 6, 7,
            -6, 7, 7, 6, -7, 6, 8, 5, 7, 7, -7, 7, 8, 6, 8, 7,
        };

        private readonly byte[] _data;
        private readonly int _end;
        private readonly CancellationToken _cancellation;
        private int _position;
        private ulong _bits;
        private int _count;
        private int _excess;

        // Длины кодов, пока код читается, и сколько памяти заняли уже прочитанные.
        private readonly byte[] _lengths = new byte[256 + LengthCodes + (1 << MaxCacheBits)];
        private int _codesSize;

        public Vp8LDecoder(byte[] data, int start, int length, CancellationToken cancellation)
        {
            _cancellation = cancellation;
            _data = data;
            _position = start;
            _end = Math.Min(data.Length, start + length);
        }

        public int Width { get; private set; }
        public int Height { get; private set; }

        public int[] Decode()
        {
            if (ReadBits(8) != 0x2F)
                throw new MediaFormatException(MediaError.Corrupt, "The VP8L header is corrupt.");
            var width = ReadBits(14) + 1;
            var height = ReadBits(14) + 1;
            ReadBits(1); // есть ли прозрачность: видно и по самим точкам
            if (ReadBits(3) != 0)
                throw new MediaFormatException(MediaError.Unsupported, "Unknown version of VP8L.");
            return Decode(width, height);
        }

        /// <summary>У прозрачности нет заголовка: размеры те же, что у картинки.</summary>
        public int[] Decode(int width, int height)
        {
            Width = width;
            Height = height;
            var pixels = ReadTransformed(width, height, 0);
            // Биты читаются с запасом. Оборваны данные, только если понадобились те, которых нет.
            if (_excess > _count)
                throw new MediaFormatException(MediaError.Corrupt, "The VP8L data is truncated.");
            return pixels;
        }

        #region Преобразования

        // Преобразования записаны в том порядке, в каком их применяли, а отменять их нужно с конца.
        private int[] ReadTransformed(int width, int height, int used)
        {
            if (ReadBits(1) == 0)
                return ReadImage(width, height, true);
            var kind = ReadBits(2);
            if ((used & 1 << kind) != 0)
                throw new MediaFormatException(MediaError.Corrupt, "A VP8L transform is repeated.");
            used |= 1 << kind;
            switch (kind)
            {
                case 0:
                {
                    var bits = ReadBits(3) + 2;
                    var modes = ReadImage(Blocks(width, bits), Blocks(height, bits), false);
                    var pixels = ReadTransformed(width, height, used);
                    UndoPrediction(pixels, width, height, modes, bits);
                    return pixels;
                }
                case 1:
                {
                    var bits = ReadBits(3) + 2;
                    var factors = ReadImage(Blocks(width, bits), Blocks(height, bits), false);
                    var pixels = ReadTransformed(width, height, used);
                    UndoColor(pixels, width, height, factors, bits);
                    return pixels;
                }
                case 2:
                {
                    var pixels = ReadTransformed(width, height, used);
                    for (var i = 0; i < pixels.Length; i++)
                    {
                        var green = pixels[i] >> 8 & 0xFF;
                        pixels[i] = pixels[i] & unchecked((int)0xFF00FF00) | (pixels[i] & 0xFF00FF) + (green << 16 | green) & 0xFF00FF;
                    }
                    return pixels;
                }
                default:
                {
                    var size = ReadBits(8) + 1;
                    var palette = ReadImage(size, 1, false);
                    for (var i = 1; i < size; i++)
                        palette[i] = Add(palette[i], palette[i - 1]);
                    var bits = size <= 2 ? 3 : size <= 4 ? 2 : size <= 16 ? 1 : 0;
                    return UndoPalette(ReadTransformed(Blocks(width, bits), height, used), width, height, palette, bits);
                }
            }
        }

        private static int Blocks(int size, int bits)
        {
            return size + (1 << bits) - 1 >> bits;
        }

        // Каждый канал складывается отдельно, без переноса в соседний.
        private static int Add(int a, int b)
        {
            return (int)(((a & 0xFF00FF00u) + (b & 0xFF00FF00u) & 0xFF00FF00u) | ((a & 0x00FF00FFu) + (b & 0x00FF00FFu) & 0x00FF00FFu));
        }

        private void UndoPrediction(int[] p, int width, int height, int[] modes, int bits)
        {
            p[0] = Add(p[0], Black);
            for (var x = 1; x < width; x++)
                p[x] = Add(p[x], p[x - 1]);
            var columns = Blocks(width, bits);
            for (var y = 1; y < height; y++)
            {
                _cancellation.ThrowIfCancellationRequested();
                var at = y * width;
                p[at] = Add(p[at], p[at - width]);
                for (var x = 1; x < width; x++)
                {
                    var mode = modes[(y >> bits) * columns + (x >> bits)] >> 8 & 0xF;
                    p[at + x] = Add(p[at + x], Predict(mode, p, at + x, width));
                }
            }
        }

        // У последней точки строки соседом справа сверху считается первая точка её же строки: в памяти она следующая.
        private static int Predict(int mode, int[] p, int at, int width)
        {
            int left = p[at - 1], top = p[at - width];
            switch (mode)
            {
                case 1:
                    return left;
                case 2:
                    return top;
                case 3:
                    return p[at - width + 1];
                case 4:
                    return p[at - width - 1];
                case 5:
                    return Average(Average(left, p[at - width + 1]), top);
                case 6:
                    return Average(left, p[at - width - 1]);
                case 7:
                    return Average(left, top);
                case 8:
                    return Average(p[at - width - 1], top);
                case 9:
                    return Average(top, p[at - width + 1]);
                case 10:
                    return Average(Average(left, p[at - width - 1]), Average(top, p[at - width + 1]));
                case 11:
                    return Select(left, top, p[at - width - 1]);
                case 12:
                    return Combine(left, top, p[at - width - 1], false);
                case 13:
                    return Combine(Average(left, top), 0, p[at - width - 1], true);
                default:
                    return Black;
            }
        }

        private static int Average(int a, int b)
        {
            return (int)((((uint)(a ^ b) & 0xFEFEFEFEu) >> 1) + (uint)(a & b));
        }

        private static int Select(int left, int top, int corner)
        {
            var toLeft = 0;
            var toTop = 0;
            for (var shift = 0; shift < 32; shift += 8)
            {
                int l = left >> shift & 0xFF, t = top >> shift & 0xFF, c = corner >> shift & 0xFF;
                toLeft += Math.Abs(t - c);
                toTop += Math.Abs(l - c);
            }
            return toLeft < toTop ? left : top;
        }

        /// <param name="isHalf">false: a + b − c, true: a + (a − c) / 2.</param>
        private static int Combine(int a, int b, int c, bool isHalf)
        {
            var result = 0;
            for (var shift = 0; shift < 32; shift += 8)
            {
                int x = a >> shift & 0xFF, y = b >> shift & 0xFF, z = c >> shift & 0xFF;
                var value = isHalf ? x + (x - z) / 2 : x + y - z;
                result |= (value < 0 ? 0 : value > 255 ? 255 : value) << shift;
            }
            return result;
        }

        private void UndoColor(int[] p, int width, int height, int[] factors, int bits)
        {
            var columns = Blocks(width, bits);
            for (var y = 0; y < height; y++)
            {
                _cancellation.ThrowIfCancellationRequested();
                for (var x = 0; x < width; x++)
                {
                    var factor = factors[(y >> bits) * columns + (x >> bits)];
                    var pixel = p[y * width + x];
                    var green = pixel >> 8;
                    var red = (pixel >> 16) + Shift(factor, green) & 0xFF;
                    var blue = pixel + Shift(factor >> 8, green) + Shift(factor >> 16, red) & 0xFF;
                    p[y * width + x] = pixel & unchecked((int)0xFF00FF00) | red << 16 | blue;
                }
            }
        }

        private static int Shift(int factor, int color)
        {
            return (sbyte)factor * (sbyte)color >> 5;
        }

        // Если цветов мало, в одной точке упаковано несколько номеров.
        private static int[] UndoPalette(int[] packed, int width, int height, int[] palette, int bits)
        {
            var result = new int[width * height];
            var columns = Blocks(width, bits);
            var size = 8 >> bits;
            var mask = (1 << size) - 1;
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var number = packed[y * columns + (x >> bits)] >> 8 + (x & (1 << bits) - 1) * size & mask;
                    result[y * width + x] = number < palette.Length ? palette[number] : 0;
                }
            return result;
        }

        #endregion

        #region Точки

        /// <param name="isMain">Сама картинка: в ней разные участки могут пользоваться разными кодами.</param>
        private int[] ReadImage(int width, int height, bool isMain)
        {
            var cacheBits = ReadBits(1) == 0 ? 0 : ReadBits(4);
            if (cacheBits > MaxCacheBits)
                throw new MediaFormatException(MediaError.Corrupt, "The VP8L color cache is too large.");
            int[] map = null;
            var mapBits = 0;
            var groups = 1;
            bool[] isUsed = null;
            if (isMain && ReadBits(1) == 1)
            {
                mapBits = ReadBits(3) + 2;
                map = ReadImage(Blocks(width, mapBits), Blocks(height, mapBits), false);
                for (var i = 0; i < map.Length; i++)
                {
                    map[i] = map[i] >> 8 & 0xFFFF;
                    groups = Math.Max(groups, map[i] + 1);
                }
                isUsed = new bool[groups];
                foreach (var group in map)
                    isUsed[group] = true;
            }
            var cache = cacheBits == 0 ? null : new int[1 << cacheBits];
            var codes = new PrefixCode[groups][];
            for (var i = 0; i < groups; i++)
            {
                CheckEnd();
                _cancellation.ThrowIfCancellationRequested();
                var group = new[]
                {
                    ReadCode(256 + LengthCodes + (cache?.Length ?? 0)), ReadCode(256), ReadCode(256), ReadCode(256), ReadCode(DistanceCodes),
                };
                if (isUsed != null && !isUsed[i])
                    continue; // прочитать их нужно, а хранить незачем
                codes[i] = group;
                foreach (var code in group)
                    _codesSize += code.Size;
                if (_codesSize > MaxCodesSize)
                    throw new MediaFormatException(MediaError.TooLarge, "The VP8L prefix codes take too much memory.");
            }
            return ReadPixels(width, height, codes, map, mapBits, cache, cacheBits);
        }

        private int[] ReadPixels(int width, int height, PrefixCode[][] codes, int[] map, int mapBits, int[] cache, int cacheBits)
        {
            var pixels = new int[width * height];
            var columns = Blocks(width, mapBits);
            var at = 0;
            var checkedRow = -1;
            while (at < pixels.Length)
            {
                CheckEnd();
                int x = at % width, y = at / width;
                if (y != checkedRow)
                    _cancellation.ThrowIfCancellationRequested();
                checkedRow = y;
                var group = codes[map == null ? 0 : map[(y >> mapBits) * columns + (x >> mapBits)]];
                var code = ReadSymbol(group[Green]);
                if (code < 256)
                {
                    var red = ReadSymbol(group[Red]);
                    var blue = ReadSymbol(group[Blue]);
                    pixels[at++] = ReadSymbol(group[Alpha]) << 24 | red << 16 | code << 8 | blue;
                    if (cache != null)
                        cache[CacheIndex(pixels[at - 1], cacheBits)] = pixels[at - 1];
                }
                else if (code < 256 + LengthCodes)
                {
                    var length = ReadLength(code - 256);
                    var from = at - DistanceOf(ReadLength(ReadSymbol(group[Distance])), width);
                    if (from < 0)
                        throw new MediaFormatException(MediaError.Corrupt, "A VP8L reference points before the picture.");
                    for (length = Math.Min(length, pixels.Length - at); length > 0; length--)
                    {
                        pixels[at] = pixels[from++];
                        if (cache != null)
                            cache[CacheIndex(pixels[at], cacheBits)] = pixels[at];
                        at++;
                    }
                }
                else
                {
                    if (cache == null || code - 256 - LengthCodes >= cache.Length)
                        throw new MediaFormatException(MediaError.Corrupt, "There is no such color in the VP8L cache.");
                    pixels[at] = cache[code - 256 - LengthCodes];
                    cache[CacheIndex(pixels[at], cacheBits)] = pixels[at];
                    at++;
                }
            }
            return pixels;
        }

        private static int CacheIndex(int pixel, int bits)
        {
            return (int)(unchecked(0x1E35A7BDu * (uint)pixel) >> 32 - bits);
        }

        private void CheckEnd()
        {
            if (_excess > 64)
                throw new MediaFormatException(MediaError.Corrupt, "The VP8L data is truncated.");
        }

        private int ReadLength(int code)
        {
            if (code < 4)
                return code + 1;
            var extra = code - 2 >> 1;
            return (2 + (code & 1) << extra) + ReadBits(extra) + 1;
        }

        private static int DistanceOf(int code, int width)
        {
            if (code > Neighbours.Length / 2)
                return code - Neighbours.Length / 2;
            return Math.Max(1, Neighbours[code * 2 - 2] + Neighbours[code * 2 - 1] * width);
        }

        #endregion

        #region Коды

        private PrefixCode ReadCode(int alphabet)
        {
            var lengths = _lengths;
            Array.Clear(lengths, 0, alphabet);
            if (ReadBits(1) == 1)
            {
                var count = ReadBits(1) + 1;
                var first = ReadBits(ReadBits(1) == 0 ? 1 : 8);
                var second = count == 2 ? ReadBits(8) : first;
                if (first >= alphabet || second >= alphabet)
                    throw new MediaFormatException(MediaError.Corrupt, "A VP8L prefix code is corrupt.");
                lengths[first] = lengths[second] = 1;
                return new PrefixCode(lengths, alphabet);
            }

            var own = new byte[LengthOrder.Length];
            var used = ReadBits(4) + 4;
            for (var i = 0; i < used; i++)
                own[LengthOrder[i]] = (byte)ReadBits(3);
            var code = new PrefixCode(own, own.Length);
            var left = ReadBits(1) == 0 ? alphabet : 2 + ReadBits(2 + 2 * ReadBits(3));
            byte previous = 8;
            for (var i = 0; i < alphabet && left > 0; left--)
            {
                var symbol = ReadSymbol(code);
                if (symbol < 16)
                {
                    lengths[i++] = (byte)symbol;
                    if (symbol != 0)
                        previous = (byte)symbol;
                    continue;
                }
                var repeat = symbol == 16 ? 3 + ReadBits(2) : symbol == 17 ? 3 + ReadBits(3) : 11 + ReadBits(7);
                if (i + repeat > alphabet)
                    throw new MediaFormatException(MediaError.Corrupt, "A VP8L prefix code is corrupt.");
                for (; repeat > 0; repeat--)
                    lengths[i++] = symbol == 16 ? previous : (byte)0;
            }
            return new PrefixCode(lengths, alphabet);
        }

        private int ReadSymbol(PrefixCode code)
        {
            Fill();
            int length;
            var symbol = code.Find((int)_bits & 0x7FFF, out length);
            Skip(length);
            return symbol;
        }

        private int ReadBits(int count)
        {
            Fill();
            var value = (int)(_bits & (1ul << count) - 1);
            Skip(count);
            return value;
        }

        // За концом данных читаются нули: потом по _excess видно, что данных не хватило.
        private void Fill()
        {
            while (_count <= 56)
            {
                if (_position < _end)
                    _bits |= (ulong)_data[_position++] << _count;
                else
                    _excess += 8;
                _count += 8;
            }
        }

        private void Skip(int count)
        {
            _bits >>= count;
            _count -= count;
        }

        #endregion

        /// <summary>Префиксный код. Короткие коды находятся по таблице, длинные — перебором длин.</summary>
        private sealed class PrefixCode
        {
            private const int MaxLength = 15;
            private const int MaxTableBits = 8;

            // Символ и длина кода; 0 — код длиннее таблицы.
            private readonly ushort[] _table;
            private readonly int _tableBits;
            private readonly int[] _first;
            private readonly int[] _offset;
            private readonly int[] _counts;
            private readonly ushort[] _sorted;
            private readonly int _single = -1;

            /// <param name="count">Сколько в алфавите символов: массив может быть длиннее.</param>
            public PrefixCode(byte[] lengths, int count)
            {
                var total = 0;
                var longest = 0;
                for (var i = 0; i < count; i++)
                    if (lengths[i] != 0)
                    {
                        longest = Math.Max(longest, lengths[i]);
                        _single = i;
                        total++;
                    }
                if (total <= 1)
                {
                    _single = Math.Max(0, _single); // единственный символ не занимает ни одного бита
                    return;
                }
                _single = -1;

                _counts = new int[MaxLength + 1];
                _first = new int[MaxLength + 2];
                _offset = new int[MaxLength + 2];
                for (var i = 0; i < count; i++)
                    if (lengths[i] != 0)
                        _counts[lengths[i]]++;
                var left = 1;
                for (var length = 1; length <= MaxLength; length++)
                {
                    left = left * 2 - _counts[length];
                    if (left < 0)
                        throw new MediaFormatException(MediaError.Corrupt, "A VP8L prefix code is corrupt.");
                    _first[length + 1] = _first[length] + _counts[length] << 1;
                    _offset[length + 1] = _offset[length] + _counts[length];
                }
                if (left != 0)
                    throw new MediaFormatException(MediaError.Corrupt, "A VP8L prefix code is incomplete.");

                _sorted = new ushort[total];
                var next = (int[])_offset.Clone();
                for (var i = 0; i < count; i++)
                    if (lengths[i] != 0)
                        _sorted[next[lengths[i]]++] = (ushort)i;
                _tableBits = Math.Min(MaxTableBits, longest);
                _table = new ushort[1 << _tableBits];
                for (var length = 1; length <= _tableBits; length++)
                    for (var i = 0; i < _counts[length]; i++)
                    {
                        var reversed = Reverse(_first[length] + i, length);
                        for (var j = reversed; j < _table.Length; j += 1 << length)
                            _table[j] = (ushort)(_sorted[_offset[length] + i] << 4 | length);
                    }
            }

            /// <summary>Сколько байт памяти занимает код: сами таблицы, а с ними заголовки объектов и массивы счётчиков.</summary>
            public int Size
            {
                get { return _table == null ? 64 : 400 + (_table.Length + _sorted.Length) * 2; }
            }

            /// <param name="bits">Следующие 15 бит; первый прочитанный — младший.</param>
            public int Find(int bits, out int length)
            {
                length = 0;
                if (_single >= 0)
                    return _single;
                var found = _table[bits & (1 << _tableBits) - 1];
                if (found != 0)
                {
                    length = found & 0xF;
                    return found >> 4;
                }
                var code = Reverse(bits & (1 << _tableBits) - 1, _tableBits);
                for (length = _tableBits + 1; length <= MaxLength; length++)
                {
                    code = code << 1 | bits >> length - 1 & 1;
                    var index = code - _first[length];
                    if (index < _counts[length])
                        return _sorted[_offset[length] + index];
                }
                throw new MediaFormatException(MediaError.Corrupt, "A VP8L prefix code is corrupt.");
            }

            private static int Reverse(int value, int length)
            {
                var result = 0;
                for (; length > 0; length--, value >>= 1)
                    result = result << 1 | value & 1;
                return result;
            }
        }
    }
}
