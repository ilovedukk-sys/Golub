using System.Collections.Concurrent;
using Golub.Client;

namespace Golub.Tests;

/// <summary>Папка для файлов в памяти. Как и Windows, не даёт удалить или заменить открытый файл.</summary>
sealed class MemoryFiles : IFileStorage
{
    readonly ConcurrentDictionary<string, Content> _files = [];

    /// <summary>Сколько ещё байт поместится на диске; null — сколько угодно.</summary>
    public long? FreeSpace;

    /// <summary>Сколько занимает каждая запись: диск телефона медленный, и отмена её не прерывает.</summary>
    public TimeSpan WriteTime;

    public string[] Names => [.. _files.Keys.Order()];
    public long Size => _files.Values.Sum(f => f.Stream.Length);

    public byte[] this[string name]
    {
        get => _files.TryGetValue(name, out var file) ? file.ToArray() : null;
        set => _files[name] = new Content(value);
    }

    public Task<Stream> OpenAsync(string name)
    {
        return Task.FromResult<Stream>(new FileView(this, _files.GetOrAdd(name, _ => new Content([]))));
    }

    public Task MoveAsync(string name, string newName)
    {
        if (!_files.TryGetValue(name, out var file) || file.Users > 0 || _files.TryGetValue(newName, out var old) && old.Users > 0)
            throw new IOException("Файл занят или его нет: " + name);
        _files[newName] = file;
        _files.TryRemove(name, out _);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string name)
    {
        if (_files.TryGetValue(name, out var file) && file.Users > 0)
            throw new IOException("Файл занят: " + name);
        _files.TryRemove(name, out _);
        return Task.CompletedTask;
    }

    public Task<string[]> ListAsync() => Task.FromResult(Names);

    sealed class Content
    {
        public readonly MemoryStream Stream = new();
        public int Users;

        public Content(byte[] data) => Stream.Write(data);

        public byte[] ToArray()
        {
            lock (Stream)
                return Stream.ToArray();
        }
    }

    sealed class FileView : Stream
    {
        readonly MemoryFiles _storage;
        readonly Content _file;
        bool _isClosed;

        public FileView(MemoryFiles storage, Content file)
        {
            _storage = storage;
            _file = file;
            Interlocked.Increment(ref file.Users);
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => true;
        public override long Position { get; set; }

        public override long Length
        {
            get
            {
                lock (_file.Stream)
                    return _file.Stream.Length;
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            lock (_file.Stream)
            {
                _file.Stream.Position = Position;
                var read = _file.Stream.Read(buffer, offset, Math.Min(count, 50_000)); // поток вправе вернуть меньше, чем просили
                Position += read;
                return read;
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (_file.Stream)
            {
                if ((_storage.FreeSpace -= count) < 0)
                    throw new IOException("Диск переполнен");
                _file.Stream.Position = Position;
                _file.Stream.Write(buffer, offset, count);
                Position += count;
            }
        }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellation)
        {
            if (_storage.WriteTime != default)
                await Task.Delay(_storage.WriteTime, CancellationToken.None);
            Write(buffer, offset, count);
        }

        public override void SetLength(long value)
        {
            lock (_file.Stream)
                _file.Stream.SetLength(value);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        protected override void Dispose(bool disposing)
        {
            if (!_isClosed)
                Interlocked.Decrement(ref _file.Users);
            _isClosed = true;
            base.Dispose(disposing);
        }
    }
}
