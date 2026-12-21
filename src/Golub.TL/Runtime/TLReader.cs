using System;
using System.Text;

namespace Golub.TL
{
    /// <summary>
    /// Читает значения в двоичном формате TL. Данные приходят из сети, поэтому каждая длина
    /// проверяется до выделения памяти, а любая ошибка формата — это <see cref="TLException"/>.
    /// </summary>
    public sealed class TLReader
    {
        // Стек фонового потока на телефоне невелик, а вложенность задаёт отправитель.
        private const int MaxDepth = 100;

        private readonly byte[] _buffer;
        private readonly int _end;
        private int _position;
        private int _depth;

        public TLReader(byte[] buffer) : this(buffer, 0, buffer.Length)
        {
        }

        public TLReader(byte[] buffer, int offset, int count)
        {
            if (buffer == null)
                throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || count < 0 || offset > buffer.Length - count)
                throw new ArgumentOutOfRangeException(nameof(count));
            _buffer = buffer;
            _position = offset;
            _end = offset + count;
        }

        public int Remaining
        {
            get { return _end - _position; }
        }

        public int ReadInt32()
        {
            Need(4);
            var p = _position;
            _position += 4;
            return _buffer[p] | _buffer[p + 1] << 8 | _buffer[p + 2] << 16 | _buffer[p + 3] << 24;
        }

        public uint ReadUInt32()
        {
            return unchecked((uint)ReadInt32());
        }

        /// <summary>Идентификатор следующего объекта; позиция не меняется.</summary>
        public uint PeekUInt32()
        {
            var id = ReadUInt32();
            _position -= 4;
            return id;
        }

        public long ReadInt64()
        {
            var low = ReadUInt32();
            return (long)ReadInt32() << 32 | low;
        }

        public double ReadDouble()
        {
            return BitConverter.Int64BitsToDouble(ReadInt64());
        }

        public bool ReadBool()
        {
            var id = ReadUInt32();
            if (id == TLWriter.BoolTrueId)
                return true;
            if (id == TLWriter.BoolFalseId)
                return false;
            throw Unexpected(id, "Bool");
        }

        public string ReadString()
        {
            int start, count;
            ReadSlice(out start, out count);
            return Encoding.UTF8.GetString(_buffer, start, count);
        }

        public byte[] ReadBytes()
        {
            int start, count;
            ReadSlice(out start, out count);
            return Copy(start, count);
        }

        /// <summary>Читает ровно <paramref name="count"/> байт: int128, int256 или сырые данные.</summary>
        public byte[] ReadFixed(int count)
        {
            Need(count);
            var start = _position;
            _position += count;
            return Copy(start, count);
        }

        public T[] ReadVector<T>(Func<TLReader, T> readItem)
        {
            var id = ReadUInt32();
            if (id != TLWriter.VectorId)
                throw Unexpected(id, "Vector");
            return ReadBareVector(readItem);
        }

        /// <summary>Читает вектор, перед которым нет идентификатора.</summary>
        public T[] ReadBareVector<T>(Func<TLReader, T> readItem)
        {
            var items = new T[ReadCount()];
            for (var i = 0; i < items.Length; i++)
                items[i] = readItem(this);
            return items;
        }

        public static int ReadInt32(TLReader r)
        {
            return r.ReadInt32();
        }

        public static long ReadInt64(TLReader r)
        {
            return r.ReadInt64();
        }

        public static string ReadString(TLReader r)
        {
            return r.ReadString();
        }

        public static byte[] ReadBytes(TLReader r)
        {
            return r.ReadBytes();
        }

        /// <summary>Вызывается при входе в каждый вложенный объект, в паре с <see cref="Leave"/>.</summary>
        public void Enter()
        {
            if (++_depth > MaxDepth)
                throw new TLException("Слишком глубокая вложенность объектов");
        }

        public void Leave()
        {
            _depth--;
        }

        /// <summary>Пропускает объект неподдерживаемого типа по таблице и возвращает его байты.</summary>
        public byte[] ReadOpaque(TLSkipTable table, int type)
        {
            var start = _position;
            table.Skip(this, type);
            return Copy(start, _position - start);
        }

        /// <summary>То же, но идентификатор конструктора уже прочитан.</summary>
        public byte[] ReadOpaqueAfterId(TLSkipTable table, int type)
        {
            _position -= 4;
            return ReadOpaque(table, type);
        }

        public TLException Unexpected(uint constructor, string expected)
        {
            return new TLException(string.Format(
                "Ожидался {0}, получен конструктор 0x{1:x8} (смещение {2})", expected, constructor, _position - 4));
        }

        /// <summary>Число элементов вектора. Любой элемент занимает хотя бы 4 байта.</summary>
        internal int ReadCount()
        {
            var count = ReadInt32();
            if (count < 0 || count > Remaining / 4)
                throw new TLException("Неверная длина вектора: " + count);
            return count;
        }

        internal void Skip(int count)
        {
            Need(count);
            _position += count;
        }

        internal void SkipBytes()
        {
            int start, count;
            ReadSlice(out start, out count);
        }

        private void ReadSlice(out int start, out int count)
        {
            var header = _position;
            Need(4);
            count = _buffer[_position++];
            if (count == 254)
            {
                count = _buffer[_position] | _buffer[_position + 1] << 8 | _buffer[_position + 2] << 16;
                _position += 3;
            }
            else if (count == 255)
            {
                throw new TLException("Строки длиннее 16 МБ не поддерживаются");
            }

            start = _position;
            Need(count);
            _position += count;
            Skip((4 - (_position - header) % 4) % 4);
        }

        private byte[] Copy(int start, int count)
        {
            var result = new byte[count];
            Buffer.BlockCopy(_buffer, start, result, 0, count);
            return result;
        }

        private void Need(int count)
        {
            if (count > _end - _position)
                throw new TLException(string.Format(
                    "Данные оборвались: нужно {0} байт, осталось {1}", count, _end - _position));
        }
    }
}
