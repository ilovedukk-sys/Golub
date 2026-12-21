using System.Text;
using Golub.TLGen;

namespace Golub.Tests;

enum Optional { None, All, Random }

/// <summary>
/// Создаёт байты случайных объектов прямо по схеме, не используя созданные классы.
/// Для типов, которые присылает сервер, выбирает и неподдерживаемые конструкторы.
/// </summary>
sealed class RandomObjects(Plan plan, int seed)
{
    const int MaxDepth = 5;
    static readonly int[] StringLengths = [0, 1, 2, 3, 4, 5, 252, 253, 254, 255, 256, 1000];
    static readonly string[] Letters = ["a", "я", "€", "😀"];

    readonly Random _random = new(seed);
    readonly Dictionary<string, int> _minDepth = MinDepths(plan.Schema);

    public byte[] Create(TLCombinator c, Optional optional = Optional.Random)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        Write(w, c, optional, MaxDepth);
        w.Flush();
        return stream.ToArray();
    }

    void Write(BinaryWriter w, TLCombinator c, Optional optional, int depth, bool bare = false)
    {
        if (!bare)
            w.Write(c.Id);
        var flags = new Dictionary<string, uint>();
        foreach (var field in c.Fields)
        {
            if (field.Type.Kind == TLKind.Flags)
            {
                w.Write(flags[field.Name] = ChooseFlags(c, field.Name, optional, depth));
                continue;
            }
            if (field.Type.Kind == TLKind.True || field.IsOptional && (flags[field.FlagsField] >> field.FlagBit & 1) == 0)
                continue;
            WriteValue(w, field.Type, depth);
        }
    }

    uint ChooseFlags(TLCombinator c, string flagsField, Optional optional, int depth)
    {
        var flags = 0u;
        foreach (var group in c.Fields.Where(f => f.FlagsField == flagsField).GroupBy(f => f.FlagBit))
        {
            var isAllowed = group.All(f => !plan.IsOmitted(c, f) &&
                                           (f.Type.ObjectName is not { } type || _minDepth[type] < depth));
            var isChosen = optional == Optional.All || optional == Optional.Random && _random.Next(2) == 0;
            if (isAllowed && isChosen)
                flags |= 1u << group.Key;
        }
        return flags;
    }

    void WriteValue(BinaryWriter w, TLType type, int depth)
    {
        switch (type.Kind)
        {
            case TLKind.Int: w.Write(_random.Next(int.MinValue, int.MaxValue)); break;
            case TLKind.Long: w.Write(_random.NextInt64(long.MinValue, long.MaxValue)); break;
            case TLKind.Double: w.Write((_random.NextDouble() - 0.5) * 1e9); break;
            case TLKind.Bool: w.Write(_random.Next(2) == 0 ? 0x997275b5 : 0xbc799737); break;
            case TLKind.Int128: w.Write(Bytes(16)); break;
            case TLKind.Int256: w.Write(Bytes(32)); break;
            case TLKind.String: WriteBytes(w, Text()); break;
            case TLKind.Bytes: WriteBytes(w, Bytes(StringLengths[_random.Next(StringLengths.Length)])); break;
            case TLKind.Object: Write(w, Choose(type.Name, depth), Optional.Random, depth - 1); break;
            case TLKind.Bare: Write(w, plan.Schema.Constructors[type.Name], Optional.Random, depth - 1, bare: true); break;
            case TLKind.Vector or TLKind.BareVector:
                if (type.Kind == TLKind.Vector)
                    w.Write(0x1cb5c415);
                var isPossible = type.Item.ObjectName is not { } name || _minDepth[name] < depth;
                var count = isPossible ? _random.Next(4) : 0;
                w.Write(count);
                for (var i = 0; i < count; i++)
                    WriteValue(w, type.Item, depth);
                break;
            default: throw new NotSupportedException(type.Kind.ToString());
        }
    }

    TLCombinator Choose(string type, int depth)
    {
        var all = plan.IsReceived(type) || !plan.Selection.Types.TryGetValue(type, out var selected)
            ? plan.Schema.Types[type]
            : selected;
        var fitting = all.Where(c => MinDepth(c, _minDepth) < depth).ToList();
        return fitting.Count > 0
            ? fitting[_random.Next(fitting.Count)]
            : all.MinBy(c => MinDepth(c, _minDepth));
    }

    byte[] Bytes(int count)
    {
        var result = new byte[count];
        _random.NextBytes(result);
        return result;
    }

    byte[] Text()
    {
        var text = new StringBuilder();
        for (var n = StringLengths[_random.Next(StringLengths.Length)]; n > 0; n--)
            text.Append(Letters[_random.Next(Letters.Length)]);
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    static void WriteBytes(BinaryWriter w, byte[] value)
    {
        var length = value.Length;
        if (length < 254)
        {
            w.Write((byte)length);
            length += 1;
        }
        else
        {
            w.Write((uint)length << 8 | 254);
        }
        w.Write(value);
        for (; length % 4 != 0; length++)
            w.Write((byte)0);
    }

    // Наименьшая вложенность, с которой тип вообще можно записать. Нужна для рекурсивных типов.
    static Dictionary<string, int> MinDepths(Schema schema)
    {
        var result = schema.Types.Keys.ToDictionary(t => t, _ => 1000);
        for (var isChanged = true; isChanged;)
        {
            isChanged = false;
            foreach (var (type, constructors) in schema.Types)
            {
                var depth = constructors.Min(c => MinDepth(c, result));
                isChanged |= depth < result[type];
                result[type] = depth;
            }
        }
        return result;
    }

    static int MinDepth(TLCombinator c, Dictionary<string, int> known) =>
        1 + c.Fields.Where(f => !f.IsOptional && f.Type.Kind == TLKind.Object).Select(f => known[f.Type.Name])
            .DefaultIfEmpty(0).Max();
}
