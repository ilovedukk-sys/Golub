using System;
using System.Threading;

namespace Golub.Media
{
    /// <summary>
    /// Картинка с потерями: один ключевой кадр VP8 (RFC 6386). Сначала восстанавливается весь кадр и только потом
    /// сглаживаются границы блоков: предсказание опирается на несглаженные точки.
    /// </summary>
    internal sealed class Vp8Decoder
    {
        // Виды предсказания: первые четыре есть и у целого макроблока, и у его частей 4×4.
        private const int Dc = 0;
        private const int Gradient = 1;
        private const int Vertical = 2;
        private const int Horizontal = 3;

        private const int Segments = 4;

        // Что «стоит» выше и левее картинки.
        private const byte Above = 127;
        private const byte Left = 129;

        private static readonly byte[] Bands = { 0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7, 0 };
        private static readonly byte[] Zigzag = { 0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15 };
        private static readonly byte[][] LongValues =
        {
            new byte[] { 173, 148, 140 }, new byte[] { 176, 155, 140, 135 }, new byte[] { 180, 157, 141, 134, 130 },
            new byte[] { 254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129 },
        };

        private readonly byte[] _data;
        private readonly bool _acceptsDamaged;
        private readonly CancellationToken _cancellation;
        private readonly int _columns;
        private readonly int _rows;
        private readonly BoolReader _header;
        private readonly BoolReader[] _parts;
        private readonly byte[] _probabilities = (byte[])Vp8Tables.CoefficientProbabilities.Clone();

        // Настройки, которые могут отличаться у четырёх видов участков.
        private readonly int[] _segmentQuantizer = new int[Segments];
        private readonly int[] _segmentLevel = new int[Segments];
        private readonly int[] _segmentProbabilities = { 255, 255, 255 };
        private readonly int[][] _quantizers = new int[Segments][];
        private bool _hasSegments;
        private bool _hasSegmentMap;
        private bool _isSegmentAbsolute;

        private bool _isSimpleFilter;
        private int _level;
        private int _sharpness;
        private bool _hasLevelChange;
        private int _intraChange;
        private int _smallBlocksChange;
        private int _skipProbability = -1;

        private readonly Plane _y;
        private readonly Plane _u;
        private readonly Plane _v;

        // Соседи сверху и слева: виды предсказания и были ли у них коэффициенты.
        private readonly byte[] _modesAbove;
        private readonly byte[] _modesLeft = new byte[4];
        private readonly byte[] _filledAbove;
        private readonly byte[] _filledLeft = new byte[9];

        private readonly int[] _coefficients = new int[25 * 16];
        private readonly int[] _temporary = new int[16];
        private readonly byte[] _smallModes = new byte[16];
        private readonly byte[] _corner = new byte[4];

        // Для сглаживания: сила и нужно ли трогать границы внутри макроблока.
        private readonly byte[] _levels;
        private readonly bool[] _hasInner;

        /// <param name="acceptsDamaged">Если данных не хватило, показать то, что есть.</param>
        public Vp8Decoder(byte[] data, int start, int length, bool acceptsDamaged, CancellationToken cancellation)
        {
            _data = data;
            _acceptsDamaged = acceptsDamaged;
            _cancellation = cancellation;
            if (length < 10 || (data[start] & 1) != 0 || data[start + 3] != 0x9D || data[start + 4] != 0x01 || data[start + 5] != 0x2A)
                throw new MediaFormatException(MediaError.Corrupt, "The VP8 data has no key frame.");
            var firstSize = (data[start] | data[start + 1] << 8 | data[start + 2] << 16) >> 5;
            Width = (data[start + 6] | data[start + 7] << 8) & 0x3FFF;
            Height = (data[start + 8] | data[start + 9] << 8) & 0x3FFF;
            if (Width == 0 || Height == 0 || firstSize > length - 10)
                throw new MediaFormatException(MediaError.Corrupt, "The VP8 header is corrupt.");
            _columns = (Width + 15) / 16;
            _rows = (Height + 15) / 16;
            _y = new Plane(_columns * 16, _rows * 16);
            _u = new Plane(_columns * 8, _rows * 8);
            _v = new Plane(_columns * 8, _rows * 8);
            _modesAbove = new byte[_columns * 4];
            _filledAbove = new byte[_columns * 9];
            _levels = new byte[_columns * _rows];
            _hasInner = new bool[_columns * _rows];

            _header = new BoolReader(data, start + 10, firstSize);
            _parts = ReadHeader(start + 10 + firstSize, start + length);
        }

