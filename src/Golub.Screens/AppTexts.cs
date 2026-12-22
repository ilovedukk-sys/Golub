namespace Golub.Screens
{
    // Надписи, которые ставит разметка приложения.
    public static partial class Texts
    {
        public static string AppName { get { return T("Голубь", "Golub"); } }
        public static string Chats { get { return T("чаты", "chats"); } }
        public static string Archive { get { return T("архив", "archive"); } }
        public static string Contacts { get { return T("контакты", "contacts"); } }
        public static string Search { get { return T("поиск", "search"); } }
        public static string SearchHint { get { return T("имя или слово из сообщения", "a name or a word from a message"); } }
        public static string Settings { get { return T("настройки", "settings"); } }
        public static string Next { get { return T("далее", "next"); } }
        public static string PhoneSpeed { get { return T("скорость телефона", "phone speed"); } }
        public static string AppMemory { get { return T("Память приложения", "App memory"); } }

        public static string WriteHint { get { return T("сообщение", "message"); } }
        public static string CannotWrite { get { return T("Писать в этот чат нельзя.", "You cannot write in this chat."); } }
        public static string Send { get { return T("отправить", "send"); } }
        public static string Save { get { return T("сохранить", "save"); } }
        public static string Photo { get { return T("фото", "photo"); } }
        public static string File { get { return T("файл", "file"); } }
        public static string Info { get { return T("сведения", "info"); } }

        public static string ReplyAction { get { return T("ответить", "reply"); } }
        public static string EditAction { get { return T("изменить", "edit"); } }
        public static string CopyAction { get { return T("выделить текст", "select text"); } }
        public static string ForwardAction { get { return T("переслать", "forward"); } }
        public static string DeleteAction { get { return T("удалить", "delete"); } }
        public static string DeleteForMe { get { return T("удалить у меня", "delete for me"); } }
        public static string DeleteForAll { get { return T("удалить у всех", "delete for everyone"); } }
        public static string ResendAction { get { return T("отправить ещё раз", "send again"); } }

        public static string ForwardTo { get { return T("кому переслать", "forward to"); } }
        public static string MessageNotFound { get { return T("Это сообщение удалено или слишком далеко.", "This message was deleted or is too far away."); } }
        public static string NobodyFound { get { return T("Такого чата нет.", "There is no such chat."); } }
        public static string Open { get { return T("открыть", "open"); } }
        public static string Cancel { get { return T("отмена", "cancel"); } }
        public static string Close { get { return T("закрыть", "close"); } }
        public static string OpenLinkTitle { get { return T("Открыть ссылку?", "Open this link?"); } }
        public static string CannotOpenFile { get { return T("На телефоне нет программы для этого файла.", "There is no app on this phone for this file."); } }
        public static string PhotoSaved { get { return T("Фото сохранено в альбом.", "The photo was saved to your album."); } }

        public static string WriteAction { get { return T("написать", "write"); } }
        public static string Notifications { get { return T("уведомления", "notifications"); } }
        public static string On { get { return T("включены", "on"); } }
        public static string Off { get { return T("выключены", "off"); } }

        public static string DownloadedFiles { get { return T("скачанные файлы", "downloaded files"); } }
        public static string Clear { get { return T("очистить", "clear"); } }
        public static string LogOut { get { return T("выйти из аккаунта", "log out"); } }
        public static string LogOutTitle { get { return T("Выйти из аккаунта?", "Log out?"); } }
        public static string LogOutExplanation
        {
            get { return T("Переписка и файлы сотрутся с телефона, но останутся в Telegram.", "Chats and files will be erased from this phone but will stay in Telegram."); }
        }

        public static string Unofficial { get { return T("Неофициальный клиент Telegram", "An unofficial Telegram client"); } }
        public static string AppError { get { return T("Ошибка в приложении", "App error"); } }
        public static string Milliseconds { get { return T(" мс", " ms"); } }
        public static string Megabytes { get { return T(" МБ", " MB"); } }
        public static string Of { get { return T(" из ", " of "); } }
    }
}
