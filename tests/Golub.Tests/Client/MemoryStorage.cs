using System.Collections.Concurrent;
using Golub.Client;

namespace Golub.Tests;

/// <summary>Папка в памяти. Умеет отказывать в записи и показать, что осталось бы на диске после сбоя.</summary>
sealed class MemoryStorage : IStorage
{
    public ConcurrentDictionary<string, byte[]> Files { get; } = [];

    /// <summary>Сколько байт успеть дописать перед отказом; null — диск исправен.</summary>
    public int? FailAfter;

    public int Appends, Replacements;

    public Task<byte[]> ReadAsync(string name) => Task.FromResult(Files.GetValueOrDefault(name));

    public Task ReplaceAsync(string name, byte[] data)
    {
        if (FailAfter != null)
            throw new IOException("Диск переполнен");
        Interlocked.Increment(ref Replacements);
        Files[name] = data;
        return Task.CompletedTask;
    }

    public Task AppendAsync(string name, byte[] data)
    {
        Interlocked.Increment(ref Appends);
        Files[name] = [.. Files.GetValueOrDefault(name) ?? [], .. data[..Math.Min(data.Length, FailAfter ?? data.Length)]];
        if (FailAfter != null)
            throw new IOException("Диск переполнен");
        return Task.CompletedTask;
    }

    /// <summary>Копия, в которой у кэша потерян конец: приложение убили посреди записи.</summary>
    public MemoryStorage Crash(int lostBytes = 0)
    {
        var copy = new MemoryStorage();
        foreach (var (name, data) in Files)
            copy.Files[name] = name == Database.FileName ? data[..Math.Max(0, data.Length - lostBytes)] : data;
        return copy;
    }
}
