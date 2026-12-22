using Golub.TL.Api;

namespace Golub.Client
{
    /// <summary>Общие поля обычных и служебных сообщений: в схеме у них нет общего предка с полями.</summary>
    public static class MessageInfo
    {
        public static int Id(this MessageBase message)
        {
            return (message as Message)?.Id ?? (message as MessageService)?.Id ?? ((MessageEmpty)message).Id;
        }

        public static int Date(this MessageBase message)
        {
            return (message as Message)?.Date ?? (message as MessageService)?.Date ?? 0;
        }

        public static bool IsOutgoing(this MessageBase message)
        {
            return (message as Message)?.Out ?? (message as MessageService)?.Out ?? false;
        }

        /// <summary>
        /// Автор. В личной переписке сервер его не указывает: это собеседник или сам владелец аккаунта.
        /// Сообщение канала написано от имени канала.
        /// </summary>
        public static PeerId Author(this MessageBase message, long selfId)
        {
            var from = PeerId.From((message as Message)?.FromId ?? (message as MessageService)?.FromId);
            if (!from.IsEmpty)
                return from;
            var chat = PeerId.Of(message);
            return chat.IsUser && message.IsOutgoing() ? PeerId.User(selfId) : chat;
        }

        /// <summary>Пользователь ещё не видел сообщение, в котором его назвали. Для null — false.</summary>
        internal static bool IsUnreadMention(this MessageBase message)
        {
            var ordinary = message as Message;
            if (ordinary != null)
                return ordinary.Mentioned && ordinary.MediaUnread;
            var service = message as MessageService;
            return service != null && service.Mentioned && service.MediaUnread;
        }

        /// <summary>Содержимое просмотрено: упоминание увидели, голосовое прослушали. Обратно это не отменяется.</summary>
        internal static bool IsContentRead(this MessageBase message)
        {
            var ordinary = message as Message;
            if (ordinary != null)
                return !ordinary.MediaUnread;
            var service = message as MessageService;
            return service != null && !service.MediaUnread;
        }

        internal static void SetContentRead(this MessageBase message)
        {
            var ordinary = message as Message;
            if (ordinary != null)
                ordinary.MediaUnread = false;
            var service = message as MessageService;
            if (service != null)
                service.MediaUnread = false;
        }
    }
}