        public int Width { get; }
        public int Height { get; }

        public void Decode()
        {
            for (var row = 0; row < _rows; row++)
            {
                _cancellation.ThrowIfCancellationRequested();
                Array.Clear(_modesLeft, 0, _modesLeft.Length);
                Array.Clear(_filledLeft, 0, _filledLeft.Length);
                var part = _parts[row % _parts.Length];
                for (var column = 0; column < _columns; column++)
                    DecodeBlock(column, row, part);
                if ((_header.IsExhausted || part.IsExhausted) && !_acceptsDamaged)
                    throw new MediaFormatException(MediaError.Corrupt, "The VP8 data is truncated.");
            }
            if (_level == 0)
                return;
            for (var row = 0; row < _rows; row++)
            {
                _cancellation.ThrowIfCancellationRequested();
                for (var column = 0; column < _columns; column++)
                    Smooth(column, row);
            }
        }

        #region Заголовок

        private BoolReader[] ReadHeader(int position, int end)
        {
            _header.ReadNumber(2); // цветовое пространство и способ обрезки: для WebP не важны
            ReadSegments();
            ReadFilter();

            var count = 1 << _header.ReadNumber(2);
            var parts = new BoolReader[count];
            var start = position + 3 * (count - 1);
            for (var i = 0; i < count; i++)
            {
                var size = Math.Max(0, end - start);
                if (i < count - 1 && position + 3 <= end)
                    size = Math.Min(size, _data[position] | _data[position + 1] << 8 | _data[position + 2] << 16);
                parts[i] = new BoolReader(_data, start, size);
                position += 3;
                start += size;
            }

            ReadQuantizers();
            _header.ReadFlag(); // сохранять ли вероятности для следующих кадров, а здесь кадр один
            for (var i = 0; i < _probabilities.Length; i++)
                if (_header.Read(Vp8Tables.CoefficientUpdateProbabilities[i]))
                    _probabilities[i] = (byte)_header.ReadNumber(8);
            if (_header.ReadFlag())
                _skipProbability = _header.ReadNumber(8);
            return parts;
        }

        private void ReadSegments()
        {
            _hasSegments = _header.ReadFlag();
            if (!_hasSegments)
                return;
            _hasSegmentMap = _header.ReadFlag();
            if (_header.ReadFlag())
            {
                _isSegmentAbsolute = _header.ReadFlag();
                for (var i = 0; i < Segments; i++)
                    _segmentQuantizer[i] = _header.ReadOptional(7);
                for (var i = 0; i < Segments; i++)
                    _segmentLevel[i] = _header.ReadOptional(6);
            }
            if (_hasSegmentMap)
                for (var i = 0; i < _segmentProbabilities.Length; i++)
                    if (_header.ReadFlag())
                        _segmentProbabilities[i] = _header.ReadNumber(8);
        }

        private void ReadFilter()
        {
            _isSimpleFilter = _header.ReadFlag();
            _level = _header.ReadNumber(6);
            _sharpness = _header.ReadNumber(3);
            _hasLevelChange = _header.ReadFlag();
            if (!_hasLevelChange || !_header.ReadFlag())
                return;
            // Из восьми поправок к ключевому кадру относятся две.
            for (var i = 0; i < 8; i++)
            {
                var change = _header.ReadFlag() ? (int?)_header.ReadSigned(6) : null;
                if (i == 0)
                    _intraChange = change ?? 0;
                else if (i == 4)
                    _smallBlocksChange = change ?? 0;
            }
        }

        private void ReadQuantizers()
        {
            var common = _header.ReadNumber(7);
            var lumaDc = _header.ReadOptional(4);
            var secondDc = _header.ReadOptional(4);
            var secondAc = _header.ReadOptional(4);
            var chromaDc = _header.ReadOptional(4);
            var chromaAc = _header.ReadOptional(4);
            for (var i = 0; i < Segments; i++)
            {
                var index = !_hasSegments ? common : _segmentQuantizer[i] + (_isSegmentAbsolute ? 0 : common);
                _quantizers[i] = new[]
                {
                    Vp8Tables.DcQuantizers[Limit(index + lumaDc, 127)], Vp8Tables.AcQuantizers[Limit(index, 127)],
                    Vp8Tables.DcQuantizers[Limit(index + secondDc, 127)] * 2, Math.Max(8, Vp8Tables.AcQuantizers[Limit(index + secondAc, 127)] * 155 / 100),
                    Vp8Tables.DcQuantizers[Limit(index + chromaDc, 117)], Vp8Tables.AcQuantizers[Limit(index + chromaAc, 127)],
                };
            }
        }

