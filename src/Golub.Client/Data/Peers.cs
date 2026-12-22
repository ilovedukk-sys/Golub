using System;
using System.Collections.Generic;
using Golub.TL;
using Golub.TL.Api;

namespace Golub.Client
{
    /// <summary>
    /// Люди, группы и каналы, о которых сообщал сервер. Обратиться к ним можно только вместе с access_hash,
    /// поэтому всех встреченных нужно помнить: https://core.telegram.org/api/peers
    /// Вызывается под общей блокировкой.
    /// </summary>
    internal sealed class Peers
    {
        private readonly Database _database;
        private readonly Dictionary<long, User> _users = new Dictionary<long, User>();
        private readonly Dictionary<PeerId, ChatBase> _groups = new Dictionary<PeerId, ChatBase>();

        public Peers(Database database, long selfId)
        {
            _database = database;
            SelfId = selfId;
        }

        public long SelfId { get; }

        public User User(long id)
        {
            User user;
            if (_users.TryGetValue(id, out user))
                return user;
            var stored = _database.Get(new DbKey(Table.User, id));
            if (stored != null)
                _users.Add(id, user = (User)UserBase.Read(new TLReader(stored)));
            return user;
        }

        /// <returns>Chat, ChatForbidden, Channel, ChannelForbidden или null.</returns>
        public ChatBase Group(PeerId id)
        {
            ChatBase group;
            if (_groups.TryGetValue(id, out group))
                return group;
            var stored = _database.Get(new DbKey(Table.Group, id.Value));
            if (stored != null)
                _groups.Add(id, group = ChatBase.Read(new TLReader(stored)));
            return group;
        }

        public bool Knows(PeerId id)
        {
            return id.IsUser ? User(id.Id) != null : Group(id) != null;
        }

        /// <returns>Имя, название или null, если о собеседнике ничего не известно.</returns>
        public string Title(PeerId id)
        {
            return id.IsUser ? TitleOf(User(id.Id)) : TitleOf(Group(id));
        }

        public static string TitleOf(User user)
        {
            return user == null ? null : ((user.FirstName ?? "") + " " + (user.LastName ?? "")).Trim();
        }

        public static string TitleOf(ChatBase group)
        {
            return (group as Chat)?.Title ?? (group as Channel)?.Title ?? (group as ChatForbidden)?.Title ?? (group as ChannelForbidden)?.Title;
        }

        /// <summary>Аккаунт больше не участник канала: обновлений и доступа к истории нет.</summary>
        public bool IsLeftChannel(PeerId id)
        {
            var group = Group(id);
            return group is ChannelForbidden || (group as Channel)?.Left == true;
        }

        /// <summary>Группа превратилась в супергруппу: вместо неё в списке чатов стоит новая.</summary>
        public bool IsMigratedGroup(PeerId id)
        {
            var group = Group(id) as Chat;
            return group != null && group.Deactivated && group.MigratedTo != null;
        }

        #region Обращение к API

        /// <returns>null, если обратиться нельзя: неизвестен access_hash.</returns>
        public InputPeerBase InputPeer(PeerId id)
        {
            if (id.IsUser)
            {
                if (id.Id == SelfId)
                    return new InputPeerSelf();
                var user = User(id.Id);
                if (HasFullHash(user))
                    return new InputPeerUser { UserId = id.Id, AccessHash = user.AccessHash.Value };
                var seenIn = SeenIn(id);
                return seenIn == null ? null : new InputPeerUserFromMessage { Peer = seenIn.Item1, MsgId = seenIn.Item2, UserId = id.Id };
            }
            if (id.IsChannel)
            {
                var channel = InputChannel(id);
                var full = channel as InputChannel;
                if (full != null)
                    return new InputPeerChannel { ChannelId = full.ChannelId, AccessHash = full.AccessHash };
                var fromMessage = channel as InputChannelFromMessage;
                return fromMessage == null ? null
                    : new InputPeerChannelFromMessage { Peer = fromMessage.Peer, MsgId = fromMessage.MsgId, ChannelId = fromMessage.ChannelId };
            }
            return new InputPeerChat { ChatId = id.Id };
        }

