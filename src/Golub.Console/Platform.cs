using System.Net.Sockets;
using System.Security.Cryptography;
using Golub.Client;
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

/// <summary>Папка на диске. На Linux и macOS она доступна только владельцу, на Windows — так устроен AppData.</summary>
public sealed class FileStorage : IStorage
{
    readonly string _folder;

    public FileStorage(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(folder);
        // Папка могла появиться раньше и с другими правами, например вместе с вложенной.
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    string PathOf(string name) => Path.Combine(_folder, name);

    public async Task<byte[]> ReadAsync(string name) => File.Exists(PathOf(name)) ? await File.ReadAllBytesAsync(PathOf(name)) : null;

    public async Task ReplaceAsync(string name, byte[] data)
    {
        await WriteAsync(PathOf(name + ".new"), FileMode.Create, data);
        File.Move(PathOf(name + ".new"), PathOf(name), overwrite: true);
    }

    public Task AppendAsync(string name, byte[] data) => WriteAsync(PathOf(name), FileMode.Append, data);

    static async Task WriteAsync(string path, FileMode mode, byte[] data)
    {
        await using var file = new FileStream(path, mode, FileAccess.Write, FileShare.Read);
        await file.WriteAsync(data);
        file.Flush(flushToDisk: true);
    }
}
