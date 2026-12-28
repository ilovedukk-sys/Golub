using System;
using System.Collections.Generic;
using System.Linq;
using Golub.Client;
using Golub.MTProto;
using Golub.TL.Api;

namespace Golub.Screens
{
    [Flags]
    public enum TextStyle
    {
        None = 0,
        Bold = 1,
        Italic = 2,
        Underline = 4,

        /// <summary>Моноширинный шрифт: команды и код.</summary>
        Code = 8,
    }

    /// <summary>Кусок текста с одним оформлением.</summary>
    public sealed class TextPart
    {
        internal TextPart(string text, TextStyle style, Uri link, string username, PeerId person, int messageId = 0, Proxy proxy = null, string invite = null, string start = null, string command = null)
        {
            Text = text;
            Style = style;
            Link = link;
            Username = username;
            Person = person;
            MessageId = messageId;
            Proxy = proxy;
            Invite = invite;
            Start = start;
            Command = command;
        }

        public string Text { get; }
        public TextStyle Style { get; }

        /// <summary>Адрес, который открывает система: сайт, почта или телефон. null — его нет.</summary>
        public Uri Link { get; }

        /// <summary>Упомянутый человек, группа или канал: имя пользователя без @; null — его нет.</summary>
        public string Username { get; }

        /// <summary>Упомянутый человек без имени пользователя; пустой — его нет.</summary>
        public PeerId Person { get; }

        /// <summary>Ссылка ведёт на это сообщение в чате <see cref="Username"/>; 0 — просто на чат.</summary>
        public int MessageId { get; }

        /// <summary>Ссылка предлагает подключиться через прокси; null — не предлагает.</summary>
        public Proxy Proxy { get; }

        /// <summary>Код приглашения в закрытый канал или группу; null — ссылка не о том.</summary>
        public string Invite { get; }

        /// <summary>С чем запустить бота <see cref="Username"/>; null — ссылка просто на чат.</summary>
        public string Start { get; }

        /// <summary>Команда боту, например «/start»: нажатие отправляет её. null — это не команда.</summary>
        public string Command { get; }

        public bool IsLink
        {
            get { return Command != null || Link != null || Proxy != null || Invite != null || Username != null || !Person.IsEmpty; }
        }

        /// <summary>Текст обещает не тот адрес, который откроется: перед переходом нужно показать настоящий.</summary>
        public bool IsMasked
        {
            get { return Link != null && !Text.Contains(Link.Host) && Link.Scheme.StartsWith("http", StringComparison.Ordinal); }
        }

        /// <summary>Адрес, который прислал сервер отдельно от текста.</summary>
        /// <returns>null, если открывать его небезопасно.</returns>
        internal static TextPart Of(string url)
        {
            var part = Create(url, TextStyle.None, new MessageEntityTextUrl { Url = url }, url);
            return part.IsLink ? part : null;
        }

        internal static TextPart Of(PeerId person)
        {
            return new TextPart("", TextStyle.None, null, null, person);
        }

        /// <summary>Делит текст на части по разметке сервера. Она может пересекаться и выходить за край текста.</summary>
        internal static TextPart[] Split(string text, MessageEntityBase[] entities)
        {
            var marks = (entities ?? new MessageEntityBase[0]).Select(Mark.Of).Where(mark => mark != null && mark.Start >= 0 && mark.End > mark.Start).ToList();
            if (marks.Count == 0)
                return text == "" ? new TextPart[0] : new[] { new TextPart(text, TextStyle.None, null, null, default(PeerId)) };

            var parts = new List<TextPart>();
            var edges = marks.SelectMany(mark => new[] { mark.Start, mark.End }).Concat(new[] { 0, text.Length })
                .Where(edge => edge <= text.Length).Distinct().OrderBy(edge => edge).ToList();
            for (var i = 0; i + 1 < edges.Count; i++)
            {
                var active = marks.Where(mark => mark.Start <= edges[i] && mark.End > edges[i]).ToList();
                var piece = text.Substring(edges[i], edges[i + 1] - edges[i]);
                var link = active.FirstOrDefault(mark => mark.HasLink);
                // Адрес берётся из всего выделенного текста, а не из куска, на который его могло разбить другое оформление.
                var whole = link == null ? null : text.Substring(link.Start, Math.Min(link.End, text.Length) - link.Start);
                var style = active.Aggregate(TextStyle.None, (sum, mark) => sum | mark.Style);
                parts.Add(Create(piece, style, link?.Entity, whole));
            }
            return parts.ToArray();
        }

