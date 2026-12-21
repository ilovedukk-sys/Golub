using System.Text;

namespace Golub.TLGen;

/// <summary>Связывает файлы схем с файлами, которые из них создаются.</summary>
public sealed class Generator
{
    private readonly string _output;

    private Generator(string root, Plan api, Plan proto, int layer)
    {
        _output = Path.Combine(root, "src", "Golub.TL", "Generated");
        Api = api;
        Proto = proto;
        Layer = layer;
    }

    public Plan Api { get; }
    public Plan Proto { get; }
    public int Layer { get; }

    public static Generator Load(string root)
    {
        string Read(string name) => File.ReadAllText(Path.Combine(root, "schema", name));

        var api = Schema.Parse(Read("telegram_api.tl"));
        var proto = Schema.Parse(Read("mtproto.tl"));
        if (proto.Rejected.Count > 0)
            throw new SchemaException("Неверные идентификаторы в mtproto.tl: " + string.Join(", ", proto.Rejected));

        var source = Read("source.txt").Split('\n').Select(l => l.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0].Trim(), p => p[1].Trim());
        return new Generator(root,
            new Plan(api, Selection.Parse(Read("api.select"), api)),
            new Plan(proto, Selection.Everything(proto)),
            int.Parse(source["layer"]));
    }

    public Dictionary<string, byte[]> Emit()
    {
        var api = new CSharpEmitter(Api, "Api");
        var proto = new CSharpEmitter(Proto, "Proto");
        return new Dictionary<string, byte[]>
        {
            ["Api.Types.g.cs"] = Encoding.UTF8.GetBytes(api.EmitTypes(Layer, dispatcher: false)),
            ["Api.Methods.g.cs"] = Encoding.UTF8.GetBytes(api.EmitMethods()),
            ["Api.skip.bin"] = SkipTableEmitter.Emit(Api),
            ["Proto.Types.g.cs"] = Encoding.UTF8.GetBytes(proto.EmitTypes(null, dispatcher: true)),
            ["Proto.Methods.g.cs"] = Encoding.UTF8.GetBytes(proto.EmitMethods()),
        };
    }

    /// <returns>Файлы, содержимое которых отличалось от созданного.</returns>
    public List<string> Write(bool checkOnly)
    {
        var stale = new List<string>();
        Directory.CreateDirectory(_output);
        foreach (var (name, content) in Emit())
        {
            var path = Path.Combine(_output, name);
            if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(content))
                continue;
            stale.Add(name);
            if (!checkOnly)
                File.WriteAllBytes(path, content);
        }
        return stale;
    }

    public void Report(TextWriter output)
    {
        var selection = Api.Selection;
        output.WriteLine($"Слой {Layer}: методов {selection.Methods.Count} из {Api.Schema.Methods.Count}, " +
                         $"конструкторов {selection.Types.Values.Sum(c => c.Count)} из {Api.Schema.Constructors.Count}");
        output.WriteLine($"Таблица пропуска: типов {Api.SkipTypes.Count}, " +
                         $"конструкторов {Api.SkipTypes.Sum(t => Api.Schema.Types[t].Count)}");
        output.WriteLine("Приходят от сервера, но без классов: " + string.Join(" ", Api.OpaqueTypes));
        output.WriteLine("Выбраны частично: " + string.Join(" ", selection.Types.Keys.Where(Api.HasOpaqueClass)
            .Select(t => $"{t} {selection.Types[t].Count}/{Api.Schema.Types[t].Count}")));
    }
}
