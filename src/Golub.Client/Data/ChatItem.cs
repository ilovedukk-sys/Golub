using Golub.TL.Api;

namespace Golub.Client
{
    /// <summary>Строка списка чатов. Снимок: при изменениях приходит событие, и строку нужно запросить снова.</summary>
    public sealed class ChatItem
    {
        internal ChatItem(PeerId id, string title, Dialog dialog, MessageBase lastMessage, int date, PeerNotifySettings defaults, bool isPinned)
        {
            Id = id;
            Title = title;
            LastMessage = lastMessage;
            Date = date;
            IsPinned = isPinned;
            FolderId = dialog.FolderId ?? 0;
            UnreadCount = dialog.UnreadCount;
            UnreadMentionsCount = dialog.UnreadMentionsCount;
            IsMarkedUnread = dialog.UnreadMark;
            ReadInboxMaxId = dialog.ReadInboxMaxId;
            ReadOutboxMaxId = dialog.ReadOutboxMaxId;
            Draft = dialog.Draft as DraftMessage;
            var own = dialog.NotifySettings;
            MuteUntil = own?.MuteUntil ?? defaults?.MuteUntil ?? 0;
            IsSilent = own?.Silent ?? defaults?.Silent ?? false;
            ShowsText = own?.ShowPreviews ?? defaults?.ShowPreviews ?? true;
        }

        public PeerId Id { get; }

        /// <summary>Имя или название; null, если сервер его ещё не сообщил, пустая строка — удалённый аккаунт.</summary>
        public string Title { get; }

        /// <summary>null, если сообщений нет или последнее удалено, а предыдущее ещё не загружено.</summary>
        public MessageBase LastMessage { get; }

        /// <summary>Время последнего события, секунды с 1970 года. По нему отсортирован список.</summary>
        public int Date { get; }

        /// <summary>Закреплён в том списке, из которого взята строка: в каждой папке закреплённые свои.</summary>
        public bool IsPinned { get; }

        /// <summary>0 — основной список, 1 — архив.</summary>
        public int FolderId { get; }

        public int UnreadCount { get; }
        public int UnreadMentionsCount { get; }

        /// <summary>Пользователь сам пометил чат непрочитанным, хотя новых сообщений нет.</summary>
        public bool IsMarkedUnread { get; }

        /// <summary>До какого входящего сообщения чат прочитан.</summary>
        public int ReadInboxMaxId { get; }

        /// <summary>До какого исходящего сообщения чат прочитал собеседник.</summary>
        public int ReadOutboxMaxId { get; }

        public DraftMessage Draft { get; }

        /// <summary>До какого времени уведомления отключены, секунды с 1970 года; 0 — включены.</summary>
        public int MuteUntil { get; }

        /// <summary>Уведомлять, но без звука.</summary>
        public bool IsSilent { get; }

        /// <summary>Можно ли показывать в уведомлении текст сообщения.</summary>
        public bool ShowsText { get; }
    }
}
