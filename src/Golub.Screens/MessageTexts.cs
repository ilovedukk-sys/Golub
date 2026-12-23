using System.Linq;
using Golub.Client;
using Golub.TL.Api;

namespace Golub.Screens
{
    public static partial class Texts
    {
        internal static string You { get { return T("Вы", "You"); } }

        /// <summary>Содержимое сообщения одной строкой: вложение и текст. Для списка чатов и ответов.</summary>
        public static string Describe(IPeerNames names, MessageBase message)
        {
            var service = message as MessageService;
            if (service != null)
                return Describe(names, service);
            var ordinary = message as Message;
            if (ordinary == null)
                return "";
            var media = Describe(ordinary.Media);
            var text = ordinary.MessageValue.Replace('\n', ' ');
            return media == null ? text : text == "" ? media : media + ", " + text;
        }

        /// <summary>Последнее сообщение чата: для списка чатов, плитки и уведомлений.</summary>
        internal static string Preview(IPeerNames names, ChatItem chat)
        {
            var message = chat.LastMessage;
            if (message == null)
                return "";
            var text = Describe(names, message);
            if (message.IsOutgoing())
                return You + ": " + text;
            // В личном чате и так ясно, кто пишет, а в канале пишет сам канал.
            var author = message.Author(names.SelfId);
            return chat.Id.IsUser || author == chat.Id ? text : Title(names.GetTitle(author)) + ": " + text;
        }

        /// <returns>null, если вложения нет или это просто ссылка в тексте.</returns>
        internal static string Describe(MessageMediaBase media)
        {
            if (media == null || media is MessageMediaEmpty || media is MessageMediaWebPage)
                return null;
            if (media is MessageMediaPhoto)
                return T("фото", "photo");
            var document = (media as MessageMediaDocument)?.Document as Document;
            if (document != null)
                return Describe(document);
            if (media is MessageMediaDocument)
                return T("файл удалён", "deleted file");
            if (media is MessageMediaGeo || media is MessageMediaGeoLive)
                return T("место на карте", "location");
            var venue = media as MessageMediaVenue;
            if (venue != null)
                return venue.Title;
            var contact = media as MessageMediaContact;
            if (contact != null)
                return T("контакт: ", "contact: ") + (contact.FirstName + " " + contact.LastName).Trim() + ", +" + contact.PhoneNumber.TrimStart('+');
            var poll = media as MessageMediaPoll;
            if (poll != null)
                return T("опрос: ", "poll: ") + poll.Poll.Question.Text;
            var dice = media as MessageMediaDice;
            return dice != null ? dice.Emoticon + " " + dice.Value : T("вложение, которое приложение не показывает", "an attachment this app cannot show");
        }

        private static string Describe(Document document)
        {
            var sticker = document.Attributes.OfType<DocumentAttributeSticker>().FirstOrDefault();
            if (sticker != null)
                return Sticker(sticker.Alt);
            if (document.Attributes.OfType<DocumentAttributeAnimated>().Any())
                return "GIF";
            var video = document.Attributes.OfType<DocumentAttributeVideo>().FirstOrDefault();
            if (video != null)
                return (video.RoundMessage ? T("видеосообщение ", "video message ") : T("видео ", "video ")) + Length(video.Duration);
            var audio = document.Attributes.OfType<DocumentAttributeAudio>().FirstOrDefault();
            if (audio != null && audio.Voice)
                return VoiceMessage + Length(audio.Duration);
            var title = string.Join(" — ", new[] { audio?.Performer, audio?.Title }.Where(part => !string.IsNullOrEmpty(part)));
            var name = document.Attributes.OfType<DocumentAttributeFilename>().FirstOrDefault()?.FileName;
            return title != "" ? title : !string.IsNullOrEmpty(name) ? name : T("файл", "file");
        }

