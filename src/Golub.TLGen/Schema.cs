using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Golub.TLGen;

public class SchemaException(string message) : Exception(message);

public enum TLKind
{
    Int, Long, Double, String, Bytes, Bool, Int128, Int256,

    /// <summary>Поле «#»: битовая маска необязательных полей.</summary>
    Flags,

    /// <summary>«true»: само наличие бита и есть значение, в данных поля нет.</summary>
    True,

    /// <summary>Объект с идентификатором конструктора.</summary>
    Object,

    /// <summary>Конструктор без идентификатора (имя со строчной буквы).</summary>
    Bare,
    Vector, BareVector,

    /// <summary>«!X»: вложенный вызов метода.</summary>
    Query,

    /// <summary>«X»: ответ вложенного метода.</summary>
    QueryResult,
}

/// <param name="Name">Имя типа для <see cref="TLKind.Object"/>, имя конструктора для <see cref="TLKind.Bare"/>.</param>
public sealed record TLType(TLKind Kind, string Name = null, TLType Item = null)
{
    /// <summary>Тип объекта, на который ссылается поле, в том числе внутри вектора.</summary>
    public string ObjectName => Kind == TLKind.Object ? Name : Item?.ObjectName;
}

public sealed record TLField(string Name, TLType Type, string FlagsField, int FlagBit)
{
    public bool IsOptional => FlagsField != null;
}

public sealed record TLCombinator(string Name, uint Id, IReadOnlyList<TLField> Fields, TLType Result, bool IsMethod);

/// <summary>Схема TL в виде, в котором её публикует TDLib.</summary>
public sealed partial class Schema
{
    // Встроенные типы. Их чтение и запись реализованы вручную в TLReader и TLWriter.
    private static readonly HashSet<string> Builtin =
        ["int", "long", "double", "string", "bytes", "int128", "int256", "vector", "true", "boolTrue", "boolFalse"];

    public Dictionary<string, TLCombinator> Constructors { get; } = [];
    public Dictionary<string, TLCombinator> Methods { get; } = [];

    /// <summary>Конструкторы каждого типа в порядке схемы.</summary>
    public Dictionary<string, List<TLCombinator>> Types { get; } = [];

    /// <summary>
    /// Строки, идентификатор которых не равен CRC32 определения. Это служебные записи TDLib,
    /// сервер их не знает, поэтому в схему они не попадают.
    /// </summary>
    public List<string> Rejected { get; } = [];

    public static Schema Parse(string text)
    {
        var schema = new Schema();
        var isMethod = false;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("//"))
                continue;
            if (line == "---functions---" || line == "---types---")
            {
                isMethod = line == "---functions---";
                continue;
            }

            var match = LineRegex().Match(line);
            if (!match.Success)
                throw new SchemaException("Не удалось разобрать строку схемы: " + line);
            var name = match.Groups["name"].Value;
            if (Builtin.Contains(name))
                continue;
            if (!match.Groups["id"].Success ||
                uint.Parse(match.Groups["id"].Value, NumberStyles.HexNumber) != ComputeId(line))
            {
                schema.Rejected.Add(name);
                continue;
            }

