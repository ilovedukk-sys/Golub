using System;
using System.Globalization;
using Golub.Client;
using Golub.MTProto;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>
    /// Все тексты приложения на двух языках. Язык выбирается один раз при запуске: русский, если на нём работает телефон,
    /// иначе английский.
    /// </summary>
    public static partial class Texts
    {
        public static bool IsRussian { get; set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";

        #region Ошибки

        /// <summary>Что пошло не так, понятными словами.</summary>
        public static string Explain(RpcException e)
        {
            switch (e.Type)
            {
                case "FLOOD_WAIT":
                case "FLOOD_PREMIUM_WAIT":
                    return T("Слишком много попыток. Сервер просит подождать ", "Too many attempts. The server asks to wait ") + Duration(e.Parameter) + ".";
                case "API_ID_INVALID":
                case "API_ID_PUBLISHED_FLOOD":
                    return T("Сервер не принимает ключи приложения (" + e.Error + "). Проверьте TELEGRAM_API_ID и TELEGRAM_API_HASH и соберите его заново.",
                        "The server rejects the app keys (" + e.Error + "). Check TELEGRAM_API_ID and TELEGRAM_API_HASH and build the app again.");
                case "PHONE_NUMBER_INVALID":
                    return T("Такого номера не бывает. Введите его с кодом страны.", "This phone number is not valid. Include the country code.");
                case "PHONE_NUMBER_BANNED":
                    return T("Этот номер заблокирован в Telegram.", "This phone number is banned from Telegram.");
                case "PHONE_NUMBER_FLOOD":
                    return T("С этого номера слишком часто запрашивали код. Попробуйте позже.", "Too many codes were requested for this number. Try again later.");
                case "PHONE_CODE_INVALID":
                case "PHONE_CODE_EMPTY":
                case "CODE_INVALID":
                    return T("Неверный код.", "Wrong code.");
                case "PHONE_CODE_EXPIRED":
                case "EMAIL_VERIFY_EXPIRED":
                    return T("Код устарел. Начните вход сначала.", "The code has expired. Start again.");
                case "PASSWORD_HASH_INVALID":
                    return T("Неверный пароль.", "Wrong password.");
                case "EMAIL_INVALID":
                    return T("Такой почты не бывает.", "This email address is not valid.");
                case "EMAIL_NOT_ALLOWED":
                    return T("Эту почту использовать нельзя, укажите другую.", "This email address cannot be used. Try another one.");
                case "USERNAME_NOT_OCCUPIED":
                case "USERNAME_INVALID":
                    return T("Такого имени пользователя нет.", "There is no such username.");
                case "CHAT_WRITE_FORBIDDEN":
                case "CHAT_SEND_PLAIN_FORBIDDEN":
                case "USER_BANNED_IN_CHANNEL":
                    return T("Писать в этот чат нельзя.", "You cannot write in this chat.");
                case "CHAT_SEND_PHOTOS_FORBIDDEN":
                case "CHAT_SEND_DOCS_FORBIDDEN":
                case "CHAT_SEND_MEDIA_FORBIDDEN":
                    return T("Отправлять сюда файлы нельзя.", "You cannot send files here.");
                case "USER_IS_BLOCKED":
                    return T("Собеседник вас заблокировал.", "This person has blocked you.");
                case "MESSAGE_TOO_LONG":
                case "MEDIA_CAPTION_TOO_LONG":
                    return T("Сообщение слишком длинное.", "The message is too long.");
                case "MESSAGE_EDIT_TIME_EXPIRED":
                    return T("Изменить это сообщение уже нельзя: прошло слишком много времени.", "This message is too old to edit.");
                case "MESSAGE_DELETE_FORBIDDEN":
                    return T("Удалить это сообщение нельзя.", "You cannot delete this message.");
                case "CHAT_FORWARDS_RESTRICTED":
                    return T("Пересылать сообщения из этого чата запрещено.", "Forwarding from this chat is not allowed.");
                case "CHANNELS_TOO_MUCH":
                    return T("Вы уже состоите в стольких каналах и группах, сколько разрешает сервер.", "You have already joined as many channels and groups as the server allows.");
                case "USER_NOT_PARTICIPANT":
                    return T("Вы уже не состоите в этом чате.", "You are no longer in this chat.");
                case "USER_CREATOR":
                    return T("Это ваш канал: выйти из него нельзя, пока вы им владеете.", "You own this channel, so you cannot leave it.");
                case "INVITE_HASH_EXPIRED":
                case "INVITE_HASH_INVALID":
                case "INVITE_HASH_EMPTY":
                    return T("Приглашение больше не действует.", "This invite link is no longer valid.");
                case "USER_ALREADY_PARTICIPANT":
                    return T("Вы уже состоите в этом чате.", "You are already in this chat.");
                case "STARS_PAYMENT_REQUIRED":
                    return InviteIsPaid;
                case "YOU_BLOCKED_USER":
                    return T("Вы заблокировали этого собеседника. Разблокировать его можно в профиле.", "You have blocked this contact. Unblock them in the profile.");
                case "PINNED_DIALOGS_TOO_MUCH":
                    return T("Больше чатов закрепить нельзя: открепите какой-нибудь.", "You cannot pin more chats. Unpin one first.");
                case "MESSAGE_POLL_CLOSED":
                    return T("Опрос уже завершён.", "This poll is closed.");
                case "REVOTE_NOT_ALLOWED":
                    return T("В этом опросе изменить голос нельзя.", "You cannot change your vote in this poll.");
                case "POLL_MEMBER_RESTRICTED":
                    return T("Голосовать могут только подписчики канала.", "Only channel subscribers can vote.");
                case "POLL_COUNTRY_RESTRICTED":
                    return T("Автор разрешил голосовать не во всех странах.", "The author has limited this poll to certain countries.");
                case "USERS_TOO_MUCH":
                    return T("В этой группе больше нет мест.", "This group is full.");
                case "CHANNEL_PRIVATE":
                    return T("Этот чат закрыт для вас.", "This chat is closed to you.");
                case "PHOTO_INVALID_DIMENSIONS":
                case "IMAGE_PROCESS_FAILED":
                    return T("Сервер не смог обработать это изображение. Отправьте его файлом.", "The server could not process this image. Send it as a file.");
                case "USERNAME_OCCUPIED":
                    return UsernameTaken;
                case "USERNAME_PURCHASE_AVAILABLE":
                    return T("Это имя продаётся на fragment.com, просто так его не занять.", "This username is for sale on fragment.com.");
                case "PHONE_NUMBER_OCCUPIED":
                    return T("К этому номеру уже привязан другой аккаунт.", "Another account already uses this number.");
                case "FIRSTNAME_INVALID":
                case "LASTNAME_INVALID":
                    return T("Такое имя сервер не принимает.", "The server does not accept this name.");
                case "ABOUT_TOO_LONG":
                    return T("Слишком длинно.", "Too long.");
                case "FRESH_CHANGE_PHONE_FORBIDDEN":
                case "FRESH_RESET_AUTHORISATION_FORBIDDEN":
                case "SESSION_TOO_FRESH":
                case "PASSWORD_TOO_FRESH":
                    return T("Вход на этом телефоне слишком свежий. Сервер разрешит это примерно через сутки.", "This phone logged in too recently. The server will allow it in about a day.");
                case "PREMIUM_ACCOUNT_REQUIRED":
                    return T("Для этого нужна подписка Telegram Premium.", "This requires Telegram Premium.");
                case "DIALOG_FILTERS_TOO_MUCH":
                case "FILTERS_TOO_MUCH":
                    return T("Папок уже столько, сколько разрешает сервер.", "You already have as many folders as the server allows.");
                case "FILTER_INCLUDE_EMPTY":
                    return T("Выберите, какие чаты показывать в папке.", "Choose which chats to show in the folder.");
                case "FILTER_TITLE_EMPTY":
                    return T("Дайте папке название.", "Give the folder a name.");
                case "REACTION_INVALID":
                    return T("Такую реакцию здесь поставить нельзя.", "This reaction is not allowed here.");
                case "USER_PRIVACY_RESTRICTED":
                    return T("Собеседник запретил себе звонить.", "This person does not accept calls.");
                case "PARTICIPANT_VERSION_OUTDATED":
                case "CALL_PROTOCOL_COMPAT_LAYER_INVALID":
                    return T("Приложение собеседника не поддерживает такие звонки.", "The other app does not support these calls.");
                case "CALL_ALREADY_ACCEPTED":
                case "CALL_ALREADY_DECLINED":
                case "CALL_OCCUPY_FAILED":
                    return T("Этот звонок уже закончился.", "This call is already over.");
                case "FILE_REFERENCE_EXPIRED":
                    return T("Файла больше нет: сообщение с ним удалено.", "The file is gone: its message was deleted.");
                default:
                    return T("Ошибка сервера: ", "Server error: ") + e.Error;
            }
        }

        /// <summary>То же для любого исключения.</summary>
        public static string Explain(Exception e)
        {
            var error = e as RpcException;
            return error != null ? Explain(error) : e.Message;
        }

        #endregion

        #region Время и числа

        /// <summary>Когда было сообщение: сегодня — время, раньше — дата.</summary>
        public static string Moment(int date, DateTime now)
        {
            if (date == 0)
                return "";
            var time = ToLocal(date);
            return time.ToString(time.Date == now.Date ? "HH:mm" : time.Year == now.Year ? "dd.MM" : "dd.MM.yy");
        }

        public static string Clock(int date)
        {
            return ToLocal(date).ToString("HH:mm");
        }

        /// <summary>Заголовок дня в переписке.</summary>
        public static string Day(int date, DateTime now)
        {
            var day = ToLocal(date).Date;
            if (day == now.Date)
                return T("сегодня", "today");
            if (day == now.Date.AddDays(-1))
                return T("вчера", "yesterday");
            var culture = new CultureInfo(IsRussian ? "ru-RU" : "en-US");
            return day.ToString(IsRussian ? (day.Year == now.Year ? "d MMMM" : "d MMMM yyyy") : day.Year == now.Year ? "MMMM d" : "MMMM d, yyyy", culture);
        }

        public static string FileSize(long size)
        {
            if (size < 1024)
                return size + T(" Б", " B");
            if (size < 1024 * 1024)
                return (size / 1024.0).ToString("0.#") + T(" КБ", " KB");
            return (size / 1024.0 / 1024).ToString("0.#") + T(" МБ", " MB");
        }

        /// <summary>Большое число коротко: 1.2K.</summary>
        internal static string Short(int count)
        {
            return count < 1000 ? count.ToString() : count < 1000000 ? Thousands(count / 1000.0) + "K" : Thousands(count / 1000000.0) + "M";
        }

        // Лишнего не приписываем: 1999 — это ещё 1.9K.
        private static string Thousands(double count)
        {
            return (Math.Floor(count * 10) / 10).ToString(count < 100 ? "0.#" : "0", CultureInfo.InvariantCulture);
        }

        /// <summary>Длительность записи: 1:05.</summary>
        public static string Length(double seconds)
        {
            var time = TimeSpan.FromSeconds(Math.Round(seconds));
            return (int)time.TotalMinutes + ":" + time.Seconds.ToString("00");
        }

        /// <summary>Число с существительным: 1 участник, 2 участника, 5 участников.</summary>
        internal static string Count(int count, string one, string few, string many, string english, string englishMany)
        {
            var number = count.ToString("N0", new CultureInfo(IsRussian ? "ru-RU" : "en-US"));
            if (!IsRussian)
                return number + " " + (count == 1 ? english : englishMany);
            var tail = count % 100;
            var isTeen = tail > 10 && tail < 20;
            return number + " " + (isTeen || count % 10 == 0 || count % 10 > 4 ? many : count % 10 == 1 ? one : few);
        }

        internal static DateTime ToLocal(int date)
        {
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(date).ToLocalTime();
        }

        private static string Duration(int seconds)
        {
            return seconds < 60 ? seconds + T(" с", " s") : seconds < 3600 ? (seconds + 59) / 60 + T(" мин", " min") : (seconds + 3599) / 3600 + T(" ч", " h");
        }

        #endregion

        #region Собеседники

        /// <summary>Имя чата, даже если сервер его ещё не сообщил.</summary>
        public static string Title(string title)
        {
            return title == null ? T("Без имени", "No name") : title == "" ? T("Удалённый аккаунт", "Deleted account") : title;
        }

        internal static string Members(int count, bool isChannel)
        {
            return isChannel
                ? Count(count, "подписчик", "подписчика", "подписчиков", "subscriber", "subscribers")
                : Count(count, "участник", "участника", "участников", "member", "members");
        }

        public static string SavedMessages { get { return T("Избранное", "Saved Messages"); } }
        internal static string RecentStickers { get { return T("недавние", "recent"); } }
        internal static string NoStickers { get { return T("Здесь пока пусто.", "Nothing here yet."); } }
        internal static string NoContacts { get { return T("Контактов пока нет.", "No contacts yet."); } }
        internal static string NothingFound { get { return T("Ничего не найдено.", "Nothing found."); } }
        internal static string NoChats { get { return T("Чатов пока нет.", "No chats yet."); } }
        internal static string Message { get { return T("Сообщение", "Message"); } }
        internal static string Connecting { get { return T("соединение…", "connecting…"); } }
        internal static string ConnectingToProxy { get { return T("соединение через прокси…", "connecting through the proxy…"); } }
        internal static string Updating { get { return T("обновление…", "updating…"); } }

        /// <summary>Что делает собеседник прямо сейчас.</summary>
        /// <param name="who">Имя в группе; null — переписка с одним человеком.</param>
        internal static string Typing(string who, SendMessageActionBase action)
        {
            var isVoice = action is SendMessageRecordAudioAction || action is SendMessageUploadAudioAction || action is SendMessageRecordRoundAction;
            var isFile = action is SendMessageUploadPhotoAction || action is SendMessageUploadDocumentAction || action is SendMessageUploadVideoAction;
            var what = isVoice ? T("записывает…", "recording…") : isFile ? T("отправляет файл…", "sending a file…") : T("печатает…", "typing…");
            return who == null ? what : who + " " + what;
        }

        /// <summary>Когда человек был в сети или сколько в группе участников; null — неизвестно.</summary>
        internal static string Status(TelegramClient client, PeerId chat, DateTime utcNow)
        {
            if (chat.IsUser)
            {
                var user = client.GetUser(chat.Id);
                if (user == null || user.Deleted || chat.Id == client.Self?.Id)
                    return null;
                if (user.Bot)
                    return T("бот", "bot");
                var online = user.Status as UserStatusOnline;
                var offline = user.Status as UserStatusOffline;
                var now = (utcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                if (online != null)
                    return online.Expires > now ? T("в сети", "online") : LastSeen(online.Expires, DateTime.Now);
                if (offline != null)
                    return LastSeen(offline.WasOnline, DateTime.Now);
                return user.Status is UserStatusRecently ? T("был(а) недавно", "last seen recently")
                    : user.Status is UserStatusLastWeek ? T("был(а) на этой неделе", "last seen within a week")
                    : user.Status is UserStatusLastMonth ? T("был(а) в этом месяце", "last seen within a month")
                    : T("был(а) давно", "last seen a long time ago");
            }
            var group = client.GetGroup(chat) as Chat;
            var channel = client.GetGroup(chat) as Channel;
            var count = group?.ParticipantsCount ?? channel?.ParticipantsCount;
            return count == null ? null : Members(count.Value, channel?.Broadcast == true);
        }

        internal static string LastSeen(int date, DateTime now)
        {
            var time = ToLocal(date);
            var when = time.Date == now.Date ? T("сегодня в ", "today at ") + time.ToString("HH:mm")
                : time.Date == now.Date.AddDays(-1) ? T("вчера в ", "yesterday at ") + time.ToString("HH:mm") : Day(date, now);
            return T("был(а) ", "last seen ") + when;
        }

        #endregion

        internal static string T(string russian, string english)
        {
            return IsRussian ? russian : english;
        }
    }
}
