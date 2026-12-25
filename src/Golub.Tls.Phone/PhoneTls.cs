using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Golub.Tls.Native;
using Windows.Networking;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace Golub.Tls
{
    /// <summary>Golub.Tls на телефоне: StreamSocket и ядро на C.</summary>
    public static class PhoneTls
    {
        /// <summary>Передайте это в TlsHttpHandler или TlsClient.</summary>
        public static ITlsPlatform Platform { get; } = new PhonePlatform();

        private sealed class PhonePlatform : ITlsPlatform
        {
            public async Task<ITlsTransport> ConnectAsync(string host, int port, CancellationToken cancellation)
            {
                var socket = new StreamSocket();
                try
                {
                    socket.Control.NoDelay = true;
                    await socket.ConnectAsync(new HostName(host), port.ToString()).AsTask(cancellation).ConfigureAwait(false);
                    return new Transport(socket);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }

            public ITlsEngineFactory CreateFactory(byte[] roots, string protocols)
            {
                try
                {
                    return new Factory(new TlsCore(roots, protocols));
                }
                catch (Exception e)
                {
                    throw new TlsException(TlsError.ProtocolError, "The root certificates cannot be read. " + e.Message, e);
                }
            }
        }

        private sealed class Transport : ITlsTransport
        {
            private readonly StreamSocket _socket;

            public Transport(StreamSocket socket)
            {
                _socket = socket;
            }

            public async Task<int> ReadAsync(byte[] buffer, CancellationToken cancellation)
            {
                var target = buffer.AsBuffer(0, 0, buffer.Length);
                var read = await _socket.InputStream.ReadAsync(target, (uint)buffer.Length, InputStreamOptions.Partial).AsTask(cancellation).ConfigureAwait(false);
                // Система вправе вернуть данные в другом буфере.
                if (!read.IsSameData(target))
                    read.CopyTo(0, buffer, 0, (int)read.Length);
                return (int)read.Length;
            }

            public async Task WriteAsync(byte[] buffer, int count, CancellationToken cancellation)
            {
                await _socket.OutputStream.WriteAsync(buffer.AsBuffer(0, count)).AsTask(cancellation).ConfigureAwait(false);
            }

            public void Dispose()
            {
                _socket.Dispose();
            }
        }

        private sealed class Factory : ITlsEngineFactory
        {
            private readonly TlsCore _core;

            public Factory(TlsCore core)
            {
                _core = core;
            }

            public ITlsEngine Create(string host)
            {
                return new Engine(_core.Connect(host));
            }
        }

        private sealed class Engine : ITlsEngine
        {
            private readonly TlsSession _session;

            public Engine(TlsSession session)
            {
                _session = session;
            }

            public int CertificateProblem
            {
                get { return _session.CertificateProblem; }
            }

            public string Version
            {
                get { return _session.Version; }
            }

            public string CipherSuite
            {
                get { return _session.CipherSuite; }
            }

            public string ApplicationProtocol
            {
                get
                {
                    // Пустых ссылок на строки в WinRT не бывает.
                    var protocol = _session.ApplicationProtocol;
                    return protocol.Length == 0 ? null : protocol;
                }
            }

            public int Handshake()
            {
                return _session.Handshake();
            }

            public int Read(byte[] buffer, int count)
            {
                return _session.Read(buffer, count);
            }

            public int Write(byte[] buffer, int count)
            {
                return _session.Write(buffer, count);
            }

            public int Close()
            {
                return _session.Close();
            }

            public int Feed(byte[] data, int offset, int count)
            {
                return _session.Feed(data, offset, count);
            }

            public int Take(byte[] buffer)
            {
                return _session.Take(buffer);
            }

            public string Describe(int code)
            {
                return TlsCore.Describe(code);
            }

            public void Dispose()
            {
                _session.Dispose();
            }
        }
    }
}
