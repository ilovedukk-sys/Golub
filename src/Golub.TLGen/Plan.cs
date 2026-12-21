namespace Golub.TLGen;

/// <summary>
/// Решает, какие классы создавать и чем заменить всё остальное.
/// Типы, которые присылает сервер, обязаны читаться всегда, поэтому лишние для приложения
/// конструкторы становятся «непрозрачными»: байты пропускаются по таблице и сохраняются.
/// Необязательные поля лишних типов, которые отправляет только клиент, просто убираются.
/// </summary>
public sealed class Plan
{
    private static readonly HashSet<string> ReservedNames =
    [
        "Constructor", "TLId", "Read", "ReadBody", "ReadResult", "Write", "WriteBody", "ToBytes", "Raw",
        "Equals", "GetHashCode", "GetType", "ToString", "MemberwiseClone", "Finalize",
    ];

    private readonly HashSet<string> _received = [];
    private readonly List<string> _skipTypes = [];

    public Plan(Schema schema, Selection selection)
    {
        Schema = schema;
        Selection = selection;
        CollectReceived();
        Validate();
        CollectSkipTypes();
        CheckNames();
    }

    public Schema Schema { get; }
    public Selection Selection { get; }

    /// <summary>Типы, описанные в таблице пропуска. Номер типа — его место в списке.</summary>
    public IReadOnlyList<string> SkipTypes => _skipTypes;

    /// <summary>Типы, которые приходят от сервера, но классов не имеют.</summary>
    public IEnumerable<string> OpaqueTypes => _received.Where(t => !Selection.Types.ContainsKey(t)).Order(StringComparer.Ordinal);

    public bool IsReceived(string type) => _received.Contains(type);

    public bool IsPartial(string type) => Selection.Types[type].Count < Schema.Types[type].Count;

    /// <summary>Нужен ли типу класс для неподдерживаемых конструкторов.</summary>
    public bool HasOpaqueClass(string type) => IsPartial(type) && IsReceived(type);

    /// <summary>У типа с единственным конструктором отдельного базового класса нет.</summary>
    public bool HasBaseClass(string type) => Schema.Types[type].Count > 1;

    public int SkipIndex(string type)
    {
        var index = _skipTypes.IndexOf(type);
        return index >= 0 ? index : throw new InvalidOperationException(type);
    }

    public bool IsOmitted(TLCombinator owner, TLField field) =>
        field.IsOptional && field.Type.ObjectName is { } type && !Selection.Types.ContainsKey(type) &&
        (owner.IsMethod || !IsReceived(owner.Result.Name));

    public string ClassOf(TLCombinator combinator) => Pascal(combinator.Name);

    public string ClassOfType(string type)
    {
        if (!Selection.Types.TryGetValue(type, out var constructors))
            return "TLOpaque";
        return HasBaseClass(type) ? Pascal(type) + "Base" : ClassOf(constructors[0]);
    }

    public string MemberOf(TLCombinator owner, TLField field)
    {
        var name = Pascal(field.Name);
        return name == ClassOf(owner) || ReservedNames.Contains(name) ? name + "Value" : name;
    }

    private static string Pascal(string name) =>
        string.Concat(name.Split('.', '_').Where(p => p.Length > 0).Select(p => char.ToUpperInvariant(p[0]) + p[1..]));

    private void CollectReceived()
    {
        var queue = new Queue<string>();
        void Visit(TLType type)
        {
            if (type.Kind == TLKind.Bare)
                type = Schema.Constructors[type.Name].Result;
            if (type.Kind is TLKind.Vector or TLKind.BareVector)
                Visit(type.Item);
            else if (type.Kind == TLKind.Object && _received.Add(type.Name))
                queue.Enqueue(type.Name);
        }

        foreach (var method in Selection.Methods)
            Visit(method.Result);
        while (queue.TryDequeue(out var name))
        {
            if (!Selection.Types.TryGetValue(name, out var constructors))
                continue;
            foreach (var field in constructors.SelectMany(c => c.Fields))
                Visit(field.Type);
        }
    }

    private void Validate()
    {
        var reachable = new HashSet<string>();
        void Visit(TLCombinator owner)
        {
            foreach (var field in owner.Fields)
            {
                if (field.Type.ObjectName is not { } type)
                    continue;
                if (!Schema.Types.ContainsKey(type))
                    throw new SchemaException($"Неизвестный тип {type} в {owner.Name}");
                if (Selection.Types.TryGetValue(type, out var constructors))
                {
                    if (reachable.Add(type))
                        constructors.ForEach(Visit);
                }
                else if (!field.IsOptional && (owner.IsMethod || !IsReceived(owner.Result.Name)))
                {
                    throw new SchemaException($"Для {owner.Name} нужен тип {type}: добавьте его в [types]");
                }
            }
        }

        Selection.Methods.ForEach(Visit);
        foreach (var method in Selection.Methods)
            if (method.Result.ObjectName is { } type && !Selection.Types.ContainsKey(type))
                throw new SchemaException($"Ответ {method.Name} имеет тип {type}: добавьте его в [types]");
        foreach (var type in Selection.Types.Keys)
            if (!reachable.Contains(type) && !IsReceived(type) && Selection.Methods.Count < Schema.Methods.Count)
                throw new SchemaException($"Тип {type} выбран, но нигде не используется");
    }

    private void CollectSkipTypes()
    {
        var found = new HashSet<string>(_received.Where(t => !Selection.Types.ContainsKey(t) || IsPartial(t)));
        var queue = new Queue<string>(found);
        while (queue.TryDequeue(out var name))
            foreach (var field in Schema.Types[name].SelectMany(c => c.Fields))
                if (field.Type.ObjectName is { } type && found.Add(type))
                    queue.Enqueue(type);
        _skipTypes.AddRange(found.Order(StringComparer.Ordinal));
    }

    private void CheckNames()
    {
        var types = new Dictionary<string, string>();
        void Claim(string className, string source)
        {
            if (!types.TryAdd(className, source))
                throw new SchemaException($"Имя класса {className} нужно и {types[className]}, и {source}");
        }

        foreach (var (type, constructors) in Selection.Types)
        {
            if (HasBaseClass(type))
                Claim(ClassOfType(type), type);
            if (HasOpaqueClass(type))
                Claim(OpaqueClassOf(type), type);
            constructors.ForEach(c => Claim(ClassOf(c), c.Name));
        }

        foreach (var combinator in Selection.Types.Values.SelectMany(c => c).Concat(Selection.Methods))
        {
            var repeated = combinator.Fields.Select(f => MemberOf(combinator, f)).GroupBy(n => n).FirstOrDefault(g => g.Count() > 1);
            if (repeated != null)
                throw new SchemaException($"У {combinator.Name} два поля {repeated.Key}");
        }
    }

    public string OpaqueClassOf(string type) => Pascal(type) + "Opaque";
}
