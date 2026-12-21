using Golub.TL;

namespace Golub.TLGen;

/// <summary>Создаёт таблицу, по которой TLSkipTable пропускает неподдерживаемые объекты.</summary>
public static class SkipTableEmitter
{
    public static byte[] Emit(Plan plan)
    {
        var constructors = plan.SkipTypes
            .SelectMany((type, index) => plan.Schema.Types[type].Select(c => (Constructor: c, Type: index)))
            .OrderBy(e => e.Constructor.Id)
            .ToList();

        var code = new List<byte>();
        var offsets = new Dictionary<string, int>();
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(constructors.Count);
        foreach (var (constructor, type) in constructors)
        {
            // Одинаковые наборы полей встречаются часто, хранить их повторно незачем.
            var body = EmitBody(plan, constructor);
            var key = Convert.ToHexString(body);
            if (!offsets.TryGetValue(key, out var offset))
            {
                offsets.Add(key, offset = code.Count);
                code.AddRange(body);
            }
            writer.Write(constructor.Id);
            writer.Write(type);
            writer.Write(offset);
        }
        writer.Write([.. code]);
        writer.Flush();
        return output.ToArray();
    }

    private static byte[] EmitBody(Plan plan, TLCombinator constructor)
    {
        var code = new List<byte>();
        var flagFields = new List<string>();
        foreach (var field in constructor.Fields)
        {
            if (field.Type.Kind == TLKind.Flags)
            {
                flagFields.Add(field.Name);
                code.Add(TLSkipCode.Flags);
                continue;
            }
            if (field.Type.Kind == TLKind.True)
                continue;
            if (field.IsOptional)
            {
                code.Add(TLSkipCode.If);
                code.Add(checked((byte)(flagFields.IndexOf(field.FlagsField) << 5 | field.FlagBit)));
            }
            EmitValue(plan, field.Type, code);
        }
        code.Add(TLSkipCode.End);
        return [.. code];
    }

    private static void EmitValue(Plan plan, TLType type, List<byte> code)
    {
        switch (type.Kind)
        {
            case TLKind.Int:
                code.AddRange([TLSkipCode.Words, 1]);
                break;
            case TLKind.Long or TLKind.Double:
                code.AddRange([TLSkipCode.Words, 2]);
                break;
            case TLKind.Int128:
                code.AddRange([TLSkipCode.Words, 4]);
                break;
            case TLKind.Int256:
                code.AddRange([TLSkipCode.Words, 8]);
                break;
            case TLKind.String or TLKind.Bytes:
                code.Add(TLSkipCode.Bytes);
                break;
            case TLKind.Bool:
                code.Add(TLSkipCode.Bool);
                break;
            case TLKind.Object:
                var index = plan.SkipIndex(type.Name);
                code.AddRange([TLSkipCode.Object, (byte)index, checked((byte)(index >> 8))]);
                break;
            case TLKind.Vector:
                code.Add(TLSkipCode.Vector);
                EmitValue(plan, type.Item, code);
                break;
            default:
                throw new SchemaException("Таблица пропуска не поддерживает " + type.Kind);
        }
    }
}
