using System;
using System.Collections.Generic;
using System.Linq;
using Golub.TL;

namespace Golub.Client
{
    /// <summary>Каким файл бывает на диске: у фото и документов номера из разных рядов, а размеров у каждого несколько.</summary>
    internal struct FileKey : IEquatable<FileKey>
    {
        public readonly long Id;
        public readonly int Variant;

        public FileKey(long id, int variant)
        {
            Id = id;
            Variant = variant;
        }

        /// <summary>Имя файла на диске.</summary>
        public string Name
        {
            get { return "f" + Id.ToString("x") + "_" + Variant.ToString("x"); }
        }

        public bool Equals(FileKey other)
        {
            return Id == other.Id && Variant == other.Variant;
        }

        public override bool Equals(object obj)
        {
            return obj is FileKey && Equals((FileKey)obj);
        }

        public override int GetHashCode()
        {
            return Id.GetHashCode() * 397 ^ Variant;
        }
    }

    /// <summary>
    /// Что уже скачано. Когда файлов становится слишком много, забывает те, которыми давно не пользовались.
    /// Вызывается под общей блокировкой.
    /// </summary>
    internal sealed class FileCache
    {
        // На диск время использования записывается не при каждом открытии файла, а раз в десять минут.
        private const long UsedPrecision = 600000;

        private readonly Database _database;
        private readonly long _limit;
        private readonly Dictionary<FileKey, Entry> _entries = new Dictionary<FileKey, Entry>();

        public FileCache(Database database, long limit)
        {
            _database = database;
            _limit = limit;
            foreach (var pair in database.All(Table.File))
            {
                var entry = Entry.Read(new TLReader(pair.Value));
                _entries.Add(new FileKey(pair.Key.Id, pair.Key.SubId), entry);
                Size += entry.Loaded;
            }
        }

        /// <summary>Сколько байт занимают файлы.</summary>
        public long Size { get; private set; }

        public IEnumerable<string> Names
        {
            get { return _entries.Keys.Select(key => key.Name); }
        }

        /// <summary>Сколько байт с начала файла уже на диске.</summary>
        public long LoadedOf(FileKey key)
        {
            Entry entry;
            return _entries.TryGetValue(key, out entry) ? entry.Loaded : 0;
        }

        public bool IsComplete(FileKey key)
        {
            Entry entry;
            return _entries.TryGetValue(key, out entry) && entry.IsComplete;
        }

        public void Set(FileKey key, long loaded, bool isComplete)
        {
            Entry entry;
            if (!_entries.TryGetValue(key, out entry))
                _entries.Add(key, entry = new Entry());
            Size += loaded - entry.Loaded;
            entry.Loaded = loaded;
            entry.IsComplete = isComplete;
            entry.Used = Now();
            Save(key, entry);
        }

        /// <summary>Файл понадобился: он останется в кэше дольше других.</summary>
        public void Touch(FileKey key)
        {
            Entry entry;
            if (!_entries.TryGetValue(key, out entry))
                return;
            entry.Used = Now();
            if (entry.Used - entry.SavedUsed > UsedPrecision)
                Save(key, entry);
        }

        public void Remove(FileKey key)
        {
            Entry entry;
            if (!_entries.TryGetValue(key, out entry))
                return;
            Size -= entry.Loaded;
            _entries.Remove(key);
            _database.Remove(new DbKey(Table.File, key.Id, key.Variant));
        }

        /// <summary>Забывает самые старые файлы, пока остальные не поместятся в отведённое место.</summary>
        /// <param name="limit">Другой предел вместо обычного.</param>
        /// <param name="isBusy">Какие файлы трогать нельзя.</param>
        /// <returns>Забытые файлы: их нужно удалить с диска.</returns>
        public List<FileKey> TakeExcess(Func<FileKey, bool> isBusy, long? limit = null)
        {
            var excess = new List<FileKey>();
            if (Size <= (limit ?? _limit))
                return excess;
            foreach (var key in _entries.Where(pair => !isBusy(pair.Key)).OrderBy(pair => pair.Value.Used).Select(pair => pair.Key).ToList())
            {
                Remove(key);
                excess.Add(key);
                if (Size <= (limit ?? _limit))
                    break;
            }
            return excess;
        }

        private void Save(FileKey key, Entry entry)
        {
            entry.SavedUsed = entry.Used;
            _database.Put(new DbKey(Table.File, key.Id, key.Variant), entry.ToBytes());
        }

        private static long Now()
        {
            return DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
        }

        private sealed class Entry
        {
            public long Loaded;
            public bool IsComplete;

            /// <summary>Когда файлом пользовались, в миллисекундах.</summary>
            public long Used;

            /// <summary>То же время, записанное на диск.</summary>
            public long SavedUsed;

            public static Entry Read(TLReader r)
            {
                var entry = new Entry { Loaded = r.ReadInt64(), IsComplete = r.ReadInt32() != 0, Used = r.ReadInt64() };
                entry.SavedUsed = entry.Used;
                return entry;
            }

            public byte[] ToBytes()
            {
                var w = new TLWriter();
                w.WriteInt64(Loaded);
                w.WriteInt32(IsComplete ? 1 : 0);
                w.WriteInt64(Used);
                return w.ToArray();
            }
        }
    }
}
