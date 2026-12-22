using Golub.TL.Api;

namespace Golub.Client
{
    /// <summary>Сообщения в сокращённом виде: сервер опускает то, что клиент восстановит сам.</summary>
    internal static class ShortMessages
    {
        public static UpdateNewMessage Expand(UpdateShortMessage update, long selfId)
        {
            return New(update.Pts, update.PtsCount, new Message
            {
                Out = update.Out,
                Mentioned = update.Mentioned,
                MediaUnread = update.MediaUnread,
                Silent = update.Silent,
                Id = update.Id,
                FromId = new PeerUser { UserId = update.Out ? selfId : update.UserId },
                PeerId = new PeerUser { UserId = update.UserId },
                MessageValue = update.Message,
                Date = update.Date,
                FwdFrom = update.FwdFrom,
                ViaBotId = update.ViaBotId,
                ReplyTo = update.ReplyTo,
                Entities = update.Entities,
                TtlPeriod = update.TtlPeriod,
            });
        }

        public static UpdateNewMessage Expand(UpdateShortChatMessage update)
        {
            return New(update.Pts, update.PtsCount, new Message
            {
                Out = update.Out,
                Mentioned = update.Mentioned,
                MediaUnread = update.MediaUnread,
                Silent = update.Silent,
                Id = update.Id,
                FromId = new PeerUser { UserId = update.FromId },
                PeerId = new PeerChat { ChatId = update.ChatId },
                MessageValue = update.Message,
                Date = update.Date,
                FwdFrom = update.FwdFrom,
                ViaBotId = update.ViaBotId,
                ReplyTo = update.ReplyTo,
                Entities = update.Entities,
                TtlPeriod = update.TtlPeriod,
            });
        }

        /// <summary>Ответ на отправку текста: всё остальное известно из самого запроса.</summary>
        public static UpdateNewMessage Expand(UpdateShortSentMessage update, OutgoingMessage sent, long selfId)
        {
            return New(update.Pts, update.PtsCount, new Message
            {
                Out = update.Out,
                Id = update.Id,
                FromId = new PeerUser { UserId = selfId },
                PeerId = sent.Chat.ToPeer(),
                MessageValue = sent.Text,
                Date = update.Date,
                ReplyTo = sent.ReplyTo == null ? null : new MessageReplyHeader { ReplyToMsgId = sent.ReplyTo },
                Media = update.Media,
                Entities = update.Entities,
                TtlPeriod = update.TtlPeriod,
            });
        }

        private static UpdateNewMessage New(int pts, int count, Message message)
        {
            return new UpdateNewMessage { Message = message, Pts = pts, PtsCount = count };
        }
    }
}
