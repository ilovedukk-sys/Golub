using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Golub.MTProto
{
    public enum ProxyKind
    {
        Socks5,

        /// <summary>Прокси самого Telegram: переписку он прочесть не может.</summary>
        MtProto,
    }

    /// <summary>
    /// Прокси. Записывается той же ссылкой, которой ими делятся в Telegram: https://core.telegram.org/api/links#mtproxy-links
    /// </summary>
    public sealed class Proxy : IEquatable<Proxy>
    {
        private const int KeySize = 16;
        private const byte PaddedMark = 0xdd;
        private const byte TlsMark = 0xee;

        private Proxy()
        {
        }

        public ProxyKind Kind { get; private set; }
        public string Host { get; private set; }
        public int Port { get; private set; }

        /// <summary>Для SOCKS5; пустая строка — без входа.</summary>
        public string User { get; private set; } = "";
        public string Password { get; private set; } = "";

        /// <summary>Для MTProto, в том виде, в котором его дали.</summary>
        public string Secret { get; private set; } = "";

        /// <summary>Ключ прокси MTProto, 16 байт.</summary>
        internal byte[] Key { get; private set; }

        /// <summary>Прокси просит скрывать длину пакетов.</summary>
        internal bool IsPadded { get; private set; }

        /// <summary>Под какой сайт маскируется соединение; null — маскировки нет.</summary>
        internal string Domain { get; private set; }

        /// <exception cref="FormatException">Адрес или данные для входа написаны неверно.</exception>
        public static Proxy Socks5(string host, int port, string user = "", string password = "")
        {
            // Протокол отводит на имя и пароль по одному байту длины.
            if (Encoding.UTF8.GetByteCount(user) > 255 || Encoding.UTF8.GetByteCount(password) > 255)
                throw new FormatException("Слишком длинное имя или пароль");
            return new Proxy { Kind = ProxyKind.Socks5, Host = CheckHost(host), Port = CheckPort(port), User = user, Password = password };
        }

        /// <param name="secret">Шестнадцатеричный или base64.</param>
        /// <exception cref="FormatException">Адрес или секрет написан неверно.</exception>
        public static Proxy MtProto(string host, int port, string secret)
        {
            var bytes = Decode(secret.Trim());
            var proxy = new Proxy { Kind = ProxyKind.MtProto, Host = CheckHost(host), Port = CheckPort(port), Secret = secret.Trim() };
            if (bytes.Length == KeySize)
            {
                proxy.Key = bytes;
                return proxy;
            }
            if (bytes.Length <= KeySize || bytes[0] != PaddedMark && bytes[0] != TlsMark || bytes[0] == PaddedMark && bytes.Length != KeySize + 1)
                throw new FormatException("Неверный секрет");
            proxy.IsPadded = true;
            proxy.Key = Bytes.Slice(bytes, 1, KeySize);
            if (bytes[0] == TlsMark)
            {
                proxy.Domain = Encoding.UTF8.GetString(bytes, KeySize + 1, bytes.Length - KeySize - 1);
                if (proxy.Domain == "" || proxy.Domain.Length > 182 || proxy.Domain.Any(c => c <= ' ' || c > '~'))
                    throw new FormatException("Неверный секрет");
            }
            return proxy;
        }

        /// <summary>Понимает tg://proxy, tg://socks и такие же ссылки на t.me.</summary>
        /// <returns>null, если это ссылка на что-то другое или в ней ошибка.</returns>
        public static Proxy Parse(string link)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(link))
                return null;
            link = link.Trim();
            if (!Uri.TryCreate(link.Contains("://") ? link : "https://" + link, UriKind.Absolute, out uri))
                return null;
            string command;
            if (uri.Scheme == "tg")
                command = uri.Host;
            else if ((uri.Scheme == "http" || uri.Scheme == "https") && (uri.Host == "t.me" || uri.Host == "telegram.me" || uri.Host == "www.t.me"))
                command = uri.AbsolutePath.Trim('/');
            else
                return null;
            var values = new Dictionary<string, string>();
            foreach (var pair in uri.Query.TrimStart('?').Split('&'))
            {
                var at = pair.IndexOf('=');
                if (at > 0)
                    values[pair.Substring(0, at)] = Uri.UnescapeDataString(pair.Substring(at + 1));
            }
            Func<string, string> get = key => values.ContainsKey(key) ? values[key] : "";
            int port;
            if (!int.TryParse(get("port"), NumberStyles.None, CultureInfo.InvariantCulture, out port))
                return null;
            try
            {
                return command == "proxy" ? MtProto(get("server"), port, get("secret")) : command == "socks" ? Socks5(get("server"), port, get("user"), get("pass")) : null;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// <summary>Ссылка, которой можно поделиться.</summary>
        public string ToLink()
        {
            var link = "https://t.me/" + (Kind == ProxyKind.MtProto ? "proxy" : "socks") + "?server=" + Uri.EscapeDataString(Host) + "&port=" + Port;
            return Kind == ProxyKind.MtProto ? link + "&secret=" + Uri.EscapeDataString(Secret)
                : User == "" ? link : link + "&user=" + Uri.EscapeDataString(User) + "&pass=" + Uri.EscapeDataString(Password);
        }

        private static string CheckHost(string host)
        {
            host = host.Trim();
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
                throw new FormatException("Неверный адрес");
            return host;
        }

        private static int CheckPort(int port)
        {
            if (port < 1 || port > 65535)
                throw new FormatException("Неверный порт");
            return port;
        }

        private static byte[] Decode(string secret)
        {
            if (secret.Length >= 2 * KeySize && secret.Length % 2 == 0 && secret.All(c => "0123456789abcdefABCDEF".IndexOf(c) >= 0))
                return Hex.Parse(secret);
            var text = secret.Replace('-', '+').Replace('_', '/').TrimEnd('=');
            return Convert.FromBase64String(text + new string('=', (4 - text.Length % 4) % 4)); // при ошибке тоже FormatException
        }

        public bool Equals(Proxy other)
        {
            return other != null && ToLink() == other.ToLink();
        }

        public override bool Equals(object other)
        {
            return Equals(other as Proxy);
        }

        public override int GetHashCode()
        {
            return ToLink().GetHashCode();
        }

        public override string ToString()
        {
            return Host + ":" + Port;
        }
    }
}
