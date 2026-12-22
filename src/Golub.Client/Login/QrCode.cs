using System;
using System.Text;

namespace Golub.Client
{
    /// <summary>
    /// QR-код для входа (ISO/IEC 18004): байтовый режим, уровень коррекции M, версии 1–10, то есть до 213 байт.
    /// Ссылка для входа занимает меньше половины. Вокруг кода при показе нужны поля в 4 модуля.
    /// </summary>
    public sealed class QrCode
    {
        private const int MaxVersion = 10;

        // Для уровня M, по версиям: сколько байт коррекции в блоке и сколько блоков.
        private static readonly int[] CorrectionLength = { 0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };
        private static readonly int[] BlockCount = { 0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5 };

        private readonly bool[,] _isDark;
        private readonly bool[,] _isService; // узоры и служебные сведения: данные и маска их не касаются

        private QrCode(int version)
        {
            Size = 17 + 4 * version;
            _isDark = new bool[Size, Size];
            _isService = new bool[Size, Size];
        }

        /// <summary>Сторона квадрата в модулях, без полей.</summary>
        public int Size { get; }

        /// <summary>Тёмный ли модуль в столбце x и строке y.</summary>
        public bool this[int x, int y]
        {
            get { return _isDark[x, y]; }
        }

        public static QrCode Create(string text)
        {
            QrCode best = null;
            var bestPenalty = int.MaxValue;
            for (var mask = 0; mask < 8; mask++)
            {
                var code = Create(text, mask);
                var penalty = code.Penalty();
                if (penalty >= bestPenalty)
                    continue;
                best = code;
                bestPenalty = penalty;
            }
            return best;
        }

        internal static QrCode Create(string text, int mask)
        {
            var data = Encoding.UTF8.GetBytes(text);
            var version = 1;
            while (HeaderBits(version) + data.Length * 8 > DataLength(version) * 8)
                if (++version > MaxVersion)
                    throw new ArgumentException("Для QR-кода текст слишком длинный", nameof(text));

            var code = new QrCode(version);
            code.DrawPatterns(version);
            code.DrawFormat(mask);
            code.DrawData(AddCorrection(Encode(data, version), version), mask);
            return code;
        }

        #region Данные

        private static int HeaderBits(int version)
        {
            return 4 + (version < 10 ? 8 : 16);
        }

        // Сколько всего байт помещается в свободные от узоров модули.
        private static int TotalLength(int version)
        {
            var modules = (16 * version + 128) * version + 64;
            if (version >= 2)
            {
                var alignments = version / 7 + 2;
                modules -= (25 * alignments - 10) * alignments - 55;
                if (version >= 7)
                    modules -= 36;
            }
            return modules / 8;
        }

        private static int DataLength(int version)
        {
            return TotalLength(version) - CorrectionLength[version] * BlockCount[version];
        }

        private static byte[] Encode(byte[] data, int version)
        {
            var result = new byte[DataLength(version)];
            var position = 0;
            Append(result, ref position, 4, 4); // байтовый режим
            Append(result, ref position, data.Length, HeaderBits(version) - 4);
            foreach (var item in data)
                Append(result, ref position, item, 8);
            // Признак конца — четыре нуля или сколько поместится; остаток заполняют чередующиеся байты.
            var used = (Math.Min(position + 4, result.Length * 8) + 7) / 8;
            for (var i = used; i < result.Length; i++)
                result[i] = (byte)((i - used) % 2 == 0 ? 0xec : 0x11);
            return result;
        }

        private static void Append(byte[] target, ref int position, int value, int bits)
        {
            for (var i = bits - 1; i >= 0; i--, position++)
                target[position / 8] |= (byte)((value >> i & 1) << 7 - position % 8);
        }

