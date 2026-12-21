namespace Golub.TLGen;

/// <summary>Методы и конструкторы, которые нужны приложению (файл schema/api.select).</summary>
public sealed class Selection
{
    public List<TLCombinator> Methods { get; } = [];
    public Dictionary<string, List<TLCombinator>> Types { get; } = [];

    public static Selection Everything(Schema schema)
    {
        var selection = new Selection();
        selection.Methods.AddRange(schema.Methods.Values);
        foreach (var (type, constructors) in schema.Types)
            selection.Types.Add(type, constructors);
        return selection;
    }

    public static Selection Parse(string text, Schema schema)
    {
        var selection = new Selection();
        var section = "";
        string type = null;
        List<string> names = null;

        void FinishType()
        {
            if (type != null)
                selection.AddType(schema, type, names);
            type = null;
        }

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Split('#')[0].TrimEnd();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('['))
            {
                FinishType();
                section = line;
            }
            else if (section == "[methods]")
            {
                foreach (var name in Words(line))
                    selection.AddMethod(schema, name);
            }
            else if (section == "[types]")
            {
                if (!char.IsWhiteSpace(line[0]))
                {
                    FinishType();
                    var colon = line.IndexOf(':');
                    if (colon < 0)
                        throw new SchemaException("Ожидалось «Тип: конструкторы»: " + line);
                    type = line[..colon];
                    names = [];
                    line = line[(colon + 1)..];
                }
                else if (type == null)
                {
                    throw new SchemaException("Продолжение без типа: " + line);
                }
                names.AddRange(Words(line));
            }
            else
            {
                throw new SchemaException("Строка вне разделов [methods] и [types]: " + line);
            }
        }
        FinishType();
        return selection;
    }

    private static string[] Words(string line) =>
        line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);

    private void AddMethod(Schema schema, string name)
    {
        if (!schema.Methods.TryGetValue(name, out var method))
            throw new SchemaException("Нет такого метода: " + name);
        if (Methods.Contains(method))
            throw new SchemaException("Метод указан дважды: " + name);
        Methods.Add(method);
    }

    private void AddType(Schema schema, string type, List<string> names)
    {
        if (!schema.Types.TryGetValue(type, out var all))
            throw new SchemaException("Нет такого типа: " + type);
        if (names is not ["*"])
        {
            foreach (var name in names)
                if (!all.Any(c => c.Name == name))
                    throw new SchemaException($"У типа {type} нет конструктора {name}");
            if (names.Count == 0 || names.Distinct().Count() != names.Count)
                throw new SchemaException($"Пустой список или повтор у типа {type}");
            all = all.Where(c => names.Contains(c.Name)).ToList();
        }
        if (!Types.TryAdd(type, all))
            throw new SchemaException("Тип указан дважды: " + type);
    }
}
