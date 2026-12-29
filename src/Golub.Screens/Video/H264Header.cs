using System;
using System.Collections.Generic;
using System.Linq;

namespace Golub.Screens
{
    /// <summary>
    /// Заголовок видео H.264 (sequence parameter set): раздел 7.3.2.1.1 стандарта ITU-T H.264. В нём записано, какие края кадра не
    /// показывать. Всё остальное переписывается без изменений.
    /// </summary>
    internal sealed class H264Header
    {
        /// <summary>Вид блока данных — такой заголовок.</summary>
        public const int Kind = 7;

        /// <summary>Вид блока, который ничего не значит.</summary>
        public const byte Filler = 12;

        // Только у этих профилей есть сведения о цвете и таблицы квантования.
        private static readonly int[] HighProfiles = { 100, 110, 122, 244, 44, 83, 86, 118, 128, 138, 139, 134, 135 };

        private readonly byte[] _bits;
        private readonly List<bool> _result = new List<bool>();
        private int _place;

        private H264Header(byte[] bytes)
        {
            _bits = bytes;
        }

        public byte[] Content { get; private set; }

        /// <summary>Сторона квадрата.</summary>
        public int Side { get; private set; }

        /// <summary>Оставляет от кадра квадрат посередине.</summary>
        public static H264Header Crop(byte[] header)
        {
            if (header.Length < 5 || (header[0] & 0x1F) != Kind)
                throw new FormatException("Непонятный заголовок видео");
            var result = new H264Header(Unescape(header));
            result.Rewrite();
            return result;
        }

        private void Rewrite()
        {
            Copy(8);
            var profile = Copy(8);
            Copy(16);
            CopyNumber();
            if (HighProfiles.Contains(profile))
            {
                if (CopyNumber() != 1)
                    throw new FormatException("Непривычный формат цвета в видео");
                CopyNumber();
                CopyNumber();
                Copy(1);
                if (Copy(1) == 1)
                    for (var i = 0; i < 8; i++)
                        if (Copy(1) == 1)
                            CopyScaling(i < 6 ? 16 : 64);
            }
            CopyNumber();
            var order = CopyNumber();
            if (order == 0)
            {
                CopyNumber();
            }
            else if (order == 1)
            {
                Copy(1);
                CopyNumber();
                CopyNumber();
                for (var i = CopyNumber(); i > 0; i--)
                    CopyNumber();
            }
            CopyNumber();
            Copy(1);
            var width = (CopyNumber() + 1) * 16;
            var units = CopyNumber() + 1;
            var isWhole = Copy(1) == 1; // кадры целиком, а не чередующимися строками
            var height = units * 16 * (isWhole ? 1 : 2);
            if (!isWhole)
                Copy(1);
            Copy(1);

            // Края считаются парами точек: у цвета разрешение вдвое меньше.
            var stepY = isWhole ? 2 : 4;
            int left = 0, right = 0, top = 0, bottom = 0;
            if (Read(1) == 1)
            {
                left = ReadNumber();
                right = ReadNumber();
                top = ReadNumber();
                bottom = ReadNumber();
            }
            width -= 2 * (left + right);
            height -= stepY * (top + bottom);
            Side = Math.Min(width, height) / 4 * 4;
            if (Side <= 0 || (height - Side) % stepY != 0)
                throw new FormatException("Непонятный размер видео");
            Trim(ref left, ref right, (width - Side) / 2);
            Trim(ref top, ref bottom, (height - Side) / stepY);
            var isCropped = left + right + top + bottom > 0;
            Write(isCropped ? 1 : 0, 1);
            if (isCropped)
                foreach (var edge in new[] { left, right, top, bottom })
                    WriteNumber(edge);

            // Остальное — как было, до последней единицы: она отмечает конец.
            var end = _bits.Length * 8;
            while (end > _place && !BitAt(end - 1))
                end--;
            while (_place < end)
                Copy(1);
            while (_result.Count % 8 != 0)
                _result.Add(false);
            var bytes = new byte[_result.Count / 8];
            for (var i = 0; i < _result.Count; i++)
                if (_result[i])
                    bytes[i / 8] |= (byte)(0x80 >> i % 8);
            Content = Escape(bytes);
        }

        private static void Trim(ref int before, ref int after, int extra)
        {
            before += extra / 2;
            after += extra - extra / 2;
        }

        private void CopyScaling(int count)
        {
            int last = 8, next = 8;
            for (var i = 0; i < count && next != 0; i++)
            {
                var number = CopyNumber();
                next = (last + (number % 2 == 0 ? -number / 2 : (number + 1) / 2) + 256) % 256;
                last = next == 0 ? last : next;
            }
        }

        #region Биты

        private bool BitAt(int place)
        {
            return (_bits[place / 8] & 0x80 >> place % 8) != 0;
        }

        private int Read(int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++)
                value = value << 1 | (BitAt(_place++) ? 1 : 0);
            return value;
        }

        /// <summary>Число переменной длины: сначала столько нулей, сколько в нём цифр после первой.</summary>
        private int ReadNumber()
        {
            var zeros = 0;
            while (Read(1) == 0)
                if (++zeros > 30)
                    throw new FormatException("Непонятный заголовок видео");
            return (1 << zeros) - 1 + Read(zeros);
        }

        private int Copy(int count)
        {
            var value = Read(count);
            Write(value, count);
            return value;
        }

        private int CopyNumber()
        {
            var value = ReadNumber();
            WriteNumber(value);
            return value;
        }

        private void Write(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
                _result.Add((value >> i & 1) == 1);
        }

        private void WriteNumber(int value)
        {
            var digits = 0;
            while (value + 1 >> digits + 1 != 0)
                digits++;
            Write(0, digits);
            Write(value + 1, digits + 1);
        }

        // Два нулевых байта подряд отмечают начало следующего блока, поэтому внутри блока после них вставляют тройку.
        private static byte[] Unescape(byte[] bytes)
        {
            var result = new List<byte>();
            for (var i = 0; i < bytes.Length; i++)
                if (bytes[i] != 3 || i < 2 || bytes[i - 1] != 0 || bytes[i - 2] != 0)
                    result.Add(bytes[i]);
            return result.ToArray();
        }

        private static byte[] Escape(byte[] bytes)
        {
            var result = new List<byte>();
            var zeros = 0;
            foreach (var value in bytes)
            {
                if (zeros >= 2 && value <= 3)
                {
                    result.Add(3);
                    zeros = 0;
                }
                result.Add(value);
                zeros = value == 0 ? zeros + 1 : 0;
            }
            return result.ToArray();
        }

        #endregion
    }
}