        private static int Limit(int value, int max)
        {
            return value < 0 ? 0 : value > max ? max : value;
        }

        #endregion

        #region Макроблок

        private void DecodeBlock(int column, int row, BoolReader part)
        {
            var segment = 0;
            if (_hasSegmentMap)
                segment = !_header.Read(_segmentProbabilities[0])
                    ? (_header.Read(_segmentProbabilities[1]) ? 1 : 0)
                    : (_header.Read(_segmentProbabilities[2]) ? 3 : 2);
            var isEmpty = _skipProbability >= 0 && _header.Read(_skipProbability);
            var hasSmallBlocks = !_header.Read(145);
            var mode = Dc;
            if (hasSmallBlocks)
            {
                ReadSmallModes(column * 4);
            }
            else
            {
                mode = _header.Read(156) ? (_header.Read(128) ? Gradient : Horizontal) : (_header.Read(163) ? Vertical : Dc);
                for (var i = 0; i < 4; i++)
                    _modesAbove[column * 4 + i] = _modesLeft[i] = (byte)mode;
            }
            var chromaMode = !_header.Read(142) ? Dc : !_header.Read(114) ? Vertical : _header.Read(183) ? Gradient : Horizontal;

            if (isEmpty)
                ForgetNeighbours(column * 9, hasSmallBlocks);
            else
                isEmpty = !ReadCoefficients(column * 9, part, _quantizers[segment], hasSmallBlocks);

            if (hasSmallBlocks)
                PredictSmallBlocks(column, row, isEmpty);
            else
                PredictLarge(column, row, mode, isEmpty);
            PredictChroma(_u, column, row, chromaMode, isEmpty, 16);
            PredictChroma(_v, column, row, chromaMode, isEmpty, 20);
            if (!isEmpty)
                Array.Clear(_coefficients, 0, _coefficients.Length);

            _levels[row * _columns + column] = (byte)LevelOf(segment, hasSmallBlocks);
            _hasInner[row * _columns + column] = hasSmallBlocks || !isEmpty;
        }

        private void ReadSmallModes(int above)
        {
            for (var y = 0; y < 4; y++)
                for (var x = 0; x < 4; x++)
                {
                    var p = (_modesAbove[above + x] * 10 + _modesLeft[y]) * 9;
                    _smallModes[y * 4 + x] = _modesAbove[above + x] = _modesLeft[y] = (byte)ReadSmallMode(p);
                }
        }

        private int ReadSmallMode(int p)
        {
            var table = Vp8Tables.SubblockModeProbabilities;
            if (!_header.Read(table[p]))
                return Dc;
            if (!_header.Read(table[p + 1]))
                return Gradient;
            if (!_header.Read(table[p + 2]))
                return Vertical;
            if (!_header.Read(table[p + 3]))
                return !_header.Read(table[p + 4]) ? Horizontal : _header.Read(table[p + 5]) ? 6 : 5;
            if (!_header.Read(table[p + 6]))
                return 4;
            return !_header.Read(table[p + 7]) ? 7 : _header.Read(table[p + 8]) ? 9 : 8;
        }

        private int LevelOf(int segment, bool hasSmallBlocks)
        {
            var level = !_hasSegments ? _level : _segmentLevel[segment] + (_isSegmentAbsolute ? 0 : _level);
            if (_hasLevelChange)
                level += _intraChange + (hasSmallBlocks ? _smallBlocksChange : 0);
            return Limit(level, 63);
        }

        #endregion

        #region Коэффициенты

        // У каждого столбца девять признаков: четыре у яркости, по два у цветов и один у общих коэффициентов яркости.
        private void ForgetNeighbours(int above, bool hasSmallBlocks)
        {
            var count = hasSmallBlocks ? 8 : 9;
            Array.Clear(_filledAbove, above, count);
            Array.Clear(_filledLeft, 0, count);
        }

