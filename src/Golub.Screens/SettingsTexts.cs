using System;
using Golub.Client;
using Golub.MTProto;
using Golub.TL.Api;

namespace Golub.Screens
{
    // Надписи в настройках.
    public static partial class Texts
    {
        public static string NotSet { get { return T("не указано", "not set"); } }
        public static string None { get { return T("нет", "none"); } }
        public static string IsOnText { get { return T("включён", "on"); } }
        public static string IsOffText { get { return T("выключен", "off"); } }
        public static string OtherTitle { get { return T("Другое", "Other"); } }

        public static string FoldersTitle { get { return T("папки чатов", "chat folders"); } }
        public static string FoldersNote { get { return T("создать, изменить, поменять порядок", "create, edit, reorder"); } }
        public static string NotificationsTitle { get { return T("уведомления", "notifications"); } }
        public static string PrivacyTitle { get { return T("приватность", "privacy"); } }
        public static string DevicesTitle { get { return T("устройства", "devices"); } }
        public static string ChatSettingsTitle { get { return T("оформление", "chat settings"); } }
        public static string ChatSettingsNote { get { return T("размер текста, стикеры", "text size, stickers"); } }
        public static string DataTitle { get { return T("данные и память", "data and storage"); } }
        public static string LanguageTitle { get { return T("язык", "language"); } }
        public static string HelpTitle { get { return T("Помощь", "Help"); } }
        public static string FaqTitle { get { return T("вопросы о Telegram", "Telegram FAQ"); } }
        public static string PolicyTitle { get { return T("политика конфиденциальности", "privacy policy"); } }
        public static string ChannelTitle { get { return T("канал разработчика", "developer's channel"); } }
        public static string ForumTitle { get { return T("обсуждение на 4PDA", "forum thread on 4PDA (in Russian)"); } }
        public static string SourceTitle { get { return T("исходный код и новые версии", "source code and updates"); } }

        internal static string LanguageName(string language)
        {
            return language == "ru" ? "русский" : language == "en" ? "English" : T("как в телефоне", "same as the phone");
        }

        #region Профиль

        public static string ProfileTitle { get { return T("профиль", "profile"); } }
        public static string ChangePhoto { get { return T("выбрать фото", "choose a photo"); } }
        public static string DeletePhoto { get { return T("удалить фото", "delete the photo"); } }
        public static string DeletePhotoQuestion { get { return T("Если раньше были другие фото, вместо него станет видно предыдущее.", "If you had other photos, the previous one will show instead."); } }
        public static string FirstName { get { return T("имя", "first name"); } }
        public static string LastName { get { return T("фамилия", "last name"); } }
        public static string UsernameTitle { get { return T("имя пользователя", "username"); } }
        public static string UsernameNote
        {
            get
            {
                return T("От 5 до 32 знаков: латинские буквы, цифры и подчёркивание, первой — буква. По этому имени вас найдут, не зная номера. Пустое поле — убрать имя.",
                    "5 to 32 characters: Latin letters, digits and underscores, starting with a letter. People can find you by it without your number. Leave it empty to remove the username.");
            }
        }
        public static string UsernameTaken { get { return T("Это имя уже занято, попробуйте другое.", "This username is taken. Try another one."); } }
        public static string NumberTitle { get { return T("номер телефона", "phone number"); } }
        public static string ChangePhoneNote
        {
            get
            {
                return T("Аккаунт, чаты и контакты перейдут на новый номер. На него придёт код.", "Your account, chats and contacts will move to the new number. A code will be sent to it.");
            }
        }
        public static string NewPhone { get { return T("новый номер", "new number"); } }
        public static string NewNumberCode { get { return T("код", "code"); } }
        public static string AboutTitle { get { return T("о себе", "bio"); } }
        public static string AboutNote { get { return T("Несколько слов: возраст, занятие, город.", "A few words: age, occupation, city."); } }
        public static string BirthdayTitle { get { return T("день рождения", "birthday"); } }
        public static string BirthdayNote { get { return T("День, месяц и, если хотите, год: 7.03 или 7.03.1999. Пустое поле — убрать.", "Day, month and, if you like, year: 7.03 or 7.03.1999. Leave it empty to remove."); } }
        public static string BirthdayWrong { get { return T("Такой даты не бывает. Напишите, например, 7.03.1999.", "There is no such date. Write, for example, 7.03.1999."); } }

