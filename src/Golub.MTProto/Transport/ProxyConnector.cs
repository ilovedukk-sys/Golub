using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Golub.MTProto
{
    /// <summary>Соединяется с дата-центром напрямую или через прокси.</summary>
    internal static class ProxyConnector
    {
        // SOCKS5: RFC 1928 и вход по имени и паролю из RFC 1929.
        private const byte SocksVersion = 5;
        private const byte SocksNoLogin = 0;
        private const byte SocksPassword = 2;
        private const byte SocksIpv4 = 1;
        private const byte SocksName = 3;
        private const byte SocksIpv6 = 4;

        /// <param name="proxy">null — напрямую.</param>
        /// <param name="now">Время по часам сервера: если часы телефона врут, прокси, который маскируется под сайт, не пустит.</param>
        /// <param name="stop">Прерывает попытку сразу: например, пользователь выбрал другой прокси.</param>
        /// <returns>Соединение, по которому уже можно передавать пакеты.</returns>
        /// <exception cref="ProxyException">Прокси ответил, но не соединил.</exception>
        /// <exception cref="TimeoutException">Сервер не ответил вовремя.</exception>
        public static async Task<PacketConnection> ConnectAsync(ClientOptions options, Proxy proxy, DataCenter dc, DateTime now, CancellationToken stop)
        {
            var giveUp = new CancellationTokenSource();
            var connecting = OpenAsync(options, proxy, dc, now, giveUp.Token);
            if (await Task.WhenAny(connecting, Task.Delay(options.Timings.ConnectTimeout, stop)).ConfigureAwait(false) == connecting)
                return await connecting.ConfigureAwait(false);
            giveUp.Cancel();
            var ignored = connecting.ContinueWith(t =>
            {
                if (t.Exception == null) // успело соединиться в последний миг
                    t.Result.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.NotOnCanceled, TaskScheduler.Default);
            stop.ThrowIfCancellationRequested();
            throw new TimeoutException("Сервер не отвечает");
        }

        private static async Task<PacketConnection> OpenAsync(ClientOptions options, Proxy proxy, DataCenter dc, DateTime now, CancellationToken giveUp)
        {
            var socket = await options.Sockets.ConnectAsync(proxy == null ? dc.Host : proxy.Host, proxy == null ? dc.Port : proxy.Port).ConfigureAwait(false);
            try
            {
                // Прокси может принять соединение и замолчать. Прервать чтение можно, только закрыв сокет.
                using (giveUp.Register(socket.Dispose))
                {
                    if (proxy == null)
                        return new PacketConnection(socket, options.Crypto);
                    if (proxy.Kind == ProxyKind.Socks5)
                    {
                        await PassSocksAsync(socket, proxy, dc).ConfigureAwait(false);
                        return new PacketConnection(socket, options.Crypto);
                    }
                    var inner = proxy.Domain == null ? socket : await TlsDisguise.OpenAsync(socket, proxy, options.Crypto, now).ConfigureAwait(false);
                    return new PacketConnection(inner, options.Crypto, proxy.Key, dc, proxy.IsPadded);
                }
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        private static async Task PassSocksAsync(ISocket socket, Proxy proxy, DataCenter dc)
        {
            var hasLogin = proxy.User != "" || proxy.Password != "";
            await WriteAsync(socket, hasLogin ? new byte[] { SocksVersion, 2, SocksNoLogin, SocksPassword } : new byte[] { SocksVersion, 1, SocksNoLogin }).ConfigureAwait(false);
            var method = await ReadAsync(socket, 2).ConfigureAwait(false);
            if (method[0] != SocksVersion)
                throw new ProxyException(ProxyError.WrongKind, "Это не прокси SOCKS5");
            if (method[1] == SocksPassword && hasLogin)
            {
                var user = Encoding.UTF8.GetBytes(proxy.User);
                var password = Encoding.UTF8.GetBytes(proxy.Password);
                await WriteAsync(socket, Bytes.Concat(new byte[] { 1, (byte)user.Length }, user, new[] { (byte)password.Length }, password)).ConfigureAwait(false);
                if ((await ReadAsync(socket, 2).ConfigureAwait(false))[1] != 0)
                    throw new ProxyException(ProxyError.WrongLogin, "Прокси не принял имя или пароль");
            }
            else if (method[1] != SocksNoLogin)
            {
                throw new ProxyException(ProxyError.WrongLogin, "Прокси требует имя и пароль");
            }

            var host = Encoding.UTF8.GetBytes(dc.Host);
            var ip = ParseIp(dc.Host);
            var port = new[] { (byte)(dc.Port >> 8), (byte)dc.Port };
            await WriteAsync(socket, Bytes.Concat(new byte[] { SocksVersion, 1, 0 },
                ip == null ? Bytes.Concat(new[] { SocksName, (byte)host.Length }, host) : Bytes.Concat(new[] { SocksIpv4 }, ip), port)).ConfigureAwait(false);
            var answer = await ReadAsync(socket, 4).ConfigureAwait(false);
            if (answer[1] != 0)
                throw new ProxyException(ProxyError.NoTelegram, "Прокси не смог соединиться с Telegram, код " + answer[1]);
            // Дальше адрес, с которого прокси соединился. Он не нужен, но прочесть его надо.
            var length = answer[3] == SocksIpv4 ? 4 : answer[3] == SocksIpv6 ? 16 : (await ReadAsync(socket, 1).ConfigureAwait(false))[0];
            await ReadAsync(socket, length + 2).ConfigureAwait(false);
        }

        private static byte[] ParseIp(string host)
        {
            var parts = host.Split('.');
            var ip = new byte[4];
            if (parts.Length != 4)
                return null;
            for (var i = 0; i < 4; i++)
                if (!byte.TryParse(parts[i], out ip[i]))
                    return null;
            return ip;
        }

        internal static Task WriteAsync(ISocket socket, byte[] data)
        {
            return socket.WriteAsync(data, 0, data.Length);
        }

        internal static async Task<byte[]> ReadAsync(ISocket socket, int count)
        {
            var buffer = new byte[count];
            for (var read = 0; read < count;)
            {
                var n = await socket.ReadAsync(buffer, read, count - read).ConfigureAwait(false);
                if (n <= 0)
                    throw new ProxyException(ProxyError.Closed, "Прокси закрыл соединение");
                read += n;
            }
            return buffer;
        }
    }
}