            schema.Add(ParseCombinator(match, ComputeId(line), isMethod));
        }
        return schema;
    }

    /// <summary>
    /// Идентификатор — это CRC32 определения в канонической записи:
    /// без самого идентификатора, без полей «true», bytes считается за string.
    /// </summary>
    public static uint ComputeId(string line)
    {
        var text = line.TrimEnd(';');
        text = IdRegex().Replace(text, "", 1);
        text = TrueFieldRegex().Replace(text, "");
        text = text.Replace(":bytes", ":string").Replace("?bytes", "?string")
            .Replace('<', ' ').Replace(">", "").Replace("{", "").Replace("}", "");
        return Crc32(Encoding.UTF8.GetBytes(text));
    }

    private static uint Crc32(byte[] data)
    {
        var crc = uint.MaxValue;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? crc >> 1 ^ 0xedb88320 : crc >> 1;
        }
        return ~crc;
    }

    private void Add(TLCombinator combinator)
    {
        var target = combinator.IsMethod ? Methods : Constructors;
        if (!target.TryAdd(combinator.Name, combinator))
            throw new SchemaException("Повторное определение: " + combinator.Name);
        if (combinator.IsMethod)
            return;
        if (!Types.TryGetValue(combinator.Result.Name, out var list))
            Types.Add(combinator.Result.Name, list = []);
        list.Add(combinator);
    }

    private static TLCombinator ParseCombinator(Match match, uint id, bool isMethod)
    {
        var name = match.Groups["name"].Value;
        var fields = new List<TLField>();
        foreach (var token in match.Groups["fields"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token == "{X:Type}")
                continue;
            var field = FieldRegex().Match(token);
            if (!field.Success)
                throw new SchemaException($"Не удалось разобрать поле {token} в {name}");

            string flagsField = null;
            var bit = 0;
            if (field.Groups["flags"].Success)
            {
                flagsField = field.Groups["flags"].Value;
                bit = int.Parse(field.Groups["bit"].Value);
                if (bit > 31 || !fields.Any(f => f.Name == flagsField && f.Type.Kind == TLKind.Flags))
                    throw new SchemaException($"Неверный флаг у поля {token} в {name}");
            }

            var type = ParseType(field.Groups["type"].Value);
            if (type.Kind == TLKind.True && flagsField == null ||
                type.Kind == TLKind.Flags && flagsField != null)
                throw new SchemaException($"Недопустимое поле {token} в {name}");
            fields.Add(new TLField(field.Groups["name"].Value, type, flagsField, bit));
        }

        var result = ParseType(match.Groups["result"].Value);
        return new TLCombinator(name, id, fields, result, isMethod);
    }

    private static TLType ParseType(string text)
    {
        switch (text)
        {
            case "#": return new TLType(TLKind.Flags);
            case "int": return new TLType(TLKind.Int);
            case "long": return new TLType(TLKind.Long);
            case "double": return new TLType(TLKind.Double);
            case "string": return new TLType(TLKind.String);
            case "bytes": return new TLType(TLKind.Bytes);
            case "int128": return new TLType(TLKind.Int128);
            case "int256": return new TLType(TLKind.Int256);
            case "Bool": return new TLType(TLKind.Bool);
            case "true": return new TLType(TLKind.True);
            case "!X": return new TLType(TLKind.Query);
            case "X": return new TLType(TLKind.QueryResult);
        }

        var vector = VectorRegex().Match(text);
        if (vector.Success)
            return new TLType(vector.Groups[1].Value == "V" ? TLKind.Vector : TLKind.BareVector,
                Item: ParseType(vector.Groups[2].Value));
        if (!NameRegex().IsMatch(text))
            throw new SchemaException("Неизвестный тип: " + text);
        // Регистр первой буквы после точки отличает тип от конструктора.
        return new TLType(char.IsUpper(text[text.LastIndexOf('.') + 1]) ? TLKind.Object : TLKind.Bare, text);
    }

    [GeneratedRegex(@"^(?<name>[\w.]+)(#(?<id>[0-9a-f]{1,8}))?(?<fields>( .*?)?) = (?<result>[\w.<> ]+);$")]
    private static partial Regex LineRegex();

    [GeneratedRegex(@"^(?<name>\w+):((?<flags>\w+)\.(?<bit>\d+)\?)?(?<type>\S+)$")]
    private static partial Regex FieldRegex();

    [GeneratedRegex(@"^([Vv])ector<(.+)>$")]
    private static partial Regex VectorRegex();

    [GeneratedRegex(@"^\w+(\.\w+)?$")]
    private static partial Regex NameRegex();

    [GeneratedRegex("#[0-9a-f]+")]
    private static partial Regex IdRegex();

    [GeneratedRegex(@" \w+:\w+\.\d+\?true")]
    private static partial Regex TrueFieldRegex();
}
