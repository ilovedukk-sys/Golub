using System;

namespace Golub.Media
{
    /// <summary>Арифметический декодер VP8: RFC 6386, раздел 7. За концом данных читаются нули.</summary>
    internal sealed class BoolReader
    {
        private static readonly byte[] Shifts = CreateShifts();

        private readonly byte[] _data;
        private readonly int _end;
        private int _position;
        private int _value;
        private int _range = 255;

        // Сколько бит прочитано сверх восьми, которые участвуют в сравнении.
        private int _spare = -8;

        public BoolReader(byte[] data, int start, int length)
        {
            _data = data;
            _position = start;
            _end = Math.Min(data.Length, start + length);
        }

        /// <summary>Данных не хватило: дальше читались нули. У целого файла так не бывает.</summary>
        public bool IsExhausted { get; private set; }

        /// <param name="probability">Вероятность нуля, из 256.</param>
        public bool Read(int probability)
        {
            while (_spare < 0)
            {
                _value <<= 8;
                if (_position < _end)
                    _value |= _data[_position++];
                else
                    IsExhausted = true;
                _spare += 8;
            }
            var split = 1 + ((_range - 1) * probability >> 8);
            var limit = split << _spare;
            var bit = _value >= limit;
            if (bit)
            {
                _value -= limit;
                _range -= split;
            }
            else
            {
                _range = split;
            }
            var shift = Shifts[_range];
            _range <<= shift;
            _spare -= shift;
            return bit;
        }

        public bool ReadFlag()
        {
            return Read(128);
        }

        public int ReadNumber(int bits)
        {
            var value = 0;
            while (bits-- > 0)
                value = value << 1 | (Read(128) ? 1 : 0);
            return value;
        }

        /// <summary>Число, а за ним знак.</summary>
        public int ReadSigned(int bits)
        {
            var value = ReadNumber(bits);
            return ReadFlag() ? -value : value;
        }

        /// <summary>Необязательное число со знаком: перед ним стоит признак, есть ли оно.</summary>
        public int ReadOptional(int bits)
        {
            return ReadFlag() ? ReadSigned(bits) : 0;
        }

        // На сколько сдвинуть, чтобы диапазон снова стал не меньше 128.
        private static byte[] CreateShifts()
        {
            var shifts = new byte[256];
            for (var range = 1; range < 128; range++)
                while (range << shifts[range] < 128)
                    shifts[range]++;
            return shifts;
        }
    }
}
