using System;
using Golub.Client;
using Golub.MTProto;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>Тексты, общие для приложения и консольного клиента.</summary>
    public static class Texts
    {
        /// <summary>Что пошло не так, понятными словами.</summary>
        public static string Explain(RpcException e)
        {
            switch (e.Type)
            {
                case "FLOOD_WAIT":
                case "FLOOD_PREMIUM_WAIT":
                    return "Слишком много попыток. Сервер просит подождать " + Duration(e.Parameter) + ".";
                case "API_ID_INVALID":
                case "API_ID_PUBLISHED_FLOOD":
                    return "Сервер не принимает ключи приложения (" + e.Error + "). Проверьте TELEGRAM_API_ID и TELEGRAM_API_HASH и соберите его заново.";
                case "PHONE_NUMBER_INVALID":
                    return "Такого номера не бывает. Введите его с кодом страны.";
                case "PHONE_NUMBER_BANNED":
                    return "Этот номер заблокирован в Telegram.";
                case "PHONE_NUMBER_FLOOD":
                    return "С этого номера слишком часто запрашивали код. Попробуйте позже.";
                case "PHONE_CODE_INVALID":
                case "PHONE_CODE_EMPTY":
                case "CODE_INVALID":
                    return "Неверный код.";
                case "PHONE_CODE_EXPIRED":
                case "EMAIL_VERIFY_EXPIRED":
                    return "Код устарел. Начните вход сначала.";
                case "PASSWORD_HASH_INVALID":
                    return "Неверный пароль.";
                case "EMAIL_INVALID":
                    return "Такой почты не бывает.";
                case "EMAIL_NOT_ALLOWED":
                    return "Эту почту использовать нельзя, укажите другую.";
                case "USERNAME_NOT_OCCUPIED":
                case "USERNAME_INVALID":
                    return "Такого имени пользователя нет.";
                case "CHAT_WRITE_FORBIDDEN":
                    return "Писать в этот чат нельзя.";
                default:
                    return "Ошибка сервера: " + e.Error;
            }
        }

        /// <summary>Где искать код входа.</summary>
        public static string Describe(CodeStep code)
        {
            var length = code.Length == 0 ? "" : ", цифр: " + code.Length;
            switch (code.Kind)
            {
                case CodeKind.App:
                    return "Код отправлен в Telegram на другом устройстве" + length;
                case CodeKind.Sms:
                    return "Код отправлен в SMS" + length;
                case CodeKind.Call:
                    return "Код продиктуют по телефону" + length;
                case CodeKind.FlashCall:
                    return "Сейчас позвонят. Код — весь номер звонящего, он выглядит так: " + code.Hint;
                case CodeKind.MissedCall:
                    return "Сейчас позвонят с номера " + code.Hint + "… Код — его последние цифры" + length;
                case CodeKind.Email:
                    return "Код отправлен на почту " + code.Hint + length;
                case CodeKind.Fragment:
                    return "Код показан на " + code.Hint;
                case CodeKind.SmsWord:
                    return "Код — слово из SMS, начинается с «" + code.Hint + "»";
                case CodeKind.SmsPhrase:
                    return "Код — фраза из SMS, начинается с «" + code.Hint + "»";
                default:
                    return "Сервер выбрал способ, доступный только официальным приложениям. Запросите код другим способом";
            }
        }

        /// <summary>Содержимое сообщения одной строкой: вложение и текст.</summary>
        public static string Describe(MessageBase message)
        {
            var service = message as MessageService;
            if (service != null)
                return "[" + service.Action.GetType().Name.Replace("MessageAction", "") + "]";
            var ordinary = message as Message;
            if (ordinary == null)
                return "";
            var media = Attachment(ordinary.Media);
            return media == null ? ordinary.MessageValue : ordinary.MessageValue == "" ? media : media + ", " + ordinary.MessageValue;
        }

        /// <summary>Когда было сообщение: сегодня — время, раньше — дата.</summary>
        public static string Moment(int date, DateTime now)
        {
            if (date == 0)
                return "";
            var time = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(date).ToLocalTime();
            return time.ToString(time.Date == now.Date ? "HH:mm" : time.Year == now.Year ? "dd.MM" : "dd.MM.yy");
        }

        /// <summary>Имя чата, даже если сервер его ещё не сообщил.</summary>
        public static string Title(string title)
        {
            return title == null ? "Без имени" : title == "" ? "Удалённый аккаунт" : title;
        }

        private static string Attachment(MessageMediaBase media)
        {
            if (media == null || media is MessageMediaEmpty || media is MessageMediaWebPage)
                return null;
            if (media is MessageMediaPhoto)
                return "фото";
            if (media is MessageMediaDocument)
                return "файл";
            if (media is MessageMediaGeo || media is MessageMediaGeoLive || media is MessageMediaVenue)
                return "место";
            return media is MessageMediaContact ? "контакт" : media is MessageMediaPoll ? "опрос" : "вложение";
        }

        private static string Duration(int seconds)
        {
            return seconds < 60 ? seconds + " с" : seconds < 3600 ? (seconds + 59) / 60 + " мин" : (seconds + 3599) / 3600 + " ч";
        }
    }
}
