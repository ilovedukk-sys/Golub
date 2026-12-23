using Golub.Client;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

// Реакции на сообщения.
sealed partial class FakeTelegram
{
    readonly Dictionary<(PeerId Chat, int Id), List<(long Who, string Emoji)>> _reactions = [];

    /// <summary>Картинки реакций: эмодзи и файл.</summary>
    readonly List<(string Emoji, StoredFile File, bool IsPremium)> _reactionIcons = [];

    public ChatReactionsBase AllowedReactions = new ChatReactionsAll();

    /// <summary>Рассылать числа без отметки, какие реакции поставил сам пользователь.</summary>
    public bool AnonymousReactions;

    /// <returns>Номер, по которому на этот эмодзи ссылаются.</returns>
    public long AddCustomEmoji(byte[] picture) => _server.Locked(() => Store(HomeDc, new() { [""] = picture }).Id);

    public void AddReactionIcon(string emoji, byte[] picture, bool isPremium = false) => _server.Locked(() =>
        _reactionIcons.Add((emoji, Store(HomeDc, new() { [""] = picture }), isPremium)));

    static Document IconDocument(StoredFile file, string emoji) => new()
    {
        Id = file.Id, AccessHash = file.AccessHash, FileReference = file.ReferenceBytes, DcId = file.Dc, Size = file.Variants[""].Length, MimeType = "image/webp",
        Attributes = [new DocumentAttributeCustomEmoji { Alt = emoji, Stickerset = new InputStickerSetEmpty() }],
    };

    /// <summary>Кто-то отреагировал или убрал реакцию.</summary>
    public void React(PeerId id, int messageId, long who, bool isSilent, params string[] emoji) => _server.Locked(() =>
    {
        if (!_reactions.TryGetValue((id, messageId), out var all))
            _reactions[(id, messageId)] = all = [];
        all.RemoveAll(r => r.Who == who);
        all.AddRange(emoji.Select(e => (who, e)));
        var message = Copy((Message)_chats[id].Messages[messageId]);
        message.Reactions = ReactionsOf(id, messageId, false);
        _chats[id].Messages[messageId] = message;
        if (!isSilent)
            Send(new UpdateMessageReactions { Peer = id.ToPeer(), MsgId = messageId, Reactions = ReactionsOf(id, messageId, AnonymousReactions) });
    });

    MessageReactions ReactionsOf(PeerId id, int messageId, bool isMin)
    {
        var all = _reactions.GetValueOrDefault((id, messageId), []);
        var own = all.Where(r => r.Who == SelfId).Select(r => r.Emoji).ToList();
        return new()
        {
            Min = isMin, CanSeeList = !id.IsUser,
            Results = [.. all.GroupBy(r => r.Emoji).OrderByDescending(g => g.Count()).Select(g => new ReactionCount
            {
                Reaction = ReactionOf(g.Key), Count = g.Count(), ChosenOrder = isMin || !own.Contains(g.Key) ? null : own.IndexOf(g.Key),
            })],
        };
    }

    static ReactionBase ReactionOf(string key) => key.StartsWith('#') ? new ReactionCustomEmoji { DocumentId = long.Parse(key[1..]) } : new ReactionEmoji { Emoticon = key };

    TLObject AnswerReactions(ServerCall call)
    {
        switch (call.Method)
        {
            case MessagesGetAvailableReactions.TLId:
                return new MessagesAvailableReactions
                {
                    Hash = 1,
                    Reactions = [.. _reactionIcons.Select(r =>
                    {
                        var icon = IconDocument(r.File, r.Emoji);
                        return new AvailableReaction
                        {
                            Reaction = r.Emoji, Title = r.Emoji, Premium = r.IsPremium, StaticIcon = icon, AppearAnimation = icon, SelectAnimation = icon,
                            ActivateAnimation = icon, EffectAnimation = icon,
                        };
                    })],
                };
            case MessagesGetCustomEmojiDocuments.TLId:
                var ids = MessagesGetCustomEmojiDocuments.ReadBody(call.Body).DocumentId;
                return Vector(ids.Where(_files.ContainsKey).Select(i => IconDocument(_files[i], "✨")));
            case MessagesSendReaction.TLId:
                var send = MessagesSendReaction.ReadBody(call.Body);
                var chat = ChatOf(send.Peer).Id;
                if (send.Reaction.Length > 1)
                    return Error(400, "REACTIONS_TOO_MANY");
                if (send.Reaction.OfType<ReactionEmoji>().Any(r => _reactionIcons.All(i => i.Emoji != r.Emoticon)))
                    return Error(400, "REACTION_INVALID");
                Quietly(() => React(chat, send.MsgId, SelfId, false, [.. send.Reaction.Select(Reactions.KeyOf)]));
                return Container([new UpdateMessageReactions { Peer = chat.ToPeer(), MsgId = send.MsgId, Reactions = ReactionsOf(chat, send.MsgId, false) }]);
            case MessagesGetMessagesReactions.TLId:
                var asked = MessagesGetMessagesReactions.ReadBody(call.Body);
                var where = ChatOf(asked.Peer).Id;
                return Container([.. asked.Id.Select(i => new UpdateMessageReactions { Peer = where.ToPeer(), MsgId = i, Reactions = ReactionsOf(where, i, false) })]);
            case MessagesGetMessageReactionsList.TLId:
                var list = MessagesGetMessageReactionsList.ReadBody(call.Body);
                var reacted = _reactions[(ChatOf(list.Peer).Id, list.Id)];
                return new MessagesMessageReactionsList
                {
                    Count = reacted.Count, Users = [.. Users.Values], Chats = [],
                    Reactions = [.. reacted.Select(r => new MessagePeerReaction { PeerId = new PeerUser { UserId = r.Who }, Date = Now, Reaction = ReactionOf(r.Emoji) })],
                };
            default:
                return null;
        }
    }
}
