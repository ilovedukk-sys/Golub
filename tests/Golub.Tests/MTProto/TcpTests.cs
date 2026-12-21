using System.Net;
using System.Net.Sockets;
using Golub.ConsoleApp;
using Golub.MTProto;

namespace Golub.Tests;

/// <summary>То же самое, но через настоящий TCP: имитация сервера слушает локальный порт.</summary>
public sealed class TcpTests : ClientFixture, ISocketFactory
{
    readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    [Fact]
    public async Task Client_works_over_real_tcp()
    {
        _listener.Start();
        Sockets = this;
        var client = NewClient();
        await Task.WhenAll(Enumerable.Range(1, 500).Select(n => Call(client, n)));
        Server.DropConnections();
        await Task.WhenAll(Enumerable.Range(501, 500).Select(n => Call(client, n)));
        AssertExecutedOnce(Enumerable.Range(1, 1000));
        _listener.Stop();
    }

    async Task<ISocket> ISocketFactory.ConnectAsync(string host, int port)
    {
        var accepting = _listener.AcceptTcpClientAsync();
        var socket = await new TcpSocketFactory().ConnectAsync("127.0.0.1", ((IPEndPoint)_listener.LocalEndpoint).Port);
        var accepted = await accepting;
        var server = await Server.ConnectAsync(host, port);
        _ = PumpAsync(accepted.GetStream(), server);
        return socket;

        static async Task PumpAsync(NetworkStream network, ISocket server)
        {
            var toServer = Copy((b, n) => network.ReadAsync(b, 0, n), (b, n) => server.WriteAsync(b, 0, n));
            var toClient = Copy((b, n) => server.ReadAsync(b, 0, n), (b, n) => network.WriteAsync(b, 0, n));
            await Task.WhenAny(toServer, toClient);
            network.Dispose();
            server.Dispose();
        }

        static async Task Copy(Func<byte[], int, Task<int>> read, Func<byte[], int, Task> write)
        {
            var buffer = new byte[16384];
            for (int n; (n = await read(buffer, buffer.Length)) > 0;)
                await write(buffer, n);
        }
    }
}
