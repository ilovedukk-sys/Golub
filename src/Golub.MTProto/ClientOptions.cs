using System;

namespace Golub.MTProto
{
    /// <summary>Сведения о приложении для initConnection и платформенные части клиента.</summary>
    public sealed class ClientOptions
    {
        /// <summary>Выдаётся на my.telegram.org.</summary>
        public int ApiId;

        public string DeviceModel;
        public string SystemVersion;
        public string AppVersion;

        /// <summary>Язык системы и приложения, например «ru».</summary>
        public string SystemLanguage;
        public string Language;

        public ISocketFactory Sockets;

        /// <summary>null — соединяться напрямую. Меняется и на ходу: <see cref="MtpClient.Proxy"/>.</summary>
        public Proxy Proxy;
        public ICrypto Crypto;
        public IDcStateStore Store;

        /// <summary>Тестовые серверы: отдельные аккаунты, не связанные с настоящими.</summary>
        public bool IsTest;

        /// <summary>Сколько всего клиент сам ждёт при FLOOD_WAIT. Более долгое ожидание должен увидеть пользователь.</summary>
        public TimeSpan MaxFloodWait = TimeSpan.FromSeconds(10);

        internal MtpTimings Timings = new MtpTimings();
        internal Func<DateTime> UtcNow = () => DateTime.UtcNow;
        internal RsaKey ServerKey;

        /// <summary>Пауза перед повтором после внутренней ошибки сервера.</summary>
        internal TimeSpan RetryDelay = TimeSpan.FromSeconds(1);
    }
}
