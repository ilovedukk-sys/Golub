using System.Net;
using System.Net.Sockets;
using Golub.Calls;

namespace Golub.Tests;

/// <summary>Настоящий сокет, но на одной машине. Пакеты можно терять и задерживать.</summary>
sealed class NetUdpSocket : IUdpSocket
{
    readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

    public NetUdpSocket()
    {
        _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        _ = Task.Run(ReadAsync);
    }

    public Func<bool> Lose = () => false;
    public Func<byte[], bool> LosePacket = _ => false;
    public Func<int> DelayMs = () => 0;
    public bool IsCut;

    /// <summary>С этим адресом связи нет.</summary>
    public UdpAddress Blocked;
    public int Sent;

    public int LocalPort => ((IPEndPoint)_socket.LocalEndPoint).Port;
    public UdpAddress Address => new("127.0.0.1", LocalPort);
    public string[] LocalIps { get; set; } = ["127.0.0.1"];
    public event Action<UdpAddress, byte[]> Received;

    public async void Send(UdpAddress to, byte[] data)
    {
        Sent++;
        if (IsCut || to.Equals(Blocked) || Lose() || LosePacket(data))
            return;
        var delay = DelayMs();
        if (delay > 0)
            await Task.Delay(delay);
        try
        {
            _socket.SendTo(data, new IPEndPoint(IPAddress.Parse(to.Ip), to.Port));
        }
        catch (Exception e) when (e is ObjectDisposedException or SocketException)
        {
            // Разговор закончен.
        }
    }

    async Task ReadAsync()
    {
        var buffer = new byte[2000];
        while (true)
            try
            {
                var got = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0));
                var from = (IPEndPoint)got.RemoteEndPoint;
                if (!IsCut)
                    Received?.Invoke(new UdpAddress(from.Address.ToString(), from.Port), buffer[..got.ReceivedBytes]);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                if (!_socket.IsBound)
                    return;
            }
    }

    public void Dispose() => _socket.Dispose();
}

/// <summary>
/// Посредник Telegram, написанный отдельно от клиента: узнаёт собеседников по последним четырём байтам метки и пересылает
/// пакеты тому, чья метка указана.
/// </summary>
sealed class FakeReflector : IDisposable
{
    readonly NetUdpSocket _socket = new();
    readonly byte[] _tag;
    readonly Dictionary<string, UdpAddress> _peers = [];

    public FakeReflector(byte[] tag)
    {
        _tag = tag;
        _socket.Received += OnReceived;
    }

    public UdpAddress Address => _socket.Address;
    public int Forwarded { get; private set; }

    void OnReceived(UdpAddress from, byte[] packet)
    {
        if (!packet.AsSpan(0, 12).SequenceEqual(_tag.AsSpan(0, 12)))
            return;
        if (packet.Length == 40 && packet.AsSpan(16, 12).IndexOfAnyExcept((byte)255) < 0)
        {
            lock (_peers)
                _peers[Convert.ToHexString(packet, 12, 4)] = from;
            _socket.Send(from, packet); // настоящий отвечает своим содержимым, но важно только начало
            return;
        }
        UdpAddress to;
        lock (_peers)
            if (!_peers.TryGetValue(Convert.ToHexString(packet, 12, 4), out to))
                return;
        Forwarded++;
        _socket.Send(to, packet);
    }

    public void Dispose() => _socket.Dispose();
}
