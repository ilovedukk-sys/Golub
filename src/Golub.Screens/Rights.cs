using Golub.Client;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>Что пользователю разрешено в чате. Окончательно решает сервер, это лишь прячет бесполезные кнопки.</summary>
    internal static class Rights
    {
        public static bool CanWrite(TelegramClient client, PeerId chat)
        {
            if (chat.IsUser)
                return client.GetUser(chat.Id)?.Deleted != true;
            var group = client.GetGroup(chat);
            var basic = group as Chat;
            if (basic != null)
                return !basic.Left && !basic.Deactivated && (basic.Creator || basic.AdminRights != null || !IsMuted(basic.DefaultBannedRights));
            var channel = group as Channel;
            if (channel == null)
                return false; // доступ закрыт или о чате ещё ничего не известно
            if (channel.Broadcast)
                return channel.Creator || channel.AdminRights != null && channel.AdminRights.PostMessages;
            return channel.Creator || channel.AdminRights != null ||
                   (!channel.Left || !channel.JoinToSend) && !IsMuted(channel.BannedRights) && !IsMuted(channel.DefaultBannedRights);
        }

        /// <returns>Канал или супергруппа, где аккаунт не состоит, но может вступить; иначе null.</returns>
        public static Channel Joinable(TelegramClient client, PeerId chat)
        {
            var channel = client.GetGroup(chat) as Channel;
            // В неполных сведениях (min) не сказано, состоит ли аккаунт в канале. Полные придут вместе с историей.
            return channel != null && channel.Left && !channel.Min && !channel.Monoforum && client.CanReach(chat) ? channel : null;
        }

        /// <returns>Channel или Chat, откуда аккаунт может выйти; иначе null.</returns>
        public static ChatBase Leavable(TelegramClient client, PeerId chat)
        {
            var group = client.GetGroup(chat);
            var basic = group as Chat;
            if (basic != null)
                return !basic.Left && !basic.Deactivated ? basic : null;
            var channel = group as Channel;
            // Владельца сервер не отпускает: сначала канал нужно кому-нибудь передать.
            return channel != null && !channel.Left && !channel.Min && !channel.Monoforum && !channel.Creator ? channel : null;
        }

        private static bool IsMuted(ChatBannedRights rights)
        {
            return rights != null && (rights.SendMessages || rights.SendPlain);
        }
    }
}
