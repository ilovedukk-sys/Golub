using System;
using System.Collections.Generic;
using System.Linq;
using Golub.Client;

namespace Golub.Screens
{
    /// <summary>Уведомление о новом в одном чате.</summary>
    public sealed class Alert
    {
        internal Alert(UnreadChat unread, IPeerNames names, bool isNewest)
        {
            Chat = unread.Chat.Id;
            Title = Texts.Title(unread.Chat.Title) + (unread.Count > 1 ? " (" + unread.Count + ")" : "");
            Text = Alerts.TextOf(unread, names);
            IsSilent = unread.Chat.IsSilent || (unread.Chat.LastMessage as TL.Api.Message)?.Silent == true;
            PopsUp = isNewest;
        }

        public PeerId Chat { get; }
        public string Title { get; }
        public string Text { get; }
        public bool IsSilent { get; }

        /// <summary>false — сразу ложится в центр уведомлений: несколько всплывающих подряд только мешали бы.</summary>
        public bool PopsUp { get; }
    }

    /// <summary>Что написать на плитке и о чём уведомить.</summary>
    public sealed class Alerts
    {
        private const int MaxNews = 5;

        /// <param name="since"><see cref="Since"/> прошлого раза; 0 — его не было, тогда уведомлений не будет.</param>
        public Alerts(Unread unread, int since)
        {
            // Последнее сообщение могли удалить; от этого прежние не становятся новыми.
            Since = Math.Max(since, unread.LastDate);
            Count = unread.Count;
            var lines = new List<string>();
            var first = unread.Chats.FirstOrDefault();
            if (first != null)
            {
                lines.Add(Texts.Title(first.Chat.Title));
                lines.Add(TextOf(first, unread.Names));
            }
            var second = unread.Chats.Skip(1).FirstOrDefault();
            if (second != null)
                lines.Add(Texts.Title(second.Chat.Title) + ": " + TextOf(second, unread.Names));
            Lines = lines;

            var news = since == 0 ? new List<UnreadChat>()
                : unread.Chats.Where(chat => chat.IsLastNew && chat.Chat.LastMessage.Date() > since).Take(MaxNews).ToList();
            // Старые первыми: в центре уведомлений последнее окажется сверху.
            News = news.Select((chat, index) => new Alert(chat, unread.Names, index == 0)).Reverse().ToList();
        }

        /// <summary>
        /// Дата, до которой обо всём уже известно. Её нужно запомнить до следующего раза. 0 — чаты ещё не загрузились,
        /// и что в них старое, а что новое, неизвестно.
        /// </summary>
        public int Since { get; }

        /// <summary>Число на плитке; 0 — непрочитанного нет.</summary>
        public int Count { get; }

        /// <summary>Строки широкой плитки: имя, сообщение и ещё один чат. Может быть меньше трёх.</summary>
        public IReadOnlyList<string> Lines { get; }

        public IReadOnlyList<Alert> News { get; }

        internal static string TextOf(UnreadChat unread, IPeerNames names)
        {
            // Чат помечен непрочитанным вручную или последнее написали с другого устройства — всё равно видно, о чём речь.
            return unread.Chat.ShowsText ? Texts.Preview(names, unread.Chat) : Texts.NewMessage;
        }
    }
}
