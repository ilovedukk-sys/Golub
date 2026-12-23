using System;
using System.Globalization;
using System.Linq;

namespace Golub.Calls
{
    /// <summary>Адрес IPv4 и порт.</summary>
    public sealed class UdpAddress : IEquatable<UdpAddress>
    {
        public UdpAddress(string ip, int port)
        {
            Ip = ip;
            Port = port;
        }

        public string Ip { get; }
        public int Port { get; }

        /// <summary>Это адрес IPv4, а не имя или IPv6.</summary>
        internal static bool IsIp(string text)
        {
            var parts = text.Split('.');
            byte part;
            return parts.Length == 4 && parts.All(p => byte.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out part));
        }

        internal uint ToNumber()
        {
            return Ip.Split('.').Aggregate(0u, (number, part) => number << 8 | byte.Parse(part, CultureInfo.InvariantCulture));
        }

        public bool Equals(UdpAddress other)
        {
            return other != null && other.Port == Port && other.Ip == Ip;
        }

        public override bool Equals(object other)
        {
            return Equals(other as UdpAddress);
        }

        public override int GetHashCode()
        {
            return Ip.GetHashCode() ^ Port;
        }

        public override string ToString()
        {
            return Ip + ":" + Port;
        }
    }

    /// <summary>Сокет UDP. На телефоне и на компьютере он устроен по-разному.</summary>
    public interface IUdpSocket : IDisposable
    {
        int LocalPort { get; }

        /// <summary>Свои адреса IPv4 в местных сетях.</summary>
        string[] LocalIps { get; }

        /// <summary>Пришёл пакет: откуда и что. Вызывается в любом потоке.</summary>
        event Action<UdpAddress, byte[]> Received;

        /// <summary>Отправляет пакет, не дожидаясь результата. Ошибки не важны: UDP и так ничего не обещает.</summary>
        void Send(UdpAddress to, byte[] data);
    }
}
