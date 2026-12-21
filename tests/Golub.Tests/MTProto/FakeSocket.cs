using System.Threading.Channels;
using Golub.MTProto;

namespace Golub.Tests;

/// <summary>Два конца соединения в памяти. Данные приходят кусками случайного размера, как в TCP.</summary>
sealed class FakeSocket : ISocket
{
    readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>();
    readonly FakeSocket _other;
    byte[] _rest = [];

    public FakeSocket() => _other = new FakeSocket(this);

    FakeSocket(FakeSocket other) => _other = other;

    public FakeSocket ServerEnd => _other;

    public async Task<int> ReadAsync(byte[] buffer, int offset, int count)
    {
        if (_rest.Length == 0 && !(await _incoming.Reader.WaitToReadAsync() && _incoming.Reader.TryRead(out _rest)))
            return 0;
        var n = Math.Min(Math.Min(count, _rest.Length), Random.Shared.Next(1, 4000));
        _rest.AsSpan(0, n).CopyTo(buffer.AsSpan(offset));
        _rest = _rest[n..];
        return n;
    }

    public Task WriteAsync(byte[] buffer, int offset, int count)
    {
        if (!_other._incoming.Writer.TryWrite(buffer.AsSpan(offset, count).ToArray()))
            throw new IOException("Соединение закрыто");
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _incoming.Writer.TryComplete();
        _other._incoming.Writer.TryComplete();
    }
}