        // Данные делятся на блоки, у каждого своя коррекция; в код байты блоков идут вперемежку.
        private static byte[] AddCorrection(byte[] data, int version)
        {
            var count = BlockCount[version];
            var correctionLength = CorrectionLength[version];
            var shortLength = data.Length / count;
            var shortCount = count - data.Length % count;
            var generator = Generator(correctionLength);

            var result = new byte[TotalLength(version)];
            var start = 0;
            for (var block = 0; block < count; block++)
            {
                var length = shortLength + (block < shortCount ? 0 : 1);
                for (var i = 0; i < length; i++)
                    result[i < shortLength ? i * count + block : shortLength * count + block - shortCount] = data[start + i];
                var correction = Remainder(data, start, length, generator);
                for (var i = 0; i < correctionLength; i++)
                    result[data.Length + i * count + block] = correction[i];
                start += length;
            }
            return result;
        }

        #endregion

        #region Код Рида — Соломона над полем из 256 элементов

        private static byte Multiply(byte a, byte b)
        {
            var result = 0;
            for (var i = 7; i >= 0; i--)
            {
                result = result << 1 ^ (result >> 7) * 0x11d;
                result ^= (b >> i & 1) * a;
            }
            return (byte)result;
        }

        // Коэффициенты многочлена (x - 1)(x - 2)(x - 4)… без старшего, который равен единице.
        private static byte[] Generator(int degree)
        {
            var result = new byte[degree];
            result[degree - 1] = 1;
            byte root = 1;
            for (var i = 0; i < degree; i++)
            {
                for (var j = 0; j < degree; j++)
                    result[j] = (byte)(Multiply(result[j], root) ^ (j + 1 < degree ? result[j + 1] : 0));
                root = Multiply(root, 2);
            }
            return result;
        }

        private static byte[] Remainder(byte[] data, int start, int length, byte[] generator)
        {
            var result = new byte[generator.Length];
            for (var i = 0; i < length; i++)
            {
                var factor = (byte)(data[start + i] ^ result[0]);
                Array.Copy(result, 1, result, 0, result.Length - 1);
                result[result.Length - 1] = 0;
                for (var j = 0; j < result.Length; j++)
                    result[j] ^= Multiply(generator[j], factor);
            }
            return result;
        }

        #endregion

        #region Рисование

        private void Set(int x, int y, bool isDark)
        {
            _isDark[x, y] = isDark;
            _isService[x, y] = true;
        }

        private void DrawPatterns(int version)
        {
            for (var i = 0; i < Size; i++)
            {
                Set(6, i, i % 2 == 0);
                Set(i, 6, i % 2 == 0);
            }
            DrawFinder(3, 3);
            DrawFinder(Size - 4, 3);
            DrawFinder(3, Size - 4);

            var positions = AlignmentPositions(version);
            var last = positions.Length - 1;
            for (var i = 0; i <= last; i++)
                for (var j = 0; j <= last; j++)
                    if (!(i == 0 && j == 0 || i == 0 && j == last || i == last && j == 0)) // там большие квадраты
                        DrawAlignment(positions[i], positions[j]);

            if (version >= 7)
                DrawVersion(version);
        }

        private void DrawFinder(int centerX, int centerY)
        {
            for (var dy = -4; dy <= 4; dy++)
                for (var dx = -4; dx <= 4; dx++)
                {
                    var x = centerX + dx;
                    var y = centerY + dy;
                    var distance = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    if (x >= 0 && x < Size && y >= 0 && y < Size)
                        Set(x, y, distance != 2 && distance != 4);
                }
        }

