using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Golub.Calls;
using Windows.Networking;
using Windows.Networking.Connectivity;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace Golub.App
{
    /// <summary>Сокет UDP для звонков.</summary>
    internal sealed class PhoneUdpSocket : IUdpSocket
    {
        // Если сеть не успевает, старый звук уже никому не нужен.
        private const int MaxQueue = 100;

        private readonly DatagramSocket _socket = new DatagramSocket();
        private readonly Queue<KeyValuePair<UdpAddress, byte[]>> _queue = new Queue<KeyValuePair<UdpAddress, byte[]>>();
        private readonly Dictionary<UdpAddress, IOutputStream> _streams = new Dictionary<UdpAddress, IOutputStream>();
        private string[] _ips = new string[0];
        private bool _isReady;
        private bool _isSending;
        private bool _isClosed;

        public PhoneUdpSocket()
        {
            _socket.Control.QualityOfService = SocketQualityOfService.LowLatency;
            _socket.MessageReceived += OnMessage;
            Bind();
        }

        /// <summary>0, пока система не выдала порт.</summary>
        public int LocalPort { get; private set; }

        /// <summary>Пусто, пока порта нет: сообщать собеседнику ещё нечего.</summary>
        public string[] LocalIps
        {
            get { return _ips; }
        }

        public event Action<UdpAddress, byte[]> Received;

        private async void Bind()
        {
            try
            {
                await _socket.BindServiceNameAsync("");
                LocalPort = int.Parse(_socket.Information.LocalPort);
                _ips = NetworkInformation.GetHostNames().Where(name => name.Type == HostNameType.Ipv4).Select(name => name.CanonicalName).ToArray();
                lock (_queue)
                    _isReady = true;
                SendAll();
            }
            catch (Exception)
            {
                // Без сокета разговор сам сообщит, что соединиться не удалось.
            }
        }

        public void Send(UdpAddress to, byte[] data)
        {
            lock (_queue)
            {
                if (_isClosed || _queue.Count >= MaxQueue)
                    return;
                _queue.Enqueue(new KeyValuePair<UdpAddress, byte[]>(to, data));
            }
            SendAll();
        }

        // Пакеты уходят по одному: писать в один поток одновременно нельзя.
        private async void SendAll()
        {
            lock (_queue)
            {
                if (_isSending || !_isReady)
                    return;
                _isSending = true;
            }
            while (true)
            {
                KeyValuePair<UdpAddress, byte[]> next;
                lock (_queue)
                {
                    if (_queue.Count == 0 || _isClosed)
                    {
                        _isSending = false;
                        return;
                    }
                    next = _queue.Dequeue();
                }
                try
                {
                    IOutputStream stream;
                    if (!_streams.TryGetValue(next.Key, out stream))
                        _streams[next.Key] = stream = await _socket.GetOutputStreamAsync(new HostName(next.Key.Ip), next.Key.Port.ToString());
                    await stream.WriteAsync(next.Value.AsBuffer());
                }
                catch (Exception)
                {
                    _streams.Remove(next.Key); // сети может не быть; следующий пакет попробует снова
                }
            }
        }

        private void OnMessage(DatagramSocket sender, DatagramSocketMessageReceivedEventArgs e)
        {
            try
            {
                var reader = e.GetDataReader();
                var data = new byte[reader.UnconsumedBufferLength];
                reader.ReadBytes(data);
                Received?.Invoke(new UdpAddress(e.RemoteAddress.CanonicalName, int.Parse(e.RemotePort)), data);
            }
            catch (Exception)
            {
                // Так система сообщает, что наш прошлый пакет не дошёл.
            }
        }

        public void Dispose()
        {
            lock (_queue)
            {
                _isClosed = true;
                _queue.Clear();
            }
            _socket.Dispose();
        }
    }
}
