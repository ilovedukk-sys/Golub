using System;
using Golub.TL.Api;

namespace Golub.Client
{
    /// <summary>
    /// Адрес человека, группы или канала одним числом: пользователь — id, обычная группа — минус id,
    /// канал или супергруппа — минус (10^12 + id). Так же адреса записывают Bot API и TDLib.
    /// </summary>
    public struct PeerId : IEquatable<PeerId>
    {
        private const long ChannelBase = -1000000000000;

        public PeerId(long value)
        {
            Value = value;
        }

        public long Value { get; }

        public bool IsEmpty
        {
            get { return Value == 0; }
        }

        public bool IsUser
        {
            get { return Value > 0; }
        }

        public bool IsGroup
        {
            get { return Value < 0 && Value > ChannelBase; }
        }

        /// <summary>Канал или супергруппа: у них своя нумерация сообщений и свой счётчик обновлений.</summary>
        public bool IsChannel
        {
            get { return Value < ChannelBase; }
        }

        /// <summary>Номер, каким его знает API.</summary>
        public long Id
        {
            get { return IsUser ? Value : IsChannel ? ChannelBase - Value : -Value; }
        }

        public static PeerId User(long id)
        {
            return new PeerId(id);
        }

        public static PeerId Group(long id)
        {
            return new PeerId(-id);
        }

        public static PeerId Channel(long id)
        {
            return new PeerId(ChannelBase - id);
        }

        /// <returns>Пустой адрес для null.</returns>
        public static PeerId From(PeerBase peer)
        {
            var user = peer as PeerUser;
            if (user != null)
                return User(user.UserId);
            var group = peer as PeerChat;
            if (group != null)
                return Group(group.ChatId);
            var channel = peer as PeerChannel;
            return channel != null ? Channel(channel.ChannelId) : default(PeerId);
        }

        /// <param name="selfId">Владелец аккаунта: чат с собой обозначается отдельно.</param>
        internal static PeerId From(InputPeerBase peer, long selfId)
        {
            switch (peer.Constructor)
            {
                case InputPeerSelf.TLId:
                    return User(selfId);
                case InputPeerUser.TLId:
                    return User(((InputPeerUser)peer).UserId);
                case InputPeerUserFromMessage.TLId:
                    return User(((InputPeerUserFromMessage)peer).UserId);
                case InputPeerChat.TLId:
                    return Group(((InputPeerChat)peer).ChatId);
                case InputPeerChannel.TLId:
                    return Channel(((InputPeerChannel)peer).ChannelId);
                case InputPeerChannelFromMessage.TLId:
                    return Channel(((InputPeerChannelFromMessage)peer).ChannelId);
                default:
                    return default(PeerId);
            }
        }

        /// <returns>Пустой адрес, если это не группа и не канал.</returns>
        public static PeerId From(ChatBase group)
        {
            return Peers.IdOf(group);
        }

        /// <summary>Чат, в котором находится сообщение.</summary>
        public static PeerId Of(MessageBase message)
        {
            var ordinary = message as Message;
            if (ordinary != null)
                return From(ordinary.PeerId);
            var service = message as MessageService;
            return service != null ? From(service.PeerId) : From(((MessageEmpty)message).PeerId);
        }

        public PeerBase ToPeer()
        {
            if (IsUser)
                return new PeerUser { UserId = Id };
            if (IsChannel)
                return new PeerChannel { ChannelId = Id };
            return new PeerChat { ChatId = Id };
        }

        public bool Equals(PeerId other)
        {
            return Value == other.Value;
        }

        public override bool Equals(object obj)
        {
            return obj is PeerId && Equals((PeerId)obj);
        }

        public override int GetHashCode()
        {
            return Value.GetHashCode();
        }

        public override string ToString()
        {
            return Value.ToString();
        }

        public static bool operator ==(PeerId a, PeerId b)
        {
            return a.Value == b.Value;
        }

        public static bool operator !=(PeerId a, PeerId b)
        {
            return a.Value != b.Value;
        }
    }
}
