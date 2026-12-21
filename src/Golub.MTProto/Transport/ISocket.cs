using System;
using System.Threading.Tasks;

namespace Golub.MTProto
{
    /// <summary>TCP-соединение. На телефоне — StreamSocket. Dispose прерывает незавершённые операции.</summary>
    public interface ISocket : IDisposable
    {
        /// <returns>Число прочитанных байт; 0 — соединение закрыто.</returns>
        Task<int> ReadAsync(byte[] buffer, int offset, int count);

        Task WriteAsync(byte[] buffer, int offset, int count);
    }

    public interface ISocketFactory
    {
        Task<ISocket> ConnectAsync(string host, int port);
    }
}
