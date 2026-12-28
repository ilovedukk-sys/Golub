using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Client
{
    /// <summary>Кого нашёл поиск по имени.</summary>
    public sealed class FoundPeers
    {
        internal FoundPeers(PeerId[] known, PeerId[] others)
        {
            Known = known;
            Others = others;
        }

        /// <summary>Контакты и те, с кем уже есть переписка.</summary>
        public PeerId[] Known { get; }

        /// <summary>Остальные люди, группы и каналы Telegram.</summary>
        public PeerId[] Others { get; }
    }

    /// <summary>Страница найденных сообщений, от новых к старым.</summary>
    public sealed class FoundMessages
    {
        internal FoundMessages(MessageBase[] messages, bool hasMore, int rate)
        {
            Messages = messages;
            HasMore = hasMore;
            Rate = rate;
        }

        public MessageBase[] Messages { get; }
        public bool HasMore { get; }

        /// <summary>С этого места сервер продолжит поиск по всем чатам.</summary>
        internal int Rate { get; }
    }

    /// <summary>Подробности о человеке, группе или канале. Имя и фото есть и без них.</summary>
    public sealed class ChatProfile
    {
        internal ChatProfile()
        {
        }

        /// <summary>Описание или null.</summary>
        public string About { get; internal set; }

        /// <summary>Сколько участников; null — неизвестно или это не группа.</summary>
        public int? MembersCount { get; internal set; }

        /// <summary>Сколько общих групп с этим человеком.</summary>
        public int CommonChatsCount { get; internal set; }

        public bool IsBlocked { get; internal set; }

        /// <summary>Какие реакции разрешены в группе или канале: эмодзи; null — все.</summary>
        public string[] Reactions { get; internal set; }

        /// <summary>Сам бот или боты этой группы: что они умеют и какие команды понимают.</summary>
        public BotInfo[] Bots { get; internal set; }
    }

    /// <summary>Поиск, контакты и подробности о собеседниках. На диск это не пишется, а запрашивается каждый раз.</summary>
    internal sealed class Lookup
    {
        private const int MaxPeers = 20;
        private const int MaxMessages = 30;

        private readonly object _sync;
        private readonly ApiConnection _api;
        private readonly Peers _peers;
        private readonly UpdateHandler _handler;

        public Lookup(object sync, ApiConnection api, Peers peers, UpdateHandler handler)
        {
            _sync = sync;
            _api = api;
            _peers = peers;
            _handler = handler;
        }

        public async Task<PeerId> ResolveUsernameAsync(string username, CancellationToken cancellation)
        {
            var answer = await _api.CallAsync(new ContactsResolveUsername { Username = username.TrimStart('@') }, cancellation).ConfigureAwait(false);
            Remember(answer.Users, answer.Chats);
            return PeerId.From(answer.Peer);
        }

        public async Task<ChatInviteBase> CheckInviteAsync(string invite, CancellationToken cancellation)
        {
            var answer = await _api.CallAsync(new MessagesCheckChatInvite { Hash = invite }, cancellation).ConfigureAwait(false);
            var chat = (answer as ChatInviteAlready)?.Chat;
            if (chat != null)
                Remember(new UserBase[0], new[] { chat });
            return answer;
        }

        public async Task<FoundPeers> FindPeersAsync(string text, CancellationToken cancellation)
        {
            var answer = await _api.CallAsync(new ContactsSearch { Q = text, Limit = MaxPeers }, cancellation).ConfigureAwait(false);
            Remember(answer.Users, answer.Chats);
            var known = answer.MyResults.Select(PeerId.From).ToArray();
            return new FoundPeers(known, answer.Results.Select(PeerId.From).Except(known).ToArray());
        }

        /// <param name="chat">Где искать; пустой — во всех чатах.</param>
        /// <param name="after">Прошлая страница или null.</param>
        public async Task<FoundMessages> FindMessagesAsync(PeerId chat, string text, FoundMessages after, CancellationToken cancellation)
        {
            var last = after?.Messages.LastOrDefault();
            Golub.TL.TLMethod<MessagesMessagesBase> request;
            lock (_sync)
            {
                if (chat.IsEmpty)
                    request = new MessagesSearchGlobal
                    {
                        Q = text,
                        Filter = new InputMessagesFilterEmpty(),
                        OffsetRate = after?.Rate ?? 0,
                        OffsetPeer = last == null ? new InputPeerEmpty() : _peers.InputPeer(PeerId.Of(last)) ?? new InputPeerEmpty(),
                        OffsetId = last?.Id() ?? 0,
                        Limit = MaxMessages,
                    };
                else
                    request = new MessagesSearch
                    {
                        Peer = _peers.InputPeer(chat),
                        Q = text,
                        Filter = new InputMessagesFilterEmpty(),
                        OffsetId = last?.Id() ?? 0,
                        Limit = MaxMessages,
                    };
            }
            var answer = await _api.CallAsync(request, cancellation).ConfigureAwait(false);
            var all = answer as MessagesMessages;
            var slice = answer as MessagesMessagesSlice;
            var channel = answer as MessagesChannelMessages;
            var messages = all?.Messages ?? slice?.Messages ?? channel?.Messages ?? new MessageBase[0];
            Remember(all?.Users ?? slice?.Users ?? channel?.Users ?? new UserBase[0], all?.Chats ?? slice?.Chats ?? channel?.Chats ?? new ChatBase[0]);
            lock (_sync)
                foreach (var message in messages)
                    _peers.RememberContext(message);
            return new FoundMessages(messages.Where(m => !(m is MessageEmpty)).ToArray(), all == null && messages.Length > 0, slice?.NextRate ?? 0);
        }

        /// <returns>Контакты по алфавиту.</returns>
        public async Task<PeerId[]> GetContactsAsync(CancellationToken cancellation)
        {
            var answer = await _api.CallAsync(new ContactsGetContacts(), cancellation).ConfigureAwait(false) as ContactsContacts;
            if (answer == null)
                return new PeerId[0];
            Remember(answer.Users, new ChatBase[0]);
            lock (_sync)
                return answer.Contacts.Select(contact => PeerId.User(contact.UserId))
                    .OrderBy(id => _peers.Title(id) ?? "", StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        public async Task<ChatProfile> GetProfileAsync(PeerId id, CancellationToken cancellation)
        {
            if (id.IsUser)
            {
                InputUserBase user;
                lock (_sync)
                    user = _peers.InputUser(id);
                var answer = await _api.CallAsync(new UsersGetFullUser { Id = user }, cancellation).ConfigureAwait(false);
                Remember(answer.Users, answer.Chats);
                var person = answer.FullUser;
                return new ChatProfile { About = person.About, CommonChatsCount = person.CommonChatsCount, IsBlocked = person.Blocked, Bots = person.BotInfo == null ? new BotInfo[0] : new[] { person.BotInfo } };
            }

            Golub.TL.TLMethod<MessagesChatFull> request;
            lock (_sync)
                request = id.IsChannel
                    ? (Golub.TL.TLMethod<MessagesChatFull>)new ChannelsGetFullChannel { Channel = _peers.InputChannel(id) }
                    : new MessagesGetFullChat { ChatId = id.Id };
            var full = await _api.CallAsync(request, cancellation).ConfigureAwait(false);
            Remember(full.Users, full.Chats);
            var channel = full.FullChat as ChannelFull;
            var group = full.FullChat as ChatFull;
            return new ChatProfile
            {
                About = channel != null ? channel.About : group?.About,
                MembersCount = channel != null ? channel.ParticipantsCount : (group?.Participants as ChatParticipants)?.Participants.Length,
                Reactions = Allowed(channel != null ? channel.AvailableReactions : group?.AvailableReactions),
                Bots = (channel != null ? channel.BotInfo : group?.BotInfo) ?? new BotInfo[0],
            };
        }

        // Без этих сведений в группе или канале реакции выключены.
        private static string[] Allowed(ChatReactionsBase reactions)
        {
            if (reactions is ChatReactionsAll)
                return null;
            return ((reactions as ChatReactionsSome)?.Reactions ?? new ReactionBase[0]).OfType<ReactionEmoji>().Select(reaction => reaction.Emoticon).ToArray();
        }

        private void Remember(UserBase[] users, ChatBase[] groups)
        {
            lock (_sync)
            {
                _api.Closed.ThrowIfCancellationRequested();
                _handler.MergePeers(users, groups);
            }
        }
    }
}