        /// <returns>false, если все коэффициенты оказались нулями.</returns>
        private bool ReadCoefficients(int above, BoolReader part, int[] quantizers, bool hasSmallBlocks)
        {
            var isFilled = false;
            var first = 0;
            var kind = 3;
            if (!hasSmallBlocks)
            {
                // Первые коэффициенты шестнадцати блоков яркости преобразованы ещё раз и записаны отдельно.
                const int second = 24 * 16;
                var end = ReadBlock(part, 1, _filledAbove[above + 8] + _filledLeft[8], 0, second, quantizers[2], quantizers[3]);
                _filledAbove[above + 8] = _filledLeft[8] = (byte)(end > 0 ? 1 : 0);
                if (end > 0)
                    isFilled = SpreadSecond(second);
                first = 1;
                kind = 0;
            }
            for (var i = 0; i < 16; i++)
                isFilled |= ReadNext(part, kind, above + i % 4, i / 4, first, i * 16, quantizers[0], quantizers[1]);
            for (var i = 0; i < 8; i++)
                isFilled |= ReadNext(part, 2, above + 4 + i / 4 * 2 + i % 2, 4 + i / 4 * 2 + i / 2 % 2, 0, (16 + i) * 16, quantizers[4], quantizers[5]);
            return isFilled;
        }

        private bool ReadNext(BoolReader part, int kind, int above, int left, int first, int target, int dc, int ac)
        {
            var end = ReadBlock(part, kind, _filledAbove[above] + _filledLeft[left], first, target, dc, ac);
            _filledAbove[above] = _filledLeft[left] = (byte)(end > first ? 1 : 0);
            return end > first;
        }

        /// <returns>Номер, следующий за последним ненулевым коэффициентом.</returns>
        private int ReadBlock(BoolReader part, int kind, int context, int first, int target, int dc, int ac)
        {
            var p = _probabilities;
            var kindStart = kind * 8 * 3 * 11;
            var i = first;
            var at = kindStart + (Bands[i] * 3 + context) * 11;
            while (i < 16)
            {
                if (!part.Read(p[at]))
                    return i;
                while (!part.Read(p[at + 1]))
                {
                    if (++i == 16)
                        return 16;
                    at = kindStart + Bands[i] * 33;
                }
                var value = 1;
                var next = 1;
                if (part.Read(p[at + 2]))
                {
                    value = ReadLarge(part, p, at);
                    next = 2;
                }
                _coefficients[target + Zigzag[i]] = (part.ReadFlag() ? -value : value) * (i == 0 ? dc : ac);
                i++;
                at = kindStart + (Bands[i] * 3 + next) * 11;
            }
            return 16;
        }

        private static int ReadLarge(BoolReader part, byte[] p, int at)
        {
            if (!part.Read(p[at + 3]))
                return !part.Read(p[at + 4]) ? 2 : part.Read(p[at + 5]) ? 4 : 3;
            if (!part.Read(p[at + 6]))
            {
                if (!part.Read(p[at + 7]))
                    return part.Read(159) ? 6 : 5;
                var middle = part.Read(165) ? 9 : 7;
                return part.Read(145) ? middle + 1 : middle;
            }
            var category = part.Read(p[at + 8]) ? 2 : 0;
            if (part.Read(p[at + 9 + category / 2]))
                category++;
            var value = 0;
            foreach (var probability in LongValues[category])
                value = value * 2 + (part.Read(probability) ? 1 : 0);
            return value + 3 + (8 << category);
        }

        // Преобразование Уолша — Адамара: раздаёт общие коэффициенты шестнадцати блокам.
        private bool SpreadSecond(int from)
        {
            var c = _coefficients;
            var t = _temporary;
            for (var i = 0; i < 4; i++)
            {
                var a0 = c[from + i] + c[from + 12 + i];
                var a1 = c[from + 4 + i] + c[from + 8 + i];
                var a2 = c[from + 4 + i] - c[from + 8 + i];
                var a3 = c[from + i] - c[from + 12 + i];
                t[i] = a0 + a1;
                t[8 + i] = a0 - a1;
                t[4 + i] = a3 + a2;
                t[12 + i] = a3 - a2;
            }
            var isFilled = false;
            for (var i = 0; i < 4; i++)
            {
                var start = t[i * 4] + 3;
                var a0 = start + t[i * 4 + 3];
                var a1 = t[i * 4 + 1] + t[i * 4 + 2];
                var a2 = t[i * 4 + 1] - t[i * 4 + 2];
                var a3 = start - t[i * 4 + 3];
                var to = i * 64;
                c[to] = a0 + a1 >> 3;
                c[to + 16] = a3 + a2 >> 3;
                c[to + 32] = a0 - a1 >> 3;
                c[to + 48] = a3 - a2 >> 3;
                isFilled |= (c[to] | c[to + 16] | c[to + 32] | c[to + 48]) != 0;
            }
            return isFilled;
        }

