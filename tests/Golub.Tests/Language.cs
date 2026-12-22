using System.Runtime.CompilerServices;
using Golub.Screens;

namespace Golub.Tests;

static class Language
{
    /// <summary>Тесты проверяют русские тексты, на каком бы языке ни работал компьютер.</summary>
    [ModuleInitializer]
    internal static void UseRussian() => Texts.IsRussian = true;
}

/// <summary>Тесты, которые меняют язык, идут отдельно от остальных: он один на всю программу.</summary>
[CollectionDefinition(nameof(LanguageCollection), DisableParallelization = true)]
public class LanguageCollection;
