using System;
using System.Text;

namespace Golub.TL
{
    /// <summary>Пишет значения в двоичном формате TL. Порядок байтов — little-endian.</summary>
    public sealed class TLWriter
    {
        internal const uint VectorId = 0x1cb5c415;
        internal const uint BoolTrueId = 0x997275b5;
        internal const uint BoolFalseId = 0xbc799737;

        private byte[] _buffer;
        private int _length;

        public TLWriter(int capacity = 256)
        {
            _buffer = new byte[Math.Max(capacity, 16)];
        }

        public int Length
        {
            get { return _length; }
        }

        public byte[] ToArray()
        {
            var result = new byte[_length];
            Buffer.BlockCopy(_buffer, 0, result, 0, _length);
            return result;
        }

        public void WriteInt32(int value)
        {
            Reserve(4);
            _buffer[_length++] = (byte)value;
            _buffer[_length++] = (byte)(value >> 8);
            _buffer[_length++] = (byte)(value >> 16);
            _buffer[_length++] = (byte)(value >> 24);
        }

        public void WriteUInt32(uint value)
        {
            WriteInt32(unchecked((int)value));
        }

        public void WriteInt64(long value)
        {
            WriteInt32(unchecked((int)value));
            WriteInt32(unchecked((int)(value >> 32)));
        }

        public void WriteDouble(double value)
        {
            WriteInt64(BitConverter.DoubleToInt64Bits(value));
        }

        public void WriteBool(bool value)
        {
            WriteUInt32(value ? BoolTrueId : BoolFalseId);
        }

        // Варианты для необязательных полей: у нескольких полей может быть общий бит флага,
        // и тогда заполнять их нужно вместе.
        public void WriteInt32(int? value, string field)
        {
            WriteInt32(Required(value, field));
        }

        public void WriteInt64(long? value, string field)
        {
            WriteInt64(Required(value, field));
        }

        public void WriteDouble(double? value, string field)
        {
            WriteDouble(Required(value, field));
        }

        public void WriteBool(bool? value, string field)
        {
            WriteBool(Required(value, field));
        }

        public void WriteString(string value, string field)
        {
            Require(value, field);
            WriteBytes(Encoding.UTF8.GetBytes(value), field);
        }

        public void WriteBytes(byte[] value, string field)
        {
            Require(value, field);
            var n = value.Length;
            if (n >= 1 << 24)
                throw new TLException("Слишком длинное значение поля " + field);

            int written;
            if (n < 254)
            {
                Reserve(n + 4);
                _buffer[_length++] = (byte)n;
                written = n + 1;
            }
            else
            {
                Reserve(n + 7);
                _buffer[_length++] = 254;
                _buffer[_length++] = (byte)n;
                _buffer[_length++] = (byte)(n >> 8);
                _buffer[_length++] = (byte)(n >> 16);
                written = n;
            }

            Buffer.BlockCopy(value, 0, _buffer, _length, n);
            _length += n;
            for (; written % 4 != 0; written++)
                _buffer[_length++] = 0;
        }

        /// <summary>Пишет int128 или int256: ровно <paramref name="size"/> байт без длины.</summary>
        public void WriteFixed(byte[] value, int size, string field)
        {
            Require(value, field);
            if (value.Length != size)
                throw new TLException("Поле " + field + " должно занимать " + size + " байт");
            WriteRaw(value, 0, size);
        }

        public void WriteRaw(byte[] value, int offset, int count)
        {
            Reserve(count);
            Buffer.BlockCopy(value, offset, _buffer, _length, count);
            _length += count;
        }

        public void WriteObject(TLObject value, string field)
        {
            Require(value, field);
            value.Write(this);
        }

        public void WriteVector(int[] items, string field)
        {
            WriteVectorHeader(items, field);
            foreach (var item in items)
                WriteInt32(item);
        }

        public void WriteVector(long[] items, string field)
        {
            WriteVectorHeader(items, field);
            foreach (var item in items)
                WriteInt64(item);
        }

        public void WriteVector(string[] items, string field)
        {
            WriteVectorHeader(items, field);
            foreach (var item in items)
                WriteString(item, field);
        }

        public void WriteVector(byte[][] items, string field)
        {
            WriteVectorHeader(items, field);
            foreach (var item in items)
                WriteBytes(item, field);
        }

        public void WriteVector(TLObject[] items, string field)
        {
            WriteVectorHeader(items, field);
            foreach (var item in items)
                WriteObject(item, field);
        }

        /// <summary>Вектор без идентификатора, элементы которого тоже записаны без идентификаторов.</summary>
        public void WriteBareVector(TLObject[] items, string field)
        {
            Require(items, field);
            WriteInt32(items.Length);
            foreach (var item in items)
            {
                Require(item, field);
                item.WriteBody(this);
            }
        }

        private void WriteVectorHeader(Array items, string field)
        {
            Require(items, field);
            WriteUInt32(VectorId);
            WriteInt32(items.Length);
        }

        private static void Require(object value, string field)
        {
            if (value == null)
                throw new TLException("Не заполнено обязательное поле " + field);
        }

        private static T Required<T>(T? value, string field) where T : struct
        {
            if (!value.HasValue)
                throw new TLException("Не заполнено обязательное поле " + field);
            return value.Value;
        }

        private void Reserve(int count)
        {
            var needed = _length + count;
            if (needed <= _buffer.Length)
                return;
            var grown = new byte[Math.Max(needed, _buffer.Length * 2)];
            Buffer.BlockCopy(_buffer, 0, grown, 0, _length);
            _buffer = grown;
        }
    }
}