        /// <summary>Обратное косинусное преобразование: прибавляет поправку к предсказанному блоку 4×4.</summary>
        private void AddBlock(int from, byte[] pixels, int at, int stride)
        {
            var c = _coefficients;
            var t = _temporary;
            for (var i = 0; i < 4; i++)
            {
                var a = c[from + i] + c[from + 8 + i];
                var b = c[from + i] - c[from + 8 + i];
                var x = (c[from + 4 + i] * 35468 >> 16) - ((c[from + 12 + i] * 20091 >> 16) + c[from + 12 + i]);
                var y = (c[from + 4 + i] * 20091 >> 16) + c[from + 4 + i] + (c[from + 12 + i] * 35468 >> 16);
                t[i * 4] = a + y;
                t[i * 4 + 1] = b + x;
                t[i * 4 + 2] = b - x;
                t[i * 4 + 3] = a - y;
            }
            for (var i = 0; i < 4; i++, at += stride)
            {
                var a = t[i] + 4 + t[8 + i];
                var b = t[i] + 4 - t[8 + i];
                var x = (t[4 + i] * 35468 >> 16) - ((t[12 + i] * 20091 >> 16) + t[12 + i]);
                var y = (t[4 + i] * 20091 >> 16) + t[4 + i] + (t[12 + i] * 35468 >> 16);
                pixels[at] = Clip(pixels[at] + (a + y >> 3));
                pixels[at + 1] = Clip(pixels[at + 1] + (b + x >> 3));
                pixels[at + 2] = Clip(pixels[at + 2] + (b - x >> 3));
                pixels[at + 3] = Clip(pixels[at + 3] + (a - y >> 3));
            }
        }

