using System;
using System.IO;
using System.Reflection;

namespace Golub.TL
{
    /// <summary>
    /// Сжатое описание схемы. В TL нет длин объектов: чтобы пропустить незнакомый объект,
    /// нужно знать его поля. Таблица хранит их в десятки раз компактнее, чем классы.
    /// Операции перечислены в <see cref="TLSkipCode"/>.
    /// </summary>
    public sealed class TLSkipTable
    {
        private const int MaxFlagFields = 8;

        private readonly uint[] _ids;
        private readonly ushort[] _types;
        private readonly int[] _offsets;
        private readonly byte[] _code;

        public TLSkipTable(byte[] data)
        {
            var r = new TLReader(data);
            var count = r.ReadInt32();
            _ids = new uint[count];
            _types = new ushort[count];
            _offsets = new int[count];
            for (var i = 0; i < count; i++)
            {
                _ids[i] = r.ReadUInt32();
                _types[i] = (ushort)r.ReadInt32();
                _offsets[i] = r.ReadInt32();
            }
            _code = r.ReadFixed(r.Remaining);
        }

        public static TLSkipTable Load(Type anchor, string resource)
        {
            using (var stream = anchor.GetTypeInfo().Assembly.GetManifestResourceStream(resource))
            {
                if (stream == null)
                    throw new InvalidOperationException("В сборке нет ресурса " + resource);
                var data = new MemoryStream();
                stream.CopyTo(data);
                return new TLSkipTable(data.ToArray());
            }
        }

        /// <summary>Пропускает объект типа <paramref name="type"/> вместе с идентификатором.</summary>
        internal void Skip(TLReader r, int type)
        {
            r.Enter();
            var id = r.ReadUInt32();
            var index = Array.BinarySearch(_ids, id);
            if (index < 0 || _types[index] != type)
                throw r.Unexpected(id, "объект типа № " + type);

            int[] flags = null;
            var flagFields = 0;
            var p = _offsets[index];
            while (_code[p] != TLSkipCode.End)
            {
                if (_code[p] == TLSkipCode.Flags)
                {
                    if (flags == null)
                        flags = new int[MaxFlagFields];
                    flags[flagFields++] = r.ReadInt32();
                    p++;
                }
                else if (_code[p] == TLSkipCode.If)
                {
                    var condition = _code[p + 1];
                    p += 2;
                    if ((flags[condition >> 5] & 1 << (condition & 31)) != 0)
                        SkipValue(r, p);
                    p += OperationLength(p);
                }
                else
                {
                    SkipValue(r, p);
                    p += OperationLength(p);
                }
            }
            r.Leave();
        }

        private void SkipValue(TLReader r, int p)
        {
            switch (_code[p])
            {
                case TLSkipCode.Words:
                    r.Skip(_code[p + 1] * 4);
                    break;
                case TLSkipCode.Bytes:
                    r.SkipBytes();
                    break;
                case TLSkipCode.Bool:
                    r.ReadBool();
                    break;
                case TLSkipCode.Object:
                    Skip(r, _code[p + 1] | _code[p + 2] << 8);
                    break;
                case TLSkipCode.Vector:
                    var id = r.ReadUInt32();
                    if (id != TLWriter.VectorId)
                        throw r.Unexpected(id, "Vector");
                    for (var n = r.ReadCount(); n > 0; n--)
                        SkipValue(r, p + 1);
                    break;
                default:
                    throw new InvalidOperationException("Повреждена таблица пропуска");
            }
        }

        private int OperationLength(int p)
        {
            switch (_code[p])
            {
                case TLSkipCode.Words:
                    return 2;
                case TLSkipCode.Object:
                    return 3;
                case TLSkipCode.Vector:
                    return 1 + OperationLength(p + 1);
                default:
                    return 1;
            }
        }
    }
}