        internal static string CodeSentTo(string phone)
        {
            return T("Код отправлен на ", "The code was sent to ") + phone + ".";
        }

        internal static string Birthday(Birthday birthday)
        {
            // Год без високосности не важен: он в надпись не попадёт.
            var day = new DateTime(birthday.Year ?? 2000, birthday.Month, birthday.Day);
            return day.ToString(IsRussian ? "d MMMM" : "MMMM d", new System.Globalization.CultureInfo(IsRussian ? "ru-RU" : "en-US")) + (birthday.Year == null ? "" : (IsRussian ? " " : ", ") + birthday.Year);
        }

        #endregion

        #region Папки

        public static string FoldersExplanation
        {
            get
            {
                return T("Папки — это вкладки над списком чатов. Они одинаковы на всех ваших устройствах.", "Folders are tabs above the chat list. They are the same on all your devices.");
            }
        }
        public static string NewFolder { get { return T("новая папка", "new folder"); } }
        public static string FolderTitle { get { return T("папка", "folder"); } }
        public static string SuggestedFolders { get { return T("Готовые папки", "Suggested folders"); } }
        public static string SharedFolderNote
        {
            get
            {
                return T("Эту папку вам прислали ссылкой. Изменить её состав можно в официальном приложении.", "This folder came from a link. Its chats can be changed in the official app.");
            }
        }
        public static string FolderName { get { return T("название папки", "folder name"); } }
        public static string FolderIncludes { get { return T("Показывать", "Include"); } }
        public static string FolderExcludes { get { return T("Не показывать", "Exclude"); } }
        public static string KindContacts { get { return T("контакты", "contacts"); } }
        public static string KindNonContacts { get { return T("люди не из контактов", "non-contacts"); } }
        public static string KindGroups { get { return T("группы", "groups"); } }
        public static string KindChannels { get { return T("каналы", "channels"); } }
        public static string KindBots { get { return T("боты", "bots"); } }
        public static string FolderChats { get { return T("выбранные чаты", "chosen chats"); } }
        public static string FolderHiddenChats { get { return T("скрытые чаты", "hidden chats"); } }
        public static string HideMuted { get { return T("чаты без звука", "muted chats"); } }
        public static string HideRead { get { return T("прочитанные", "read chats"); } }
        public static string HideArchived { get { return T("архив", "archived chats"); } }
        public static string SaveFolder { get { return T("сохранить папку", "save the folder"); } }
        public static string DeleteFolder { get { return T("удалить папку", "delete the folder"); } }
        public static string DeleteFolderQuestion { get { return T("Чаты из неё никуда не денутся.", "Its chats will stay."); } }
        public static string MoveUp { get { return T("передвинуть левее", "move left"); } }
        public static string MoveDown { get { return T("передвинуть правее", "move right"); } }

        #endregion

        #region Приватность