        /// <returns>null, если обратиться нельзя.</returns>
        public InputUserBase InputUser(PeerId id)
        {
            var peer = InputPeer(id);
            var user = peer as InputPeerUser;
            if (user != null)
                return new InputUser { UserId = user.UserId, AccessHash = user.AccessHash };
            var seen = peer as InputPeerUserFromMessage;
            if (seen != null)
                return new InputUserFromMessage { Peer = seen.Peer, MsgId = seen.MsgId, UserId = seen.UserId };
            return peer is InputPeerSelf ? new InputUserSelf() : null;
        }

        /// <returns>null, если обратиться нельзя: неизвестен access_hash.</returns>
        public InputChannelBase InputChannel(PeerId id)
        {
            var group = Group(id);
            var channel = group as Channel;
            if (channel != null && !channel.Min && channel.AccessHash != null)
                return new InputChannel { ChannelId = id.Id, AccessHash = channel.AccessHash.Value };
            var forbidden = group as ChannelForbidden;
            if (forbidden != null)
                return new InputChannel { ChannelId = id.Id, AccessHash = forbidden.AccessHash };
            var seenIn = SeenIn(id);
            return seenIn == null ? null : new InputChannelFromMessage { Peer = seenIn.Item1, MsgId = seenIn.Item2, ChannelId = id.Id };
        }

        /// <summary>
        /// Запоминает, где встретился собеседник, о котором сервер прислал неполные сведения (min).
        /// Обратиться к нему можно только через это сообщение: https://core.telegram.org/api/min
        /// </summary>
        public void RememberContext(MessageBase message)
        {
            var ordinary = message as Message;
            if (ordinary != null)
            {
                RememberContext(ordinary.FromId, ordinary.PeerId, ordinary.Id);
                RememberContext(ordinary.FwdFrom?.FromId, ordinary.PeerId, ordinary.Id);
            }
            var service = message as MessageService;
            if (service != null)
                RememberContext(service.FromId, service.PeerId, service.Id);
        }

        private void RememberContext(PeerBase peer, PeerBase chat, int messageId)
        {
            var id = PeerId.From(peer);
            var isMin = id.IsUser ? User(id.Id) != null && !HasFullHash(User(id.Id)) : (Group(id) as Channel)?.Min == true;
            if (!isMin)
                return;
            var w = new TLWriter();
            w.WriteInt64(PeerId.From(chat).Value);
            w.WriteInt32(messageId);
            _database.Put(new DbKey(Table.SeenIn, id.Value), w.ToArray());
        }

        private Tuple<InputPeerBase, int> SeenIn(PeerId id)
        {
            var stored = _database.Get(new DbKey(Table.SeenIn, id.Value));
            if (stored == null)
                return null;
            var r = new TLReader(stored);
            var chat = new PeerId(r.ReadInt64());
            // Чат, известный только через другой чат, уже не поможет; заодно это исключает бесконечный круг.
            if (chat == id || _database.Get(new DbKey(Table.SeenIn, chat.Value)) != null)
                return null;
            var input = InputPeer(chat);
            return input == null ? null : Tuple.Create(input, r.ReadInt32());
        }

        // Правило из документации конструктора user: пустой, но заданный телефон у min означает настоящий access_hash.
        private static bool HasFullHash(User user)
        {
            return user?.AccessHash != null && (!user.Min || user.Phone == "");
        }

        #endregion

        #region Сведения от сервера

        /// <returns>Чьи имя, фото или права изменились.</returns>
        public List<PeerId> Merge(IEnumerable<UserBase> users, IEnumerable<ChatBase> groups)
        {
            var changed = new List<PeerId>();
            foreach (var item in users)
            {
                var user = item as User;
                if (user != null && Merge(user))
                    changed.Add(PeerId.User(user.Id));
            }
            foreach (var group in groups)
            {
                var id = IdOf(group);
                if (!id.IsEmpty && Merge(id, group))
                    changed.Add(id);
            }
            return changed;
        }

        /// <summary>Состояние «в сети» меняется слишком часто, чтобы каждый раз писать его на диск.</summary>
        public bool SetStatus(long userId, UserStatusBase status)
        {
            var user = User(userId);
            if (user == null)
                return false;
            user.Status = status;
            return true;
        }

        public bool SetName(UpdateUserName update)
        {
            var user = User(update.UserId);
            if (user == null)
                return false;
            user.FirstName = update.FirstName;
            user.LastName = update.LastName;
            user.Username = null;
            user.Usernames = update.Usernames;
            Save(user);
            return true;
        }

