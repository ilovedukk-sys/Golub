using System;

namespace Golub.MTProto
{
    public enum ProxyError
    {
        /// <summary>По этому адресу что-то другое.</summary>
        WrongKind,

        /// <summary>Нужны имя и пароль или они не подошли.</summary>
        WrongLogin,
        WrongSecret,

        /// <summary>Сам прокси работает, но до Telegram не достаёт.</summary>
        NoTelegram,
        Closed,
    }

    /// <summary>Прокси ответил, но соединения не получилось.</summary>
    public sealed class ProxyException : Exception
    {
        internal ProxyException(ProxyError reason, string message) : base(message)
        {
            Reason = reason;
        }

        public ProxyError Reason { get; }
    }
}
