using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;
using Golub.MTProto;

namespace Golub.ConsoleApp;

/// <summary>Платформенная часть для компьютера. На телефоне то же самое сделает Golub.Platform.</summary>
public sealed class DotNetCrypto : ICrypto
{
    public byte[] RandomBytes(int count) => RandomNumberGenerator.GetBytes(count);
    public byte[] Sha1(byte[] data, int offset, int count) => SHA1.HashData(data.AsSpan(offset, count));
    public byte[] Sha256(byte[] data, int offset, int count) => SHA256.HashData(data.AsSpan(offset, count));

    public byte[] Pbkdf2Sha512(byte[] password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA512, 64);
}

public sealed class TcpSocketFactory : ISocketFactory
{
    public async Task<ISocket> ConnectAsync(string host, int port)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(host, port);
            return new TcpSocket(client);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    sealed class TcpSocket(TcpClient client) : ISocket
    {
        readonly NetworkStream _stream = client.GetStream();

        public Task<int> ReadAsync(byte[] buffer, int offset, int count) => _stream.ReadAsync(buffer, offset, count);
        public Task WriteAsync(byte[] buffer, int offset, int count) => _stream.WriteAsync(buffer, offset, count);
        public void Dispose() => client.Dispose();
    }
}

/// <summary>Ключи только в памяти: проверке связи хранить их незачем.</summary>
sealed class MemoryStore : IDcStateStore
{
    readonly ConcurrentDictionary<int, DcState> _states = [];

    public int MainDc { get; set; }
    public DcState Load(int dcId) => _states.GetValueOrDefault(dcId);
    public void Save(DcState state) => _states[state.DcId] = state;
}