        // Пол человека неизвестен, поэтому события описаны в настоящем времени.
        private static string Describe(IPeerNames names, MessageService message)
        {
            var author = message.Author(names.SelfId);
            var who = message.IsOutgoing() ? You : Title(names.GetTitle(author));
            switch (message.Action.Constructor)
            {
                case MessageActionChatCreate.TLId:
                    return who + T(" — новая группа «", " created the group “") + ((MessageActionChatCreate)message.Action).Title + T("»", "”");
                case MessageActionChannelCreate.TLId:
                    return T("Создано: «", "Created: “") + ((MessageActionChannelCreate)message.Action).Title + T("»", "”");
                case MessageActionChatEditTitle.TLId:
                    return who + T(" — новое название: «", " changed the title to “") + ((MessageActionChatEditTitle)message.Action).Title + T("»", "”");
                case MessageActionChatEditPhoto.TLId:
                    return who + T(" — новое фото группы", " changed the group photo");
                case MessageActionChatDeletePhoto.TLId:
                    return who + T(" — фото группы удалено", " removed the group photo");
                case MessageActionChatAddUser.TLId:
                    var added = ((MessageActionChatAddUser)message.Action).Users.Select(PeerId.User).ToArray();
                    if (added.Length == 1 && added[0] == author)
                        return T("В группе: ", "Joined the group: ") + who;
                    return who + T(" — приглашение: ", " added ") + string.Join(", ", added.Select(id => Title(names.GetTitle(id))));
                case MessageActionChatDeleteUser.TLId:
                    var removed = PeerId.User(((MessageActionChatDeleteUser)message.Action).UserId);
                    return removed == author
                        ? T("Выход из группы: ", "Left the group: ") + who
                        : who + T(" — исключение: ", " removed ") + Title(names.GetTitle(removed));
                case MessageActionChatJoinedByLink.TLId:
                case MessageActionChatJoinedByRequest.TLId:
                    return T("В группе по ссылке: ", "Joined by link: ") + who;
                case MessageActionChatMigrateTo.TLId:
                case MessageActionChannelMigrateFrom.TLId:
                    return T("Группа стала супергруппой", "The group became a supergroup");
                case MessageActionPinMessage.TLId:
                    return who + T(" — закреплено сообщение", " pinned a message");
                case MessageActionHistoryClear.TLId:
                    return T("История очищена", "History cleared");
                case MessageActionPhoneCall.TLId:
                    var call = (MessageActionPhoneCall)message.Action;
                    return call.Duration == null
                        ? message.IsOutgoing() ? T("Звонок без ответа", "Unanswered call") : T("Пропущенный звонок", "Missed call")
                        : T("Звонок ", "Call ") + Length(call.Duration.Value);
                case MessageActionScreenshotTaken.TLId:
                    return who + T(" — снимок экрана", " took a screenshot");
                case MessageActionContactSignUp.TLId:
                    return who + T(" теперь в Telegram", " joined Telegram");
                case MessageActionGroupCall.TLId:
                case MessageActionInviteToGroupCall.TLId:
                case MessageActionGroupCallScheduled.TLId:
                    return T("Видеочат", "Video chat");
                case MessageActionSetMessagesTTL.TLId:
                    return T("Изменён срок автоудаления сообщений", "The auto-delete timer was changed");
                case MessageActionCustomAction.TLId:
                    return ((MessageActionCustomAction)message.Action).Message;
                default:
                    return T("Событие, которое приложение не показывает", "An event this app cannot show");
            }
        }

        /// <summary>Вместо текста, если показывать его пользователь не разрешил.</summary>
        internal static string NewMessage { get { return T("новое сообщение", "new message"); } }
        internal static string Sponsored { get { return T("реклама", "sponsored"); } }
        internal static string Recommended { get { return T("рекомендуем", "recommended"); } }
        internal static string AdReported { get { return T("Спасибо! Эта реклама больше не появится.", "Thank you! You will not see this ad again."); } }
        internal static string VoiceMessage { get { return T("голосовое ", "voice message "); } }

        internal static string Sticker(string emoji)
        {
            return (T("стикер ", "sticker ") + emoji).Trim();
        }

        internal static string Edited { get { return T("изм. ", "edited "); } }
        public static string NewMessages { get { return T("новые сообщения", "new messages"); } }
        internal static string Reply { get { return T("ответ: ", "reply to "); } }
        internal static string Edit { get { return T("правка сообщения", "editing"); } }

        internal static string ForwardedFrom(string name)
        {
            return T("переслано от: ", "forwarded from ") + name;
        }
    }
}