        public bool SetPhone(long userId, string phone)
        {
            var user = User(userId);
            if (user == null)
                return false;
            user.Phone = phone;
            Save(user);
            return true;
        }

        private bool Merge(User update)
        {
            var known = User(update.Id);
            if (known != null)
            {
                if (update.Min && !known.Min)
                {
                    MergeMin(known, update);
                    return Save(known);
                }
                if (!HasFullHash(update) && HasFullHash(known))
                {
                    // Обращаться к человеку по-прежнему можно с прежним access_hash.
                    update.AccessHash = known.AccessHash;
                    if (update.Min)
                        update.Phone = "";
                }
            }
            _users[update.Id] = update;
            if (HasFullHash(update))
                _database.Remove(new DbKey(Table.SeenIn, update.Id));
            return Save(update);
        }

        // Неполные сведения не должны затирать полные. Перечень полей — из документации конструктора user.
        private static void MergeMin(User known, User update)
        {
            known.Deleted = update.Deleted;
            known.Bot = update.Bot;
            known.Verified = update.Verified;
            known.Restricted = update.Restricted;
            known.RestrictionReason = update.RestrictionReason;
            known.Support = update.Support;
            known.Scam = update.Scam;
            known.Fake = update.Fake;
            known.Premium = update.Premium;
            if (update.ApplyMinPhoto)
                known.Photo = update.Photo;
            if (known.Status == null || known.Status is UserStatusEmpty)
                known.Status = update.Status;
        }

        private bool Merge(PeerId id, ChatBase group)
        {
            var update = group as Channel;
            var known = Group(id) as Channel;
            if (update != null && known != null)
            {
                if (update.Min && !known.Min)
                {
                    MergeMin(known, update);
                    return Save(id, known);
                }
                update.AccessHash = update.AccessHash ?? known.AccessHash;
            }
            _groups[id] = group;
            if (update != null && !update.Min)
                _database.Remove(new DbKey(Table.SeenIn, id.Value));
            return Save(id, group);
        }

        // Перечень полей — из документации конструктора channel.
        private static void MergeMin(Channel known, Channel update)
        {
            known.Title = update.Title;
            known.Megagroup = update.Megagroup;
            known.Color = update.Color;
            known.Photo = update.Photo;
            known.Username = update.Username;
            known.Usernames = update.Usernames;
            known.HasGeo = update.HasGeo;
            known.Noforwards = update.Noforwards;
            known.EmojiStatus = update.EmojiStatus;
            known.HasLink = update.HasLink;
            known.SlowmodeEnabled = update.SlowmodeEnabled;
            known.Scam = update.Scam;
            known.Fake = update.Fake;
            known.Gigagroup = update.Gigagroup;
            known.Forum = update.Forum;
            known.Level = update.Level;
            known.Restricted = update.Restricted;
            known.RestrictionReason = update.RestrictionReason;
            known.JoinToSend = update.JoinToSend;
            known.JoinRequest = update.JoinRequest;
            known.Verified = update.Verified;
            known.DefaultBannedRights = update.DefaultBannedRights;
            known.SignatureProfiles = update.SignatureProfiles;
            known.Autotranslation = update.Autotranslation;
            known.BroadcastMessagesAllowed = update.BroadcastMessagesAllowed;
            known.Monoforum = update.Monoforum;
            known.ForumTabs = update.ForumTabs;
            known.LinkedMonoforumId = update.LinkedMonoforumId;
        }

        public static PeerId IdOf(ChatBase group)
        {
            var chat = group as Chat;
            if (chat != null)
                return PeerId.Group(chat.Id);
            var channel = group as Channel;
            if (channel != null)
                return PeerId.Channel(channel.Id);
            var forbiddenChat = group as ChatForbidden;
            if (forbiddenChat != null)
                return PeerId.Group(forbiddenChat.Id);
            var forbiddenChannel = group as ChannelForbidden;
            return forbiddenChannel != null ? PeerId.Channel(forbiddenChannel.Id) : default(PeerId);
        }

        private bool Save(User user)
        {
            return Save(new DbKey(Table.User, user.Id), user);
        }

        private bool Save(PeerId id, ChatBase group)
        {
            return Save(new DbKey(Table.Group, id.Value), group);
        }

        private bool Save(DbKey key, TLObject value)
        {
            var old = _database.Get(key);
            _database.Put(key, value);
            return old != _database.Get(key);
        }

        #endregion
    }
}