        private static byte Clip(int value)
        {
            return (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
        }

        #endregion

        #region Предсказание

        private void PredictLarge(int column, int row, int mode, bool isEmpty)
        {
            var at = _y.At(column * 16, row * 16);
            Predict(_y, at, 16, mode, row > 0, column > 0);
            if (isEmpty)
                return;
            for (var i = 0; i < 16; i++)
                AddBlock(i * 16, _y.Pixels, at + i / 4 * 4 * _y.Stride + i % 4 * 4, _y.Stride);
        }

        private void PredictChroma(Plane plane, int column, int row, int mode, bool isEmpty, int block)
        {
            var at = plane.At(column * 8, row * 8);
            Predict(plane, at, 8, mode, row > 0, column > 0);
            if (isEmpty)
                return;
            for (var i = 0; i < 4; i++)
                AddBlock((block + i) * 16, plane.Pixels, at + i / 2 * 4 * plane.Stride + i % 2 * 4, plane.Stride);
        }

        private static void Predict(Plane plane, int at, int size, int mode, bool hasAbove, bool hasLeft)
        {
            var p = plane.Pixels;
            var stride = plane.Stride;
            if (mode == Dc)
            {
                var sum = 0;
                for (var i = 0; i < size; i++)
                    sum += (hasAbove ? p[at - stride + i] : 0) + (hasLeft ? p[at + i * stride - 1] : 0);
                var count = (hasAbove ? size : 0) + (hasLeft ? size : 0);
                var average = (byte)(count == 0 ? 128 : (sum + count / 2) / count);
                for (var y = 0; y < size; y++)
                    for (var x = 0; x < size; x++)
                        p[at + y * stride + x] = average;
                return;
            }
            for (var y = 0; y < size; y++)
            {
                var line = at + y * stride;
                if (mode == Vertical)
                    Array.Copy(p, at - stride, p, line, size);
                else if (mode == Horizontal)
                    for (var x = 0; x < size; x++)
                        p[line + x] = p[line - 1];
                else
                    AddGradient(p, line, at - stride, size);
            }
        }

        // Левый сосед плюс изменение, которое произошло вдоль верхней строки.
        private static void AddGradient(byte[] p, int line, int above, int size)
        {
            var change = p[line - 1] - p[above - 1];
            for (var x = 0; x < size; x++)
                p[line + x] = Clip(p[above + x] + change);
        }

        private void PredictSmallBlocks(int column, int row, bool isEmpty)
        {
            var p = _y.Pixels;
            var stride = _y.Stride;
            var start = _y.At(column * 16, row * 16);
            // Точки правее верхней строки. Для нижних рядов их берут там же: блока справа ещё нет.
            var corner = start - stride + 16;
            for (var i = 0; i < 4; i++)
                _corner[i] = row > 0 && column == _columns - 1 ? p[corner - 1] : p[corner + i];
            for (var i = 0; i < 16; i++)
            {
                var at = start + i / 4 * 4 * stride + i % 4 * 4;
                PredictSmall(p, at, stride, _smallModes[i], i % 4 == 3);
                if (!isEmpty)
                    AddBlock(i * 16, p, at, stride);
            }
        }

        private void PredictSmall(byte[] p, int at, int stride, int mode, bool isRightmost)
        {
            var above = at - stride;
            if (mode == Gradient)
            {
                for (var y = 0; y < 4; y++)
                    AddGradient(p, at + y * stride, above, 4);
                return;
            }
            int corner = p[above - 1];
            int a = p[above], b = p[above + 1], c = p[above + 2], d = p[above + 3];
            int e = isRightmost ? _corner[0] : p[above + 4], f = isRightmost ? _corner[1] : p[above + 5];
            int g = isRightmost ? _corner[2] : p[above + 6], h = isRightmost ? _corner[3] : p[above + 7];
            int i = p[at - 1], j = p[at + stride - 1], k = p[at + 2 * stride - 1], l = p[at + 3 * stride - 1];
            switch (mode)
            {
                case Dc:
                    var average = (byte)(a + b + c + d + i + j + k + l + 4 >> 3);
                    for (var y = 0; y < 4; y++)
                        SetLine(p, at + y * stride, average, average, average, average);
                    break;
                case Vertical:
                    for (var y = 0; y < 4; y++)
                        SetLine(p, at + y * stride, Mix(corner, a, b), Mix(a, b, c), Mix(b, c, d), Mix(c, d, e));
                    break;
                case Horizontal:
                    SetLine(p, at, Mix(corner, i, j), Mix(corner, i, j), Mix(corner, i, j), Mix(corner, i, j));
                    SetLine(p, at + stride, Mix(i, j, k), Mix(i, j, k), Mix(i, j, k), Mix(i, j, k));
                    SetLine(p, at + 2 * stride, Mix(j, k, l), Mix(j, k, l), Mix(j, k, l), Mix(j, k, l));
                    SetLine(p, at + 3 * stride, Mix(k, l, l), Mix(k, l, l), Mix(k, l, l), Mix(k, l, l));
                    break;
                case 4: // вниз и влево
                    SetLine(p, at, Mix(a, b, c), Mix(b, c, d), Mix(c, d, e), Mix(d, e, f));
                    SetLine(p, at + stride, Mix(b, c, d), Mix(c, d, e), Mix(d, e, f), Mix(e, f, g));
                    SetLine(p, at + 2 * stride, Mix(c, d, e), Mix(d, e, f), Mix(e, f, g), Mix(f, g, h));
                    SetLine(p, at + 3 * stride, Mix(d, e, f), Mix(e, f, g), Mix(f, g, h), Mix(g, h, h));
                    break;
                case 5: // вниз и вправо
                    SetLine(p, at, Mix(i, corner, a), Mix(corner, a, b), Mix(a, b, c), Mix(b, c, d));
                    SetLine(p, at + stride, Mix(j, i, corner), Mix(i, corner, a), Mix(corner, a, b), Mix(a, b, c));
                    SetLine(p, at + 2 * stride, Mix(k, j, i), Mix(j, i, corner), Mix(i, corner, a), Mix(corner, a, b));
                    SetLine(p, at + 3 * stride, Mix(l, k, j), Mix(k, j, i), Mix(j, i, corner), Mix(i, corner, a));
                    break;
                case 6: // круто вниз и вправо
                    SetLine(p, at, Mix(corner, a), Mix(a, b), Mix(b, c), Mix(c, d));
                    SetLine(p, at + stride, Mix(i, corner, a), Mix(corner, a, b), Mix(a, b, c), Mix(b, c, d));
                    SetLine(p, at + 2 * stride, Mix(j, i, corner), Mix(corner, a), Mix(a, b), Mix(b, c));
                    SetLine(p, at + 3 * stride, Mix(k, j, i), Mix(i, corner, a), Mix(corner, a, b), Mix(a, b, c));
                    break;
                case 7: // круто вниз и влево
                    SetLine(p, at, Mix(a, b), Mix(b, c), Mix(c, d), Mix(d, e));
                    SetLine(p, at + stride, Mix(a, b, c), Mix(b, c, d), Mix(c, d, e), Mix(d, e, f));
                    SetLine(p, at + 2 * stride, Mix(b, c), Mix(c, d), Mix(d, e), Mix(e, f, g));
                    SetLine(p, at + 3 * stride, Mix(b, c, d), Mix(c, d, e), Mix(d, e, f), Mix(f, g, h));
                    break;
                case 8: // полого вниз и вправо
                    SetLine(p, at, Mix(i, corner), Mix(i, corner, a), Mix(corner, a, b), Mix(a, b, c));
                    SetLine(p, at + stride, Mix(j, i), Mix(j, i, corner), Mix(i, corner), Mix(i, corner, a));
                    SetLine(p, at + 2 * stride, Mix(k, j), Mix(k, j, i), Mix(j, i), Mix(j, i, corner));
                    SetLine(p, at + 3 * stride, Mix(l, k), Mix(l, k, j), Mix(k, j), Mix(k, j, i));
                    break;
                default: // полого вверх и вправо
                    SetLine(p, at, Mix(i, j), Mix(i, j, k), Mix(j, k), Mix(j, k, l));
                    SetLine(p, at + stride, Mix(j, k), Mix(j, k, l), Mix(k, l), Mix(k, l, l));
                    SetLine(p, at + 2 * stride, Mix(k, l), Mix(k, l, l), (byte)l, (byte)l);
                    SetLine(p, at + 3 * stride, (byte)l, (byte)l, (byte)l, (byte)l);
                    break;
            }
        }

        private static byte Mix(int a, int b)
        {
            return (byte)(a + b + 1 >> 1);
        }

        private static byte Mix(int a, int b, int c)
        {
            return (byte)(a + 2 * b + c + 2 >> 2);
        }

        private static void SetLine(byte[] p, int at, byte a, byte b, byte c, byte d)
        {
            p[at] = a;
            p[at + 1] = b;
            p[at + 2] = c;
            p[at + 3] = d;
        }

        #endregion

        #region Сглаживание

        private void Smooth(int column, int row)
        {
            int level = _levels[row * _columns + column];
            if (level == 0)
                return;
            var inner = level;
            if (_sharpness > 0)
                inner = Math.Min(inner >> (_sharpness > 4 ? 2 : 1), 9 - _sharpness);
            inner = Math.Max(1, inner);
            var limit = 2 * level + inner;
            var sharp = level >= 40 ? 2 : level >= 15 ? 1 : 0;
            var hasInner = _hasInner[row * _columns + column];

            SmoothPlane(_y, column, row, 16, limit, inner, sharp, hasInner);
            if (_isSimpleFilter)
                return;
            SmoothPlane(_u, column, row, 8, limit, inner, sharp, hasInner);
            SmoothPlane(_v, column, row, 8, limit, inner, sharp, hasInner);
        }

        private void SmoothPlane(Plane plane, int column, int row, int size, int limit, int inner, int sharp, bool hasInner)
        {
            var p = plane.Pixels;
            var stride = plane.Stride;
            var at = plane.At(column * size, row * size);
            if (column > 0)
                SmoothEdge(p, at, 1, stride, size, limit + 4, inner, sharp, true);
            if (hasInner)
                for (var i = 4; i < size; i += 4)
                    SmoothEdge(p, at + i, 1, stride, size, limit, inner, sharp, false);
            if (row > 0)
                SmoothEdge(p, at, stride, 1, size, limit + 4, inner, sharp, true);
            if (hasInner)
                for (var i = 4; i < size; i += 4)
                    SmoothEdge(p, at + i * stride, stride, 1, size, limit, inner, sharp, false);
        }

        /// <param name="across">Шаг поперёк границы.</param>
        /// <param name="along">Шаг вдоль неё.</param>
        private void SmoothEdge(byte[] p, int at, int across, int along, int length, int limit, int inner, int sharp, bool isOuter)
        {
            limit = 2 * limit + 1;
            for (var n = 0; n < length; n++, at += along)
            {
                int p1 = p[at - 2 * across], p0 = p[at - across], q0 = p[at], q1 = p[at + across];
                if (4 * Math.Abs(p0 - q0) + Math.Abs(p1 - q1) > limit)
                    continue;
                if (_isSimpleFilter)
                {
                    SmoothTwo(p, at, across, p1, p0, q0, q1);
                    continue;
                }
                int p3 = p[at - 4 * across], p2 = p[at - 3 * across], q2 = p[at + 2 * across], q3 = p[at + 3 * across];
                if (Math.Abs(p3 - p2) > inner || Math.Abs(p2 - p1) > inner || Math.Abs(p1 - p0) > inner
                    || Math.Abs(q3 - q2) > inner || Math.Abs(q2 - q1) > inner || Math.Abs(q1 - q0) > inner)
                    continue;
                if (Math.Abs(p1 - p0) > sharp || Math.Abs(q1 - q0) > sharp)
                {
                    SmoothTwo(p, at, across, p1, p0, q0, q1);
                }
                else if (isOuter)
                {
                    var a = ToSigned(3 * (q0 - p0) + ToSigned(p1 - q1));
                    int a1 = 27 * a + 63 >> 7, a2 = 18 * a + 63 >> 7, a3 = 9 * a + 63 >> 7;
                    p[at - 3 * across] = Clip(p2 + a3);
                    p[at - 2 * across] = Clip(p1 + a2);
                    p[at - across] = Clip(p0 + a1);
                    p[at] = Clip(q0 - a1);
                    p[at + across] = Clip(q1 - a2);
                    p[at + 2 * across] = Clip(q2 - a3);
                }
                else
                {
                    var a = 3 * (q0 - p0);
                    int a1 = ToSmall(a + 4 >> 3), a2 = ToSmall(a + 3 >> 3), a3 = a1 + 1 >> 1;
                    p[at - 2 * across] = Clip(p1 + a3);
                    p[at - across] = Clip(p0 + a2);
                    p[at] = Clip(q0 - a1);
                    p[at + across] = Clip(q1 - a3);
                }
            }
        }

        private static void SmoothTwo(byte[] p, int at, int across, int p1, int p0, int q0, int q1)
        {
            var a = 3 * (q0 - p0) + ToSigned(p1 - q1);
            p[at - across] = Clip(p0 + ToSmall(a + 3 >> 3));
            p[at] = Clip(q0 - ToSmall(a + 4 >> 3));
        }

        private static int ToSigned(int value)
        {
            return value < -128 ? -128 : value > 127 ? 127 : value;
        }

        private static int ToSmall(int value)
        {
            return value < -16 ? -16 : value > 15 ? 15 : value;
        }

        #endregion

        #region Цвет

        /// <summary>Переводит кадр в BGRA. Прозрачность не трогает.</summary>
        public void WriteColors(byte[] target)
        {
            // Цвет хранится вдвое реже яркости; между его точками он меняется плавно.
            for (var y = 0; y < Height; y++)
            {
                _cancellation.ThrowIfCancellationRequested();
                var near = y / 2;
                var far = Math.Max(0, Math.Min((Height + 1) / 2 - 1, y % 2 == 0 ? near - 1 : near + 1));
                var luma = _y.At(0, y);
                int uNear = _u.At(0, near), uFar = _u.At(0, far), vNear = _v.At(0, near), vFar = _v.At(0, far);
                for (var x = 0; x < Width; x++)
                {
                    var c = x / 2;
                    var side = Math.Max(0, Math.Min((Width + 1) / 2 - 1, x % 2 == 0 ? c - 1 : c + 1));
                    WriteColor(target, (y * Width + x) * 4, _y.Pixels[luma + x],
                        Blend(_u.Pixels, uNear, uFar, c, side), Blend(_v.Pixels, vNear, vFar, c, side));
                }
            }
        }

        // Веса 9:3:3:1. Округление в два шага — как в libwebp, чтобы результат совпадал с ней точно.
        private static int Blend(byte[] p, int near, int far, int c, int side)
        {
            int own = p[near + c], beside = p[near + side], across = p[far + c], diagonal = p[far + side];
            if (c == side)
                return 3 * own + across + 2 >> 2;
            var sum = own + beside + across + diagonal + 8;
            return (sum + 2 * (beside + across) >> 3) + own >> 1;
        }

        private static void WriteColor(byte[] target, int at, int y, int u, int v)
        {
            var luma = y * 19077 >> 8;
            target[at] = ToByte(luma + (u * 33050 >> 8) - 17685);
            target[at + 1] = ToByte(luma - (u * 6419 >> 8) - (v * 13320 >> 8) + 8708);
            target[at + 2] = ToByte(luma + (v * 26149 >> 8) - 14234);
        }

        private static byte ToByte(int value)
        {
            return (byte)(value < 0 ? 0 : value >= 256 << 6 ? 255 : value >> 6);
        }

        #endregion

        /// <summary>Одна составляющая картинки с полем слева и сверху: с него начинается предсказание.</summary>
        private sealed class Plane
        {
            public readonly byte[] Pixels;
            public readonly int Stride;

            public Plane(int width, int height)
            {
                Stride = width + 1 + 4;
                Pixels = new byte[Stride * (height + 1)];
                for (var i = 0; i < Stride; i++)
                    Pixels[i] = Above;
                for (var y = 1; y <= height; y++)
                    Pixels[y * Stride] = Left;
            }

            public int At(int x, int y)
            {
                return (y + 1) * Stride + x + 1;
            }
        }
    }
}