        public static string SecurityTitle { get { return T("Безопасность", "Security"); } }
        public static string CloudPasswordTitle { get { return T("облачный пароль", "cloud password"); } }
        public static string BlockedTitle { get { return T("чёрный список", "blocked users"); } }
        public static string BlockedNote { get { return T("Эти люди не могут вам писать. Нажмите на имя, чтобы убрать его из списка.", "These people cannot write to you. Tap a name to unblock."); } }
        public static string Unblock { get { return T("разблокировать", "unblock"); } }
        public static string Block { get { return T("заблокировать", "block"); } }
        public static string UnblockQuestion { get { return T("Этот человек снова сможет вам писать.", "This person will be able to write to you again."); } }
        public static string BlockQuestion { get { return T("Этот человек не сможет вам писать и звонить.", "This person will not be able to write to you or call you."); } }
        public static string MessagesLifetimeTitle { get { return T("удалять сообщения в новых чатах через", "auto-delete messages in new chats after"); } }
        public static string WhoSeesTitle { get { return T("Кому доступно", "Who can"); } }
        public static string HideReadMarks { get { return T("скрывать время прочтения", "hide read time"); } }
        public static string HideReadMarksNote { get { return T("вы тоже не увидите, когда прочли ваши сообщения", "you will not see when others read your messages either"); } }
        public static string ArchiveStrangers { get { return T("незнакомцев — в архив", "archive strangers"); } }
        public static string ArchiveStrangersNote { get { return T("новые чаты с людьми не из контактов без звука уходят в архив", "new chats from non-contacts are muted and archived"); } }
        public static string AccountLifetimeTitle { get { return T("удалить аккаунт, если я не захожу", "delete my account if I am away for"); } }
        public static string ExceptionsTitle { get { return T("Исключения", "Exceptions"); } }
        public static string AlwaysAllow { get { return T("всегда разрешать", "always allow"); } }
        public static string NeverAllow { get { return T("никогда не разрешать", "never allow"); } }

        internal static string Name(PrivacyKind kind)
        {
            switch (kind)
            {
                case PrivacyKind.LastSeen:
                    return T("время захода", "last seen");
                case PrivacyKind.PhoneNumber:
                    return T("номер телефона", "phone number");
                case PrivacyKind.FoundByPhone:
                    return T("поиск по номеру", "finding me by number");
                case PrivacyKind.ProfilePhoto:
                    return T("фото профиля", "profile photo");
                case PrivacyKind.About:
                    return T("о себе", "bio");
                case PrivacyKind.Birthday:
                    return T("день рождения", "birthday");
                case PrivacyKind.Forwards:
                    return T("ссылка на меня при пересылке", "link to me in forwards");
                case PrivacyKind.Calls:
                    return T("звонки", "calls");
                case PrivacyKind.DirectCalls:
                    return T("звонки напрямую", "peer-to-peer calls");
                case PrivacyKind.VoiceMessages:
                    return T("голосовые сообщения", "voice messages");
                default:
                    return T("приглашения в группы", "group invitations");
            }
        }

        /// <returns>null, если пояснять нечего.</returns>
        internal static string Note(PrivacyKind kind)
        {
            switch (kind)
            {
                case PrivacyKind.LastSeen:
                    return T("Чьё время захода скрыто от вас, решают они сами. Но если вы скроете своё, то и чужое будете видеть лишь примерно.",
                        "If you hide yours, you will see only an approximate time for others.");
                case PrivacyKind.DirectCalls:
                    return T("При прямом соединении звук лучше, но собеседник может узнать ваш IP-адрес.", "Direct connections sound better but may reveal your IP address.");
                case PrivacyKind.VoiceMessages:
                    return T("Менять эту настройку можно только с Telegram Premium.", "This setting requires Telegram Premium.");
                default:
                    return null;
            }
        }

        internal static string Name(PrivacyAudience audience)
        {
            return audience == PrivacyAudience.Everyone ? T("все", "everyone") : audience == PrivacyAudience.Contacts ? T("мои контакты", "my contacts") : T("никто", "nobody");
        }

        internal static string Describe(PrivacySetting rule)
        {
            var always = rule.Audience == PrivacyAudience.Everyone ? 0 : rule.Always.Count;
            var never = rule.Audience == PrivacyAudience.Nobody ? 0 : rule.Never.Count;
            return Name(rule.Audience) + (always == 0 ? "" : " +" + always) + (never == 0 ? "" : " −" + never);
        }

        /// <param name="days">0 — никогда.</param>
        internal static string Period(int days)
        {
            if (days == 0)
                return T("не удалять", "never");
            if (days < 7)
                return Count(days, "день", "дня", "дней", "day", "days");
            if (days < 28)
                return Count(days / 7, "неделя", "недели", "недель", "week", "weeks");
            var months = (int)Math.Round(days / 30.44);
            return months % 12 == 0 ? Count(months / 12, "год", "года", "лет", "year", "years") : Count(Math.Max(1, months), "месяц", "месяца", "месяцев", "month", "months");
        }