        private static TextPart Create(string piece, TextStyle style, MessageEntityBase entity, string whole)
        {
            if (entity is MessageEntityBotCommand)
                return new TextPart(piece, style, null, null, default(PeerId), command: whole);
            string address = null, username = null;
            var person = default(PeerId);
            if (entity is MessageEntityMention)
                username = whole.TrimStart('@');
            else if (entity is MessageEntityMentionName)
                person = PeerId.User(((MessageEntityMentionName)entity).UserId);
            else if (entity is MessageEntityEmail)
                address = "mailto:" + whole;
            else if (entity is MessageEntityPhone)
                address = "tel:" + whole.Replace(" ", "");
            else if (entity is MessageEntityUrl)
                address = whole.Contains("://") ? whole : "http://" + whole;
            else if (entity is MessageEntityTextUrl)
                address = ((MessageEntityTextUrl)entity).Url;

            var proxy = address == null ? null : Proxy.Parse(address);
            Uri link;
            if (proxy != null || address == null || !Uri.TryCreate(address, UriKind.Absolute, out link))
                link = null;
            var invite = link == null ? null : InviteIn(link);
            var messageId = 0;
            string start = null;
            if (link != null && invite == null)
            {
                username = ChatIn(link, out messageId);
                start = username == null ? null : Parameter(link, "start");
            }
            if (invite != null || username != null || link != null && !IsSafe(link))
                link = null;
            return new TextPart(piece, style, link, username, person, messageId, proxy, invite, start);
        }

        // Другие схемы запускают программы телефона, а адрес прислал неизвестно кто.
        private static bool IsSafe(Uri link)
        {
            return link.Scheme == "http" || link.Scheme == "https" || link.Scheme == "mailto" || link.Scheme == "tel";
        }

        private static bool IsTelegram(Uri link)
        {
            return (link.Scheme == "http" || link.Scheme == "https") && (link.Host == "t.me" || link.Host == "telegram.me" || link.Host == "www.t.me");
        }

        /// <summary>Приглашения: t.me/+код, прежний вид t.me/joinchat/код и tg://join?invite=код.</summary>
        /// <returns>Код или null.</returns>
        private static string InviteIn(Uri link)
        {
            string code = null;
            if (IsTelegram(link))
            {
                var path = Uri.UnescapeDataString(link.AbsolutePath).Trim('/').Split('/');
                if (path.Length == 1 && path[0].StartsWith("+", StringComparison.Ordinal))
                    code = path[0].Substring(1);
                else if (path.Length == 2 && path[0] == "joinchat")
                    code = path[1];
            }
            else if (link.Scheme == "tg" && link.Host == "join")
            {
                code = Parameter(link, "invite");
            }
            // Из одних цифр состоит не приглашение, а номер телефона: t.me/+79990000000.
            return code == null || code.All(char.IsDigit) || !IsCode(code) ? null : code;
        }

        /// <returns>null, если такого параметра в адресе нет или в нём что-то кроме латинских букв, цифр, «-» и «_».</returns>
        private static string Parameter(Uri link, string name)
        {
            var value = link.Query.TrimStart('?').Split('&').Where(pair => pair.StartsWith(name + "=", StringComparison.Ordinal)).Select(pair => pair.Substring(name.Length + 1)).FirstOrDefault();
            return value != null && IsCode(value) ? value : null;
        }

