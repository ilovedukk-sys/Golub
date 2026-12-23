// Звонит (или отвечает) через Golub.Calls. Служебные пакеты идут через стандартный ввод и вывод: run.py передаёт их ntgcalls.
// Аргументы: ключ в hex, out|in, direct|relay, свой адрес, секунды, затем посредники «номер;адрес;порт;метка в hex».
using System.Net;
using System.Net.Sockets;
using Golub.Calls;

const int Rate = 48000, Step = Rate / 50;
var key = Convert.FromHexString(args[0]);
var relays = args[5..].Select(a => a.Split(';')).Select(p => new Reflector(int.Parse(p[0]), new UdpAddress(p[1], int.Parse(p[2])), Convert.FromHexString(p[3]))).ToArray();
var output = Console.Out;
void Say(string line)
{
    lock (output)
    {
        output.WriteLine(line);
        output.Flush();
    }
}

using var call = new CallSession(new CallOptions { Key = key, IsOutgoing = args[1] == "out", IsDirectAllowed = args[2] == "direct", Reflectors = relays }, new LocalSocket(args[3]),
    packet => Say("S " + Convert.ToHexString(packet)));
call.StateChanged += state => Say("состояние " + state + (call.Error == null ? "" : " " + call.Error.ToString().Replace("\n", " ")));
call.RemoteMuted += isMuted => Say("собеседник без звука: " + isMuted);
call.Start();
_ = Task.Run(() =>
{
    while (Console.ReadLine() is { } line)
        call.ReceiveSignal(Convert.FromHexString(line));
});

var heard = new List<short>();
var clock = System.Diagnostics.Stopwatch.StartNew();
for (var i = 0; clock.Elapsed.TotalSeconds < double.Parse(args[4]); i++)
{
    call.Capture([.. Enumerable.Range(i * Step, Step).Select(n => (short)(8000 * Math.Sin(2 * Math.PI * 440 * n / Rate)))], Step, Rate);
    var buffer = new short[Step];
    call.Play(buffer, Step, Rate);
    heard.AddRange(buffer);
    var wait = (i + 1) * 20 - clock.ElapsedMilliseconds;
    if (wait > 0)
        await Task.Delay((int)wait);
}
double re = 0, im = 0, all = 1e-9;
var last = heard.TakeLast(Rate * 2).ToArray();
for (var i = 0; i < last.Length; i++)
{
    re += last[i] * Math.Cos(2 * Math.PI * 700 * i / Rate);
    im += last[i] * Math.Sin(2 * Math.PI * 700 * i / Rate);
    all += (double)last[i] * last[i];
}
Say($"мы слышим 700 Гц: {2 * (re * re + im * im) / last.Length / all:0.00}, громкость {Math.Sqrt(all / last.Length):0}");
Say("связь: " + call.State + ", " + call.Quality);

/// <summary>Сокет на одном из адресов этой машины.</summary>
sealed class LocalSocket : IUdpSocket
{
    readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    readonly string _ip;

    public LocalSocket(string ip)
    {
        _ip = ip;
        _socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        _ = Task.Run(async () =>
        {
            var buffer = new byte[2000];
            while (true)
            {
                var got = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0));
                var from = (IPEndPoint)got.RemoteEndPoint;
                Received?.Invoke(new UdpAddress(from.Address.ToString(), from.Port), buffer[..got.ReceivedBytes]);
            }
        });
    }

    public int LocalPort => ((IPEndPoint)_socket.LocalEndPoint!).Port;
    public string[] LocalIps => [_ip];
    public event Action<UdpAddress, byte[]>? Received;
    public void Send(UdpAddress to, byte[] data) => _socket.SendTo(data, new IPEndPoint(IPAddress.Parse(to.Ip), to.Port));
    public void Dispose() => _socket.Dispose();
}
