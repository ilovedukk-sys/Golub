using System;

namespace Golub.Calls
{
    /// <summary>
    /// Меняет частоту звука, идущего кусками: звуковая плата телефона работает на своей частоте, кодек — на своей.
    /// При понижении усредняет, иначе высокие частоты превратились бы в свист.
    /// </summary>
    public sealed class Resampler
    {
        private readonly double _step;
        private double _position; // место следующего отсчёта относительно начала куска; −1 — последний отсчёт прошлого
        private short _last;
        private double _sum;
        private double _weight;

        public Resampler(int from, int to)
        {
            _step = (double)from / to;
        }

        public short[] Convert(short[] samples, int count)
        {
            return _step > 1 ? Lower(samples, count) : Raise(samples, count);
        }

        private short[] Raise(short[] samples, int count)
        {
            var result = new short[(int)Math.Max(0, Math.Ceiling((count - 1 - _position) / _step + 1e-9))];
            var length = 0;
            for (; length < result.Length && _position < count - 1 + 1e-9; length++, _position += _step)
            {
                var index = (int)Math.Floor(_position);
                double left = index < 0 ? _last : samples[index], right = index + 1 < count ? samples[index + 1] : left;
                result[length] = (short)(left + (right - left) * (_position - index));
            }
            if (count > 0)
                _last = samples[count - 1];
            _position -= count;
            return length == result.Length ? result : Cut(result, length);
        }

        // Каждый новый отсчёт — среднее за свой промежуток времени.
        private short[] Lower(short[] samples, int count)
        {
            var result = new short[(int)(count / _step) + 2];
            var length = 0;
            for (var i = 0; i < count; i++)
            {
                var part = Math.Min(1, _step - _weight);
                _sum += samples[i] * part;
                _weight += part;
                if (_weight < _step - 1e-9)
                    continue;
                result[length++] = (short)(_sum / _step);
                _weight = 1 - part;
                _sum = samples[i] * _weight;
            }
            return Cut(result, length);
        }

        private static short[] Cut(short[] samples, int length)
        {
            var result = new short[length];
            Array.Copy(samples, result, length);
            return result;
        }
    }
}
