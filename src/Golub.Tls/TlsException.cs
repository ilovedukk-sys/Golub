using System;
using System.IO;

namespace Golub.Tls
{
    /// <summary>Почему не вышло соединиться или передать данные.</summary>
    public enum TlsError
    {
        /// <summary>Сервер недоступен: нет сети, нет такого имени, никто не отвечает.</summary>
        ConnectionFailed,

        /// <summary>Сервер слишком долго молчит.</summary>
        Timeout,

        /// <summary>Связь оборвалась посреди передачи: полученное может быть неполным.</summary>
        ConnectionLost,

        /// <summary>Сертификат выдал неизвестный центр, или сервер подписал его себе сам.</summary>
        UntrustedCertificate,

        /// <summary>Сертификат выдан на другое имя.</summary>
        WrongHost,

        /// <summary>Срок сертификата истёк. То же бывает, если часы телефона спешат.</summary>
        CertificateExpired,

        /// <summary>Срок сертификата ещё не начался. Чаще всего это значит, что часы телефона отстают.</summary>
        CertificateNotYetValid,

        /// <summary>Сертификат не годится: слабый ключ, устаревшая подпись или другое назначение.</summary>
        BadCertificate,

        /// <summary>Не удалось договориться: сервер не знает TLS 1.2 и 1.3 или наших шифров либо отвечает не по правилам.</summary>
        ProtocolError,
    }

    /// <summary>Защищённое соединение не удалось. Причина для программы — в <see cref="Error"/>, для журнала — в тексте.</summary>
    public sealed class TlsException : IOException
    {
        /// <summary>Создаёт исключение.</summary>
        /// <param name="error">Причина.</param>
        /// <param name="message">Подробности для журнала.</param>
        /// <param name="inner">Исходная ошибка, если она есть.</param>
        public TlsException(TlsError error, string message, Exception inner = null)
            : base(message, inner)
        {
            Error = error;
        }

        /// <summary>Причина.</summary>
        public TlsError Error { get; }
    }
}
