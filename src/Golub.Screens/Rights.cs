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

        private static bool IsMuted(ChatBannedRights rights)
        {
            return rights != null && (rights.SendMessages || rights.SendPlain);
        }
    }
}
