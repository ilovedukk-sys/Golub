using System;

namespace Golub.MTProto
{
    /// <summary>Интервалы сессии. Меняются только в тестах, чтобы не ждать.</summary>
    internal sealed class MtpTimings
    {
        /// <summary>Сколько ждать соединения и каждого ответа при создании ключа.</summary>
        public TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);

        /// <summary>Первая пауза перед переподключением; дальше она удваивается.</summary>
        public TimeSpan MinReconnectDelay = TimeSpan.FromSeconds(1);

        public TimeSpan MaxReconnectDelay = TimeSpan.FromSeconds(30);

        /// <summary>Сколько подтверждение ждёт попутного пакета.</summary>
        public TimeSpan AckDelay = TimeSpan.FromSeconds(1);

        public TimeSpan PingInterval = TimeSpan.FromSeconds(60);

        /// <summary>Сколько соединение для файлов остаётся открытым без запросов.</summary>
        public TimeSpan FilesIdle = TimeSpan.FromSeconds(15);

        /// <summary>Сколько тишины при неотвеченных запросах или пинге считается обрывом.</summary>
        public TimeSpan SilenceTimeout = TimeSpan.FromSeconds(12);
    }
}
