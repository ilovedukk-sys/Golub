using System;
using Golub.TL.Api;

namespace Golub.Client
{
    /// <summary>Что нужно от пользователя, чтобы продолжить вход. Интерфейс показывает экран по типу шага.</summary>
    public abstract class LoginStep
    {
    }

    /// <summary>Нужен код. Ввести: <see cref="LoginFlow.CheckCodeAsync"/>.</summary>
    public sealed class CodeStep : LoginStep
    {
        internal CodeStep(CodeKind kind, int length, string hint, CodeKind? next, int timeout)
        {
            Kind = kind;
            Length = length;
            Hint = hint;
            Next = next;
            Timeout = TimeSpan.FromSeconds(timeout);
        }

        public CodeKind Kind { get; }

        /// <summary>Длина кода; 0 — неизвестна.</summary>
        public int Length { get; }

        /// <summary>Подсказка: адрес почты, начало номера, начало слова или ссылка — смотря по <see cref="Kind"/>.</summary>
        public string Hint { get; }

        /// <summary>Как придёт следующий код, если запросить его (<see cref="LoginFlow.ResendCodeAsync"/>).</summary>
        public CodeKind? Next { get; }

        /// <summary>Через сколько можно запросить следующий код.</summary>
        public TimeSpan Timeout { get; }
    }

    public enum CodeKind
    {
        /// <summary>Сообщение в Telegram на других устройствах.</summary>
        App,
        Sms,

        /// <summary>Код продиктует робот по телефону.</summary>
        Call,

        /// <summary>Код — сам номер, с которого поступит звонок.</summary>
        FlashCall,

        /// <summary>Код — последние цифры номера, с которого поступит звонок.</summary>
        MissedCall,
        Email,

        /// <summary>Код показан на сайте fragment.com.</summary>
        Fragment,

        /// <summary>Код — слово из SMS.</summary>
        SmsWord,

        /// <summary>Код — фраза из SMS.</summary>
        SmsPhrase,

        /// <summary>SMS только для официальных приложений: сюда код не придёт, нужно запросить следующий.</summary>
        Unavailable,
    }

    /// <summary>Сервер требует привязать к аккаунту почту. Указать адрес: <see cref="LoginFlow.SetEmailAsync"/>.</summary>
    public sealed class EmailStep : LoginStep
    {
    }

    /// <summary>На новую почту отправлен код. Ввести: <see cref="LoginFlow.CheckEmailCodeAsync"/>.</summary>
    public sealed class EmailCodeStep : LoginStep
    {
        internal EmailCodeStep(string pattern, int length)
        {
            Pattern = pattern;
            Length = length;
        }

        /// <summary>Адрес, часть которого скрыта звёздочками.</summary>
        public string Pattern { get; }

        public int Length { get; }
    }

    /// <summary>Нужен облачный пароль. Ввести: <see cref="LoginFlow.CheckPasswordAsync"/>.</summary>
    public sealed class PasswordStep : LoginStep
    {
        internal PasswordStep(string hint, bool hasRecovery)
        {
            Hint = hint;
            HasRecovery = hasRecovery;
        }

        /// <summary>Подсказка, которую пользователь придумал сам; null — её нет.</summary>
        public string Hint { get; }

        /// <summary>К аккаунту привязана почта для восстановления пароля.</summary>
        public bool HasRecovery { get; }
    }

    /// <summary>Вход выполнен.</summary>
    public sealed class LoggedInStep : LoginStep
    {
        internal LoggedInStep(User self)
        {
            Self = self;
        }

        public User Self { get; }
    }

    /// <summary>Войти этим способом нельзя.</summary>
    public sealed class LoginImpossibleStep : LoginStep
    {
        internal LoginImpossibleStep(LoginProblem problem)
        {
            Problem = problem;
        }

        public LoginProblem Problem { get; }
    }

    public enum LoginProblem
    {
        /// <summary>Аккаунта с этим номером нет. Регистрация доступна только в официальных приложениях.</summary>
        NotRegistered,

        /// <summary>За SMS в этой стране нужно заплатить, а это умеют только официальные приложения.</summary>
        PaymentRequired,
    }
}
