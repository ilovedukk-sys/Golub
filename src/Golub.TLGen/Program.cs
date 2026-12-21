using Golub.TLGen;

// Использование: Golub.TLGen <корень репозитория> [--check]
// --check ничего не пишет, а сообщает, совпадают ли созданные файлы со схемой.
if (args.Length == 0)
{
    Console.Error.WriteLine("Использование: Golub.TLGen <корень репозитория> [--check]");
    return 2;
}

try
{
    var generator = Generator.Load(args[0]);
    var stale = generator.Write(checkOnly: args.Contains("--check"));
    generator.Report(Console.Out);
    if (args.Contains("--check") && stale.Count > 0)
    {
        Console.Error.WriteLine("Файлы устарели, запустите tools/generate.sh: " + string.Join(", ", stale));
        return 1;
    }
    return 0;
}
catch (SchemaException e)
{
    Console.Error.WriteLine("Ошибка: " + e.Message);
    return 1;
}