        private static bool IsCode(string text)
        {
            return text != "" && text.All(c => c == '_' || c == '-' || c < 128 && char.IsLetterOrDigit(c));
        }

        /// <summary>Ссылки t.me/имя, t.me/имя/номер и tg://resolve?domain=имя ведут в чат, который открывается прямо здесь.</summary>
        /// <returns>Имя пользователя или null.</returns>
        private static string ChatIn(Uri link, out int messageId)
        {
            messageId = 0;
            if (link.Scheme == "tg" && link.Host == "resolve")
            {
                var domain = Parameter(link, "domain");
                int.TryParse(Parameter(link, "post") ?? "", out messageId);
                return domain == null || domain.Length < 4 ? null : domain;
            }
            if (!IsTelegram(link))
                return null;
            var path = link.AbsolutePath.Trim('/').Split('/');
            var name = path[0];
            var isName = name.Length >= 4 && name.All(c => c == '_' || c < 128 && char.IsLetterOrDigit(c));
            return isName && (path.Length == 1 || path.Length == 2 && int.TryParse(path[1], out messageId) && messageId > 0) && !Reserved.Contains(name) ? name : null;
        }

        // Эти слова в ссылках t.me — не имена, а команды.
        private static readonly string[] Reserved = { "joinchat", "addstickers", "addemoji", "addlist", "addtheme", "setlanguage", "share", "proxy", "socks", "login", "confirmphone", "invoice", "giftcode", "boost" };

        private sealed class Mark
        {
            public MessageEntityBase Entity;
            public int Start;
            public int End;
            public TextStyle Style;
            public bool HasLink;

            /// <returns>null, если это оформление приложение не показывает.</returns>
            public static Mark Of(MessageEntityBase entity)
            {
                var bold = entity as MessageEntityBold;
                if (bold != null)
                    return Create(entity, bold.Offset, bold.Length, TextStyle.Bold);
                var italic = entity as MessageEntityItalic;
                if (italic != null)
                    return Create(entity, italic.Offset, italic.Length, TextStyle.Italic);
                var underline = entity as MessageEntityUnderline;
                if (underline != null)
                    return Create(entity, underline.Offset, underline.Length, TextStyle.Underline);
                var code = entity as MessageEntityCode;
                if (code != null)
                    return Create(entity, code.Offset, code.Length, TextStyle.Code);
                var pre = entity as MessageEntityPre;
                if (pre != null)
                    return Create(entity, pre.Offset, pre.Length, TextStyle.Code);
                var url = entity as MessageEntityUrl;
                if (url != null)
                    return Create(entity, url.Offset, url.Length, TextStyle.None, true);
                var textUrl = entity as MessageEntityTextUrl;
                if (textUrl != null)
                    return Create(entity, textUrl.Offset, textUrl.Length, TextStyle.None, true);
                var mention = entity as MessageEntityMention;
                if (mention != null)
                    return Create(entity, mention.Offset, mention.Length, TextStyle.None, true);
                var person = entity as MessageEntityMentionName;
                if (person != null)
                    return Create(entity, person.Offset, person.Length, TextStyle.None, true);
                var command = entity as MessageEntityBotCommand;
                if (command != null)
                    return Create(entity, command.Offset, command.Length, TextStyle.None, true);
                var email = entity as MessageEntityEmail;
                if (email != null)
                    return Create(entity, email.Offset, email.Length, TextStyle.None, true);
                var phone = entity as MessageEntityPhone;
                return phone == null ? null : Create(entity, phone.Offset, phone.Length, TextStyle.None, true);
            }

            private static Mark Create(MessageEntityBase entity, int offset, int length, TextStyle style, bool hasLink = false)
            {
                return new Mark { Entity = entity, Start = offset, End = offset + length, Style = style, HasLink = hasLink };
            }
        }
    }
}
