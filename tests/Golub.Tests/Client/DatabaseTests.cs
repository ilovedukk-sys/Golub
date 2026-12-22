using System.Collections.Concurrent;
using Golub.Client;
using Golub.TL.Api;

namespace Golub.Tests;

public class DatabaseTests
{
    static readonly TimeSpan Manual = TimeSpan.FromHours(1); // запись только по FlushAsync
    readonly object _sync = new();

    Task<Database> Open(MemoryStorage storage, int layer = ApiSchema.Layer, TimeSpan? delay = null) =>
        Database.OpenAsync(_sync, storage, new TestCrypto(), delay ?? Manual, layer);

    static DbKey Key(long id, Table table = Table.Common) => new(table, id, (int)id);

    static Dictionary<DbKey, string> Content(Database database) =>
        Enum.GetValues<Table>().SelectMany(database.All).ToDictionary(p => p.Key, p => Convert.ToHexString(p.Value));

    [Fact]
    public async Task Changes_survive_reopening()
    {
        var storage = new MemoryStorage();
        var database = await Open(storage);
        database.Put(Key(1), [1]);
        database.Put(Key(2), []);
        await database.FlushAsync();
        database.Put(Key(1), [2, 3]);
        database.Put(Key(3), [4]);
        database.Remove(Key(2));
        await database.FlushAsync();
        Assert.Equal((1, 1), (storage.Replacements, storage.Appends));

        var reopened = await Open(storage);
        Assert.Equal(Content(database), Content(reopened));
        Assert.Equal([2, 3], reopened.Get(Key(1)));
        Assert.Null(reopened.Get(Key(2)));
        await reopened.FlushAsync();
        Assert.Equal((1, 1), (storage.Replacements, storage.Appends)); // менять было нечего
    }

    [Fact]
    public async Task Same_value_is_not_written_again()
    {
        var storage = new MemoryStorage();
        var database = await Open(storage);
        database.Put(Key(1), [1, 2]);
        await database.FlushAsync();
        var size = storage.Files[Database.FileName].Length;
        database.Put(Key(1), [1, 2]);
        database.Remove(Key(9));
        await database.FlushAsync();
        Assert.Equal(size, storage.Files[Database.FileName].Length);
    }

    [Fact]
    public async Task Any_torn_tail_leaves_the_state_of_some_flush()
    {
        var storage = new MemoryStorage();
        var database = await Open(storage);
        List<(int Size, Dictionary<DbKey, string> Content)> states = [(0, [])];
        for (var i = 1; i <= 6; i++)
        {
            database.Put(Key(i % 4), [.. Enumerable.Repeat((byte)i, i * 3)]);
            database.Put(Key(100), [(byte)i]);
            if (i % 3 == 0)
                database.Remove(Key(1));
            await database.FlushAsync();
            states.Add((storage.Files[Database.FileName].Length, Content(database)));
        }

        var file = storage.Files[Database.FileName];
        for (var length = 0; length <= file.Length; length++)
        {
            var torn = new MemoryStorage();
            torn.Files[Database.FileName] = file[..length];
            var reopened = await Open(torn);
            Assert.Equal(states.Last(s => s.Size <= length).Content, Content(reopened));

            // После обрыва файл снова исправен, и новое в нём не теряется.
            reopened.Put(Key(200), [7]);
            await reopened.FlushAsync();
            Assert.Equal(Content(reopened), Content(await Open(torn)));
        }
    }

    [Fact]
    public async Task Damaged_block_is_not_applied()
    {
        var storage = new MemoryStorage();
        var database = await Open(storage);
        database.Put(Key(1), [1, 1, 1, 1]);
        await database.FlushAsync();
        var start = storage.Files[Database.FileName].Length;
        database.Put(Key(1), [2, 2, 2, 2]);
        await database.FlushAsync();
        var file = storage.Files[Database.FileName];
        for (var i = start; i < file.Length; i++)
        {
            var damaged = new MemoryStorage();
            damaged.Files[Database.FileName] = [.. file];
            damaged.Files[Database.FileName][i] ^= 0x10;
            Assert.Equal([1, 1, 1, 1], (await Open(damaged)).Get(Key(1)));
        }
    }

    [Fact]
    public async Task Failed_write_is_repeated_without_losing_anything()
    {
        var storage = new MemoryStorage();
        var database = await Open(storage);
        database.Put(Key(1), [1]);
        await database.FlushAsync();

        storage.FailAfter = 5; // в файле останется обрывок блока
        database.Put(Key(2), [2]);
        await Assert.ThrowsAsync<IOException>(database.FlushAsync);
        database.Put(Key(3), [3]);
        await Assert.ThrowsAsync<IOException>(database.FlushAsync);
        Assert.Equal([1], (await Open(storage.Crash())).Get(Key(1)));

        storage.FailAfter = null;
        await database.FlushAsync();
        var reopened = await Open(storage);
        Assert.Equal(Content(database), Content(reopened));
        Assert.Equal(3, Content(reopened).Count);
    }

    [Fact]
    public async Task Changes_are_written_by_themselves_even_after_a_failure()
    {
        var storage = new MemoryStorage();
        var database = await Open(storage, delay: TimeSpan.FromMilliseconds(10));
        ConcurrentQueue<Exception> failures = [];
        database.WriteFailed += failures.Enqueue;
        storage.FailAfter = 0;
        lock (_sync)
            database.Put(Key(1), [1]);
        for (var i = 0; i < 1000 && failures.IsEmpty; i++)
            await Task.Delay(5, TestContext.Current.CancellationToken);
        Assert.IsType<IOException>(failures.First());
        storage.FailAfter = null;
        for (var i = 0; i < 1000 && storage.Replacements == 0; i++)
            await Task.Delay(5, TestContext.Current.CancellationToken);
        Assert.Equal([1], (await Open(storage)).Get(Key(1)));
    }

    [Fact]
    public async Task New_schema_version_keeps_only_unsent_messages()
    {
        var storage = new MemoryStorage();
        var database = await Open(storage, layer: 1);
        database.Put(Key(1, Table.Message), [1]);
        database.Put(Key(2, Table.Outgoing), [2]);
        await database.FlushAsync();

        var updated = await Open(storage, layer: 2);
        Assert.Equal([Key(2, Table.Outgoing)], Content(updated).Keys);
        await updated.FlushAsync();
        Assert.Equal([Key(2, Table.Outgoing)], Content(await Open(storage, layer: 2)).Keys);
    }

    [Fact]
    public async Task File_does_not_grow_forever()
    {
        var storage = new MemoryStorage();
        var database = await Open(storage);
        for (var i = 0; i < 40; i++)
        {
            database.Put(Key(1), [.. Enumerable.Repeat((byte)i, 100_000)]);
            await database.FlushAsync();
            Assert.InRange(storage.Files[Database.FileName].Length, 0, 1_300_000);
        }
        Assert.InRange(storage.Replacements, 2, 6);
        Assert.Equal(Content(database), Content(await Open(storage)));
    }

    [Fact]
    public async Task Clear_erases_the_file()
    {
        var storage = new MemoryStorage();
        var database = await Open(storage);
        database.Put(Key(1), [0xAB, 0xCD, 0xEF, 0x12]);
        await database.FlushAsync();
        database.Clear();
        database.Put(Key(2), [5]);
        await database.FlushAsync();
        Assert.Equal(-1, storage.Files[Database.FileName].AsSpan().IndexOf(new byte[] { 0xAB, 0xCD, 0xEF, 0x12 }));
        Assert.Equal([Key(2)], Content(await Open(storage)).Keys);
    }
}