        private void DrawAlignment(int centerX, int centerY)
        {
            for (var dy = -2; dy <= 2; dy++)
                for (var dx = -2; dx <= 2; dx++)
                    Set(centerX + dx, centerY + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
        }

        private int[] AlignmentPositions(int version)
        {
            if (version == 1)
                return new int[0];
            var last = Size - 7;
            return version < 7 ? new[] { 6, last } : new[] { 6, (6 + last) / 2, last };
        }

        private void DrawVersion(int version)
        {
            var bits = version << 12 | Check(version, 12, 0x1f25);
            for (var i = 0; i < 18; i++)
            {
                var isDark = (bits >> i & 1) != 0;
                Set(Size - 11 + i % 3, i / 3, isDark);
                Set(i / 3, Size - 11 + i % 3, isDark);
            }
        }

        private void DrawFormat(int mask)
        {
            // Уровень M обозначается нулём, поэтому сведения состоят только из номера маски.
            var bits = (mask << 10 | Check(mask, 10, 0x537)) ^ 0x5412;
            for (var i = 0; i < 15; i++)
            {
                var isDark = (bits >> i & 1) != 0;
                // Первая копия огибает левый верхний квадрат, вторая разделена между двумя другими.
                if (i < 8)
                {
                    Set(8, i < 6 ? i : i + 1, isDark);
                    Set(Size - 1 - i, 8, isDark);
                }
                else
                {
                    Set(i == 8 ? 7 : 14 - i, 8, isDark);
                    Set(8, Size - 15 + i, isDark);
                }
            }
            Set(8, Size - 8, true);
        }

        private static int Check(int value, int bits, int polynomial)
        {
            var remainder = value;
            for (var i = 0; i < bits; i++)
                remainder = remainder << 1 ^ (remainder >> bits - 1) * polynomial;
            return remainder;
        }

        // Данные идут змейкой по парам столбцов, справа налево.
        private void DrawData(byte[] data, int mask)
        {
            var bit = 0;
            for (var right = Size - 1; right >= 1; right -= 2)
            {
                if (right == 6)
                    right = 5;
                for (var step = 0; step < Size; step++)
                    for (var x = right; x > right - 2; x--)
                    {
                        var isUpward = (right + 1 & 2) == 0;
                        var y = isUpward ? Size - 1 - step : step;
                        if (_isService[x, y])
                            continue;
                        var isDark = bit < data.Length * 8 && (data[bit / 8] >> 7 - bit % 8 & 1) != 0;
                        _isDark[x, y] = isDark ^ IsMasked(mask, x, y);
                        bit++;
                    }
            }
        }

        private static bool IsMasked(int mask, int x, int y)
        {
            switch (mask)
            {
                case 0: return (x + y) % 2 == 0;
                case 1: return y % 2 == 0;
                case 2: return x % 3 == 0;
                case 3: return (x + y) % 3 == 0;
                case 4: return (x / 3 + y / 2) % 2 == 0;
                case 5: return x * y % 2 + x * y % 3 == 0;
                case 6: return (x * y % 2 + x * y % 3) % 2 == 0;
                default: return ((x + y) % 2 + x * y % 3) % 2 == 0;
            }
        }

        #endregion

        #region Выбор маски: чем меньше сплошных пятен и ложных квадратов, тем легче распознать код

        private int Penalty()
        {
            var result = 0;
            var dark = 0;
            for (var i = 0; i < Size; i++)
            {
                result += LinePenalty(i, true) + LinePenalty(i, false);
                for (var j = 0; j < Size; j++)
                {
                    if (_isDark[i, j])
                        dark++;
                    if (i > 0 && j > 0 && _isDark[i, j] == _isDark[i - 1, j] && _isDark[i, j] == _isDark[i, j - 1] && _isDark[i, j] == _isDark[i - 1, j - 1])
                        result += 3;
                }
            }
            // Десять очков за каждые полные 5 % отклонения от половины.
            return result + Math.Abs(dark * 20 - Size * Size * 10) / (Size * Size) * 10;
        }

        private int LinePenalty(int line, bool isRow)
        {
            var result = 0;
            var run = 0;
            var last = 0; // последние 11 модулей
            for (var i = 0; i < Size; i++)
            {
                var isDark = isRow ? _isDark[i, line] : _isDark[line, i];
                run = i > 0 && isDark == ((last & 1) != 0) ? run + 1 : 1;
                if (run == 5)
                    result += 3;
                else if (run > 5)
                    result++;
                last = (last << 1 | (isDark ? 1 : 0)) & 0x7ff;
                if (i >= 10 && (last == 0x5d0 || last == 0x05d)) // похоже на большой квадрат
                    result += 40;
            }
            return result;
        }

        #endregion
    }
}
