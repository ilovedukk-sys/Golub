using Golub.Client;

namespace Golub.Screens
{
    public static partial class Texts
    {
        /// <summary>Где искать код входа.</summary>
        public static string Describe(CodeStep code)
        {
            var length = code.Length == 0 ? "" : T(", цифр: ", ", digits: ") + code.Length;
            switch (code.Kind)
            {
                case CodeKind.App:
                    return T("Код отправлен в Telegram на другом устройстве", "The code was sent to Telegram on your other device") + length;
                case CodeKind.Sms:
                    return T("Код отправлен в SMS", "The code was sent by SMS") + length;
                case CodeKind.Call:
                    return T("Код продиктуют по телефону", "The code will be dictated in a phone call") + length;
                case CodeKind.FlashCall:
                    return T("Сейчас позвонят. Код — весь номер звонящего, он выглядит так: ", "You will get a call. The code is the whole number of the caller, it looks like ") + code.Hint;
                case CodeKind.MissedCall:
                    return T("Сейчас позвонят с номера " + code.Hint + "… Код — его последние цифры",
                        "You will get a call from " + code.Hint + "… The code is the last digits of that number") + length;
                case CodeKind.Email:
                    return T("Код отправлен на почту ", "The code was sent to ") + code.Hint + length;
                case CodeKind.Fragment:
                    return T("Код показан на ", "The code is shown at ") + code.Hint;
                case CodeKind.SmsWord:
                    return T("Код — слово из SMS, начинается с «" + code.Hint + "»", "The code is a word from the SMS, it starts with “" + code.Hint + "”");
                case CodeKind.SmsPhrase:
                    return T("Код — фраза из SMS, начинается с «" + code.Hint + "»", "The code is a phrase from the SMS, it starts with “" + code.Hint + "”");
                default:
                    return T("Сервер выбрал способ, доступный только официальным приложениям. Запросите код другим способом",
                        "The server chose a way that only official apps can use. Request the code another way");
            }
        }

        internal static string PhoneTitle { get { return T("номер телефона", "phone number"); } }
        internal static string PhoneExplanation { get { return T("Введите номер с кодом страны. Telegram пришлёт код.", "Enter your number with the country code. Telegram will send you a code."); } }
        internal static string UseQr { get { return T("войти по QR-коду", "log in with a QR code"); } }
        internal static string UsePhone { get { return T("войти по номеру телефона", "log in with a phone number"); } }
        internal static string QrTitle { get { return T("вход по QR-коду", "QR code login"); } }
        internal static string QrExplanation
        {
            get
            {
                return T("Откройте Telegram на другом устройстве: Настройки → Устройства → Подключить устройство. Наведите камеру на этот код.",
                    "Open Telegram on another device: Settings → Devices → Link Desktop Device. Point its camera at this code.");
            }
        }

        internal static string CodeTitle { get { return T("код", "code"); } }
        internal static string EmailTitle { get { return T("почта", "email"); } }
        internal static string EmailExplanation
        {
            get
            {
                return T("Сервер требует привязать к аккаунту почту: на неё будут приходить коды входа.",
                    "The server requires an email address for this account: login codes will be sent there.");
            }
        }

        internal static string EmailCodeTitle { get { return T("код из письма", "email code"); } }
        internal static string PasswordTitle { get { return T("облачный пароль", "password"); } }
        internal static string PasswordExplanation { get { return T("Аккаунт защищён паролем.", "This account is protected with a password."); } }
        internal static string FillIn { get { return T("Заполните поле.", "Fill in the field."); } }
        internal static string NotRegistered
        {
            get
            {
                return T("Аккаунта с этим номером нет. Создайте его в официальном приложении: здесь регистрации нет.",
                    "There is no account with this number. Create it in an official app: this one cannot sign up.");
            }
        }

        internal static string PaymentRequired
        {
            get
            {
                return T("Для этого номера сервер требует оплату кода. Войдите по QR-коду.", "The server wants a payment to send a code to this number. Log in with a QR code.");
            }
        }

        internal static string EmailSent(string pattern)
        {
            return T("Письмо отправлено на ", "A message was sent to ") + pattern + ".";
        }

        internal static string PasswordHint(string hint)
        {
            return T(" Подсказка: ", " Hint: ") + hint;
        }

        internal static string Resend(CodeKind? next)
        {
            switch (next)
            {
                case null:
                    return null;
                case CodeKind.Sms:
                case CodeKind.SmsWord:
                case CodeKind.SmsPhrase:
                    return T("не пришёл? прислать по SMS", "no code? send an SMS");
                case CodeKind.Call:
                case CodeKind.FlashCall:
                case CodeKind.MissedCall:
                    return T("не пришёл? позвонить", "no code? call me");
                default:
                    return T("не пришёл? прислать иначе", "no code? send it another way");
            }
        }
    }
}
