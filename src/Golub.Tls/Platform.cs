using System;
using System.Threading;
using System.Threading.Tasks;

namespace Golub.Tls
{
    /// <summary>
    /// То, что зависит от телефона: сокеты и ядро TLS на C. В приложении это PhoneTls.Platform из Golub.Tls.Phone; отдельно от
    /// остального оно вынесено, чтобы всю библиотеку можно было проверять на компьютере.
    /// </summary>
    public interface ITlsPlatform
    {
        /// <summary>Открывает обычное соединение, без шифрования.</summary>
        Task<ITlsTransport> ConnectAsync(string host, int port, CancellationToken cancellation);

        /// <summary>Готовит ядро: разбирает корневые сертификаты.</summary>
        /// <param name="roots">Файл PEM.</param>
        /// <param name="protocols">Протоколы для ALPN через запятую; пустая строка — не предлагать никаких.</param>
        ITlsEngineFactory CreateFactory(byte[] roots, string protocols);
    }

    /// <summary>Соединение без шифрования.</summary>
    public interface ITlsTransport : IDisposable
    {
        /// <summary>Читает сколько есть, но хотя бы один байт.</summary>
        /// <returns>0 — сервер закрыл соединение.</returns>
        Task<int> ReadAsync(byte[] buffer, CancellationToken cancellation);

        /// <summary>Отправляет первые <paramref name="count"/> байт.</summary>
        Task WriteAsync(byte[] buffer, int count, CancellationToken cancellation);
    }

    /// <summary>Ядро с разобранными корневыми сертификатами: общее для всех соединений.</summary>
    public interface ITlsEngineFactory
    {
        /// <summary>Начинает соединение с сервером.</summary>
        /// <param name="host">Имя сервера латиницей: оно сверяется с сертификатом.</param>
        ITlsEngine Create(string host);
    }

    /// <summary>
    /// Одно соединение внутри ядра. Действия возвращают ноль и больше, если удались, или код из <see cref="TlsCode"/>. С сетью
    /// ядро само не работает: данные ему отдают в Feed и забирают в Take. Сразу из нескольких потоков обращаться нельзя.
    /// </summary>
    public interface ITlsEngine : IDisposable
    {
        /// <summary>Рукопожатие. 0 — соединение установлено, сертификат проверен.</summary>
        int Handshake();

        /// <summary>Читает расшифрованное, не больше <paramref name="count"/> байт.</summary>
        int Read(byte[] buffer, int count);

        /// <summary>Шифрует первые <paramref name="count"/> байт. Возвращает, сколько принято.</summary>
        int Write(byte[] buffer, int count);

        /// <summary>Сообщает серверу, что данных больше не будет.</summary>
        int Close();

        /// <summary>Отдаёт ядру данные из сети, начиная с <paramref name="offset"/>. Возвращает, сколько принято; 0 байт — конец связи.</summary>
        int Feed(byte[] data, int offset, int count);

        /// <summary>Забирает данные для сети. 0 — отправлять нечего.</summary>
        int Take(byte[] buffer);

        /// <summary>Что не так с сертификатом: число из golub_tls.h, 0 — всё в порядке.</summary>
        int CertificateProblem { get; }

        /// <summary>Версия TLS.</summary>
        string Version { get; }

        /// <summary>Набор шифров.</summary>
        string CipherSuite { get; }

        /// <summary>Что выбрал сервер через ALPN; null — ничего.</summary>
        string ApplicationProtocol { get; }

        /// <summary>Описание кода ошибки для журнала.</summary>
        string Describe(int code);
    }

    /// <summary>Коды ядра: те же, что в golub_tls.h. Остальные отрицательные числа — ошибки Mbed TLS.</summary>
    public static class TlsCode
    {
        /// <summary>Нужны данные от сервера.</summary>
        public const int WantRead = -1;

        /// <summary>Нужно отправить накопленное и повторить.</summary>
        public const int WantWrite = -2;

        /// <summary>Сервер закончил передачу, как положено.</summary>
        public const int Closed = -3;

        /// <summary>Связь оборвалась.</summary>
        public const int Truncated = -4;
    }
}
