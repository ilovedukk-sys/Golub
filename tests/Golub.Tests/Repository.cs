using System.Reflection;
using System.Runtime.CompilerServices;
using Golub.TL;
using Golub.TL.Api;
using Golub.TLGen;

namespace Golub.Tests;

/// <summary>Файлы репозитория и доступ к созданным классам по именам из схемы.</summary>
static class Repository
{
    public static string Root { get; } = FindRoot();
    public static Generator Generator { get; } = Generator.Load(Root);

    public static string[] Fixture(string name) =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    /// <summary>Читает объект методом Read его типа или метод API — по его определению.</summary>
    public static TLObject Read(Plan plan, TLCombinator c, TLReader r)
    {
        if (!c.IsMethod)
            return (TLObject)Invoke(ClassOf(plan, plan.ClassOfType(c.Result.Name), false), "Read", r);
        Assert.Equal(c.Id, r.ReadUInt32());
        return (TLObject)Invoke(ClassOf(plan, plan.ClassOf(c), true), "ReadBody", r);
    }

    public static Type ClassOf(Plan plan, string name, bool isMethod)
    {
        var scope = plan == Generator.Api ? "Golub.TL.Api." : "Golub.TL.Proto.";
        return typeof(ApiSchema).Assembly.GetType(scope + (isMethod ? "Methods." : "") + name, throwOnError: true);
    }

    static object Invoke(Type type, string method, TLReader r)
    {
        // Без FlattenHierarchy: у конструктора и базового типа методы Read разные.
        var info = type.GetMethod(method, BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
        Assert.NotNull(info);
        return info.CreateDelegate<Func<TLReader, object>>()(r);
    }

    static string FindRoot([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file), "..", ".."));
}