        public static string PasswordNote
        {
            get
            {
                return T("Его спросят при входе на новом устройстве, кроме кода. Так в аккаунт не войдёт и тот, кто перехватил SMS.",
                    "It is asked for on new devices along with the code, so an intercepted SMS is not enough to log in.");
            }
        }
        public static string PassportNote
        {
            get
            {
                return T("К паролю привязаны документы Telegram Passport. Чтобы они не пропали, меняйте его в официальном приложении.",
                    "Telegram Passport documents are tied to this password. Change it in the official app to keep them.");
            }
        }
        public static string NoRecoveryNote
        {
            get
            {
                return T("Почта для восстановления не указана. Если забудете пароль, войти можно будет только после сброса через неделю. Добавить почту можно в официальном приложении.",
                    "There is no recovery email. If you forget the password, you will have to wait a week for a reset. You can add an email in the official app.");
            }
        }
        public static string SetPassword { get { return T("поставить пароль", "set a password"); } }
        public static string ChangePassword { get { return T("сменить пароль", "change the password"); } }
        public static string RemovePassword { get { return T("убрать пароль", "remove the password"); } }
        public static string CurrentPassword { get { return T("нынешний пароль", "current password"); } }
        public static string NewPassword { get { return T("новый пароль", "new password"); } }
        public static string RepeatPassword { get { return T("ещё раз новый пароль", "repeat the new password"); } }
        public static string PasswordsDiffer { get { return T("Пароли не совпали.", "The passwords do not match."); } }
        public static string NewPasswordHint { get { return T("подсказка", "hint"); } }
        public static string PasswordHintNote { get { return T("Её увидит каждый, кто попробует войти. Можно оставить пустой.", "Anyone who tries to log in will see it. You can leave it empty."); } }
        public static string PasswordSaved { get { return T("Пароль сохранён. Запишите его: без него не войти.", "The password is saved. Write it down: you cannot log in without it."); } }

        #endregion

        #region Уведомления, устройства, оформление, данные

        public static string NotificationsNote
        {
            get { return T("Настройки действуют на все ваши устройства. У отдельных чатов могут быть свои.", "These settings apply to all your devices. Some chats may have their own."); }
        }
        public static string PrivateChats { get { return T("личные чаты", "private chats"); } }
        public static string NotifyAbout { get { return T("уведомлять", "notify"); } }
        public static string ShowText { get { return T("показывать текст", "show the text"); } }
        public static string NewContactsNotice { get { return T("контакт появился в Telegram", "a contact joined Telegram"); } }

        public static string ThisDevice { get { return T("Это устройство", "This device"); } }
        public static string OtherDevices { get { return T("Другие устройства", "Other devices"); } }
        public static string OtherDevicesNote { get { return T("Нажмите на устройство, чтобы завершить вход на нём.", "Tap a device to log it out."); } }
        public static string LogOutDevice { get { return T("завершить", "log out"); } }
        public static string LogOutOthers { get { return T("выйти на всех других устройствах", "log out all other devices"); } }
        public static string LogOutOthersQuestion { get { return T("Останется только вход на этом телефоне.", "Only this phone will stay logged in."); } }
        public static string DevicesLifetimeTitle { get { return T("завершать неиспользуемые входы через", "log out unused devices after"); } }

        public static string TextSizeTitle { get { return T("размер текста сообщений", "message text size"); } }
        public static string StickersTitle { get { return T("наборы стикеров", "sticker sets"); } }
        public static string StickersNote { get { return T("Нажмите на набор, чтобы удалить его или поставить первым.", "Tap a set to delete it or move it to the top."); } }
        public static string MoveFirst { get { return T("поставить первым", "move to the top"); } }
        public static string ThemeNote { get { return T("Цвет и тёмную тему приложение берёт из настроек телефона.", "The color and the dark theme come from the phone settings."); } }

        internal static string TextSizeName(int size)
        {
            return size == 0 ? T("мелкий", "small") : size == 1 ? T("обычный", "normal") : size == 2 ? T("крупный", "large") : T("огромный", "huge");
        }

