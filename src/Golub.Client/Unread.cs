using System;
using System.Collections.Generic;
using System.Linq;

namespace Golub.Client
{
    /// <summary>Чат, где есть непрочитанное.</summary>
    public sealed class UnreadChat
    {
        internal UnreadChat(ChatItem chat, int count, bool isLastNew)
        {
            Chat = chat;
            Count = count;
            IsLastNew = isLastNew;
        }

        public ChatItem Chat { get; }

        /// <summary>Сколько непрочитанных, а если уведомления чата отключены — сколько упоминаний.</summary>
        public int Count { get; }

        /// <summary>Последнее сообщение не прочитано, и о нём стоит сообщить.</summary>
        public bool IsLastNew { get; }
    }

    /// <summary>Непрочитанное во всех чатах, кроме тех, где уведомления отключены. Снимок.</summary>
    public sealed class Unread
    {
        private static readonly DateTime UnixStart = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        internal Unread(IReadOnlyList<ChatItem> chats, IPeerNames names, DateTime serverTime)
        {
            Names = names;
            LastDate = chats.Select(chat => chat.LastMessage?.Date() ?? 0).DefaultIfEmpty().Max();
            var time = (serverTime - UnixStart).TotalSeconds;
            Chats = chats.Select(chat => Of(chat, chat.MuteUntil > time)).Where(chat => chat != null).OrderByDescending(chat => chat.Chat.Date).ToList();
            Count = Chats.Sum(chat => chat.Count);
        }

        public IPeerNames Names { get; }

        /// <summary>Сначала те, где писали недавно.</summary>
        public IReadOnlyList<UnreadChat> Chats { get; }

        public int Count { get; }

        /// <summary>Дата самого нового из известных сообщений, даже прочитанных. Всё, что позже, приложение ещё не видело.</summary>
        public int LastDate { get; }

        private static UnreadChat Of(ChatItem chat, bool isMuted)
        {
            var count = isMuted ? chat.UnreadMentionsCount : Math.Max(chat.UnreadCount, chat.IsMarkedUnread ? 1 : 0);
            if (count == 0)
                return null;
            var last = chat.LastMessage;
            var isLastNew = last != null && !last.IsOutgoing() && last.Id() > chat.ReadInboxMaxId && (!isMuted || last.IsUnreadMention());
            return new UnreadChat(chat, count, isLastNew);
        }
    }
}
