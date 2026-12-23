using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.MTProto;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Client
{
    /// <summary>
    /// Как выглядит реакция. Картинка нужна потому, что многих новых эмодзи в шрифте Windows Phone 8.1 нет.
    /// </summary>
    public sealed class ReactionIcon
    {
        internal ReactionIcon(ReactionBase reaction, string emoji, DocumentBase picture)
        {
            Reaction = reaction;
            Emoji = emoji;
            var document = picture as Document;
            Picture = document == null ? null
                : RemoteFile.OfSticker(new Message { PeerId = new PeerUser(), MessageValue = "", Media = new MessageMediaDocument { Document = document } });
        }

        public ReactionBase Reaction { get; }
        public string Emoji { get; }

        /// <summary>Неподвижная картинка или null.</summary>
        public RemoteFile Picture { get; }
    }

    /// <summary>Реакции: какие бывают, постановка и свежие числа.</summary>
    public sealed class Reactions
    {
        // С обычной подпиской на сообщение можно поставить одну реакцию, с Premium — три.
        private const int MaxPremiumChosen = 3;
        private const int MaxInRequest = 100;

        private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

        private readonly object _sync;
        private readonly ApiConnection _api;
        private readonly Peers _peers;
        private readonly UpdateHandler _handler;
        private readonly Action<UpdatesBase> _accept;
        private readonly Dictionary<string, ReactionIcon> _icons = new Dictionary<string, ReactionIcon>();
        private Task<ReactionIcon[]> _loading;
        private DateTime _asked;

        internal Reactions(object sync, ApiConnection api, Peers peers, UpdateHandler handler, Action<UpdatesBase> accept)
        {
            _sync = sync;
            _api = api;
            _peers = peers;
            _handler = handler;
            _accept = accept;
        }

        /// <summary>Одинаков у одинаковых реакций.</summary>
        public static string KeyOf(ReactionBase reaction)
        {
            var emoji = reaction as ReactionEmoji;
            var custom = reaction as ReactionCustomEmoji;
            return emoji != null ? emoji.Emoticon : custom != null ? "#" + custom.DocumentId : reaction is ReactionPaid ? "⭐" : "";
        }

        /// <summary>Известная картинка этой реакции или null.</summary>
        public ReactionIcon Find(ReactionBase reaction)
        {
            ReactionIcon icon;
            lock (_icons)
                return _icons.TryGetValue(KeyOf(reaction), out icon) ? icon : null;
        }

        /// <summary>Реакции, доступные всем, в том порядке, в котором их показывает Telegram.</summary>
        public Task<ReactionIcon[]> GetAsync()
        {
            lock (_icons)
            {
                if (_loading == null || _loading.IsFaulted || _loading.IsCanceled || DateTime.UtcNow - _asked > Lifetime)
                {
                    _asked = DateTime.UtcNow;
                    _loading = LoadAsync();
                }
                return _loading;
            }
        }

        private async Task<ReactionIcon[]> LoadAsync()
        {
            var answer = await _api.CallAsync(new MessagesGetAvailableReactions()).ConfigureAwait(false) as MessagesAvailableReactions;
            var known = (answer?.Reactions ?? new AvailableReaction[0]).Where(r => !r.Inactive)
                .Select(r => new { r.Premium, Icon = new ReactionIcon(new ReactionEmoji { Emoticon = r.Reaction }, r.Reaction, r.StaticIcon) }).ToList();
            Remember(known.Select(r => r.Icon));
            return known.Where(r => !r.Premium).Select(r => r.Icon).ToArray();
        }

        /// <summary>Узнаёт, как выглядят реакции, которых нет в общем списке.</summary>
        public async Task LoadCustomAsync(IEnumerable<ReactionBase> reactions, CancellationToken cancellation)
        {
            var ids = reactions.OfType<ReactionCustomEmoji>().Where(r => Find(r) == null).Select(r => r.DocumentId).Distinct().Take(MaxInRequest).ToArray();
            if (ids.Length == 0)
                return;
            var documents = await _api.CallAsync(new MessagesGetCustomEmojiDocuments { DocumentId = ids }, cancellation).ConfigureAwait(false);
            Remember(documents.OfType<Document>().Select(document => new ReactionIcon(new ReactionCustomEmoji { DocumentId = document.Id },
                document.Attributes.OfType<DocumentAttributeCustomEmoji>().FirstOrDefault()?.Alt ?? "", document)));
        }

        private void Remember(IEnumerable<ReactionIcon> icons)
        {
            lock (_icons)
                foreach (var icon in icons)
                    _icons[KeyOf(icon.Reaction)] = icon;
        }

        /// <summary>Какими станут свои реакции на сообщение, если нажать на эту.</summary>
        public static ReactionBase[] Toggle(MessageReactions now, ReactionBase reaction, bool isPremium)
        {
            var chosen = Chosen(now);
            var key = KeyOf(reaction);
            if (chosen.Any(r => KeyOf(r) == key))
                return chosen.Where(r => KeyOf(r) != key).ToArray();
            var max = isPremium ? MaxPremiumChosen : 1;
            return chosen.Skip(Math.Max(0, chosen.Length + 1 - max)).Concat(new[] { reaction }).ToArray();
        }

        private static ReactionBase[] Chosen(MessageReactions reactions)
        {
            return (reactions?.Results ?? new ReactionCount[0]).Where(r => r.ChosenOrder != null).OrderBy(r => r.ChosenOrder).Select(r => r.Reaction).ToArray();
        }

        /// <summary>Реакции после того, как свои сменились на эти: так они выглядят, пока сервер не ответил.</summary>
        public static MessageReactions With(MessageReactions now, ReactionBase[] chosen)
        {
            var results = new List<ReactionCount>();
            foreach (var old in now?.Results ?? new ReactionCount[0])
            {
                var order = Array.FindIndex(chosen, r => KeyOf(r) == KeyOf(old.Reaction));
                var count = old.Count - (old.ChosenOrder != null ? 1 : 0) + (order >= 0 ? 1 : 0);
                if (count > 0)
                    results.Add(new ReactionCount { Reaction = old.Reaction, Count = count, ChosenOrder = order < 0 ? (int?)null : order });
            }
            for (var i = 0; i < chosen.Length; i++)
                if (results.All(r => KeyOf(r.Reaction) != KeyOf(chosen[i])))
                    results.Add(new ReactionCount { Reaction = chosen[i], Count = 1, ChosenOrder = i });
            return new MessageReactions { Results = results.ToArray(), CanSeeList = now?.CanSeeList == true };
        }

        /// <summary>
        /// Сведения, одинаковые для всех участников, сервер рассылает без отметки, какие реакции свои. Их нужно взять
        /// из того, что уже известно.
        /// </summary>
        public static MessageReactions Merge(MessageReactions old, MessageReactions fresh)
        {
            if (fresh == null || !fresh.Min || old == null)
                return fresh;
            foreach (var result in fresh.Results)
                result.ChosenOrder = old.Results.FirstOrDefault(r => KeyOf(r.Reaction) == KeyOf(result.Reaction))?.ChosenOrder;
            return fresh;
        }

        /// <param name="chosen">Все свои реакции на это сообщение; пусто — убрать.</param>
        public async Task SendAsync(PeerId chat, int messageId, ReactionBase[] chosen, CancellationToken cancellation = default(CancellationToken))
        {
            try
            {
                _accept(await _api.CallAsync(new MessagesSendReaction { Peer = Peer(chat), MsgId = messageId, Reaction = chosen, AddToRecent = chosen.Length > 0 }, cancellation).ConfigureAwait(false));
            }
            catch (RpcException e) when (e.Type == "MESSAGE_NOT_MODIFIED")
            {
                // Такие реакции уже стоят.
            }
        }

        /// <summary>Запрашивает свежие реакции. О чужих реакциях в больших группах и каналах сервер сам не сообщает.</summary>
        public async Task RefreshAsync(PeerId chat, int[] messageIds, CancellationToken cancellation = default(CancellationToken))
        {
            _accept(await _api.CallAsync(new MessagesGetMessagesReactions { Peer = Peer(chat), Id = messageIds }, cancellation).ConfigureAwait(false));
        }

        /// <summary>Кто как отреагировал, первая сотня.</summary>
        public async Task<MessagePeerReaction[]> GetListAsync(PeerId chat, int messageId, CancellationToken cancellation = default(CancellationToken))
        {
            var answer = await _api.CallAsync(new MessagesGetMessageReactionsList { Peer = Peer(chat), Id = messageId, Limit = MaxInRequest }, cancellation).ConfigureAwait(false);
            lock (_sync)
            {
                _api.Closed.ThrowIfCancellationRequested();
                _handler.MergePeers(answer.Users, answer.Chats);
            }
            return answer.Reactions;
        }

        private InputPeerBase Peer(PeerId chat)
        {
            lock (_sync)
            {
                var peer = _peers.InputPeer(chat);
                if (peer == null)
                    throw new InvalidOperationException("Неизвестный собеседник " + chat);
                return peer;
            }
        }
    }
}
