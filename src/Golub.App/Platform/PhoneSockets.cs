using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Golub.MTProto;
using Windows.Networking;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace Golub.App
{
    internal sealed class PhoneSockets : ISocketFactory
    {
        public async Task<ISocket> ConnectAsync(string host, int port)
        {
            var socket = new StreamSocket();
            try
            {
                socket.Control.NoDelay = true;
                await socket.ConnectAsync(new HostName(host), port.ToString()).AsTask().ConfigureAwait(false);
                return new PhoneSocket(socket);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        private sealed class PhoneSocket : ISocket
        {
            private readonly StreamSocket _socket;

            public PhoneSocket(StreamSocket socket)
            {
                _socket = socket;
            }

            public async Task<int> ReadAsync(byte[] buffer, int offset, int count)
            {
                var target = buffer.AsBuffer(offset, 0, count);
                var read = await _socket.InputStream.ReadAsync(target, (uint)count, InputStreamOptions.Partial).AsTask().ConfigureAwait(false);
                // Система вправе вернуть данные в другом буфере.
                if (!read.IsSameData(target))
                    read.CopyTo(0, buffer, offset, (int)read.Length);
                return (int)read.Length;
            }

            public async Task WriteAsync(byte[] buffer, int offset, int count)
            {
                await _socket.OutputStream.WriteAsync(buffer.AsBuffer(offset, count)).AsTask().ConfigureAwait(false);
            }

            public void Dispose()
            {
                _socket.Dispose();
            }
        }
    }
}