        internal static string StickersCount(int count)
        {
            return Count(count, "стикер", "стикера", "стикеров", "sticker", "stickers");
        }

        public static string ClearFiles { get { return T("стереть скачанное", "clear downloads"); } }
        public static string PhotosAnywhere { get { return T("загружать фото и без Wi‑Fi", "load photos without Wi‑Fi"); } }
        public static string ProxyTitle { get { return T("прокси", "proxy"); } }
        public static string ProxyOff { get { return T("выключен", "off"); } }
        public static string ProxySwitch { get { return T("соединяться через прокси", "connect through a proxy"); } }
        public static string ProxyAdd { get { return T("добавить прокси", "add a proxy"); } }
        public static string ProxySaved { get { return T("сохранённые", "saved"); } }
        public static string ProxyInUse { get { return T("включён", "in use"); } }
        public static string ProxyChecking { get { return T("проверка…", "checking…"); } }
        public static string ProxyUse { get { return T("подключиться", "connect"); } }
        public static string ProxyLink { get { return T("ссылка на прокси", "proxy link"); } }
        public static string ProxyLinkNote { get { return T("Ссылку можно скопировать и отправить. В ней есть всё для подключения, и пароль тоже.", "You can copy and send this link. It contains everything needed to connect, including the password."); } }
        public static string ProxyNote { get { return T("Прокси помогает, если Telegram не открывается напрямую. Звонки идут мимо него.", "A proxy helps when Telegram cannot be reached directly. Calls do not go through it."); } }
        public static string ProxyQuestion { get { return T("Подключиться через прокси?", "Connect through this proxy?"); } }
        public static string ProxyOwnerNote { get { return T("Владелец прокси узнает ваш IP‑адрес, но прочесть переписку не сможет.", "The proxy owner will see your IP address but cannot read your messages."); } }
        public static string ProxyAddressNote { get { return T("Ссылка вида https://t.me/proxy?… или адрес с портом, например proxy.example.com:443", "A link like https://t.me/proxy?… or an address with a port, such as proxy.example.com:443"); } }
        public static string ProxyAddressWrong { get { return T("Не похоже ни на ссылку, ни на адрес с портом. Пример: proxy.example.com:443", "This is neither a proxy link nor an address with a port. Example: proxy.example.com:443"); } }
        public static string ProxyKindTitle { get { return T("вид прокси", "proxy type"); } }
        public static string ProxyUser { get { return T("имя пользователя", "username"); } }
        public static string ProxyUserNote { get { return T("Если прокси его не просит, оставьте поле пустым.", "Leave empty if the proxy does not ask for it."); } }
        public static string ProxyPassword { get { return T("пароль", "password"); } }
        public static string ProxySecret { get { return T("секрет", "secret"); } }
        public static string ProxySecretNote { get { return T("Длинный набор букв и цифр, который дают вместе с адресом.", "The long string of letters and digits that comes with the address."); } }
        public static string ProxySecretWrong { get { return T("Такого секрета не бывает. Проверьте, что он скопирован целиком.", "This secret is not valid. Check that you copied all of it."); } }

        internal static string ProxyWorks(int milliseconds)
        {
            return T("работает, ", "works, ") + milliseconds + T(" мс", " ms");
        }

        internal static string ExplainProxy(Exception e)
        {
            switch ((e as ProxyException)?.Reason)
            {
                case ProxyError.WrongKind:
                    return T("это прокси другого вида", "a different kind of proxy");
                case ProxyError.WrongLogin:
                    return T("не подходит имя или пароль", "wrong username or password");
                case ProxyError.WrongSecret:
                    return T("не подходит секрет или сбились часы телефона", "wrong secret, or the phone clock is off");
                case ProxyError.NoTelegram:
                    return T("не достаёт до Telegram", "cannot reach Telegram");
                default:
                    return T("не отвечает", "not responding");
            }
        }

        public static string PhotosAnywhereNote { get { return T("если выключить, через мобильную сеть фото загрузится по нажатию", "when off, photos load on tap over mobile data"); } }

        #endregion
    }
}
