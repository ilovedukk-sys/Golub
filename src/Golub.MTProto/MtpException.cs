using System;

namespace Golub.MTProto
{
    /// <summary>
    /// Ответ сервера не прошёл обязательную проверку. Данные из него использовать нельзя,
    /// соединение нужно закрыть: https://core.telegram.org/mtproto/security_guidelines
    /// </summary>
    public sealed class MtpSecurityException : Exception
    {
        public MtpSecurityException(string message) : base(message)
        {
        }

        internal static void Check(bool condition, string message)
        {
            if (!condition)
                throw new MtpSecurityException(message);
        }
    }

    /// <summary>Соединение закрыто или сервер прислал код ошибки транспорта.</summary>
    public sealed class MtpTransportException : Exception
    {
        /// <summary>Сервер не знает этот ключ авторизации, или запрос рукопожатия неверен.</summary>
        public const int KeyNotFound = -404;

        /// <summary>Слишком много соединений с одного адреса.</summary>
        public const int Flood = -429;

        public MtpTransportException(string message, int code = 0) : base(message)
        {
            Code = code;
        }

        public int Code { get; }
    }

    /// <summary>Сервер больше не принимает ключ авторизации: нужно войти в аккаунт заново.</summary>
    public sealed class AuthKeyLostException : Exception
    {
        public AuthKeyLostException() : base("Сервер не принимает ключ авторизации")
        {
        }
    }

    /// <summary>Метод API вернул ошибку, например FLOOD_WAIT_30 или PHONE_CODE_INVALID.</summary>
    public sealed class RpcException : Exception
    {
        public RpcException(int code, string error) : base(code + " " + error)
        {
            Code = code;
            Error = error;
            Type = error;
            var underscore = error.LastIndexOf('_');
            int parameter;
            if (underscore > 0 && int.TryParse(error.Substring(underscore + 1), out parameter))
            {
                Type = error.Substring(0, underscore);
                Parameter = parameter;
            }
        }

        public int Code { get; }

        /// <summary>Текст ошибки целиком: FLOOD_WAIT_30.</summary>
        public string Error { get; }

        /// <summary>Ошибка без числа на конце: FLOOD_WAIT.</summary>
        public string Type { get; }

        /// <summary>Число на конце: секунды ожидания, номер дата-центра.</summary>
        public int Parameter { get; }
    }
}
