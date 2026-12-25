using System;

namespace Golub.Tls
{
    /// <summary>Настройки соединений. Отключить проверку сертификата нельзя: такой настройки намеренно нет.</summary>
    public sealed class TlsOptions
    {
        /// <summary>
        /// Корневые сертификаты: содержимое файла PEM. null — набор Mozilla, вложенный в библиотеку. Свой набор заменяет его
        /// целиком.
        /// </summary>
        public byte[] Roots { get; set; }

        /// <summary>Сколько ждать соединения вместе с рукопожатием TLS.</summary>
        public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>Сколько сервер может молчать, когда соединение уже есть.</summary>
        public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(60);

        /// <summary>Какие протоколы предложить серверу (ALPN), через запятую, например «http/1.1». null — не предлагать.</summary>
        public string ApplicationProtocols { get; set; }
    }

    /// <summary>Сведения об установленном соединении.</summary>
    public sealed class TlsConnectionInfo
    {
        internal TlsConnectionInfo(string host, int port, ITlsEngine engine, TimeSpan connectTime, TimeSpan handshakeTime)
        {
            Host = host;
            Port = port;
            Version = engine.Version;
            CipherSuite = engine.CipherSuite;
            ApplicationProtocol = engine.ApplicationProtocol;
            ConnectTime = connectTime;
            HandshakeTime = handshakeTime;
        }

        /// <summary>Имя сервера.</summary>
        public string Host { get; }

        /// <summary>Порт.</summary>
        public int Port { get; }

        /// <summary>Версия протокола: TLSv1.2 или TLSv1.3.</summary>
        public string Version { get; }

        /// <summary>Набор шифров.</summary>
        public string CipherSuite { get; }

        /// <summary>Протокол, который выбрал сервер (ALPN); null — никакой.</summary>
        public string ApplicationProtocol { get; }

        /// <summary>Сколько заняло обычное соединение, без TLS.</summary>
        public TimeSpan ConnectTime { get; }

        /// <summary>Сколько заняло рукопожатие TLS вместе с проверкой сертификата.</summary>
        public TimeSpan HandshakeTime { get; }
    }
}
