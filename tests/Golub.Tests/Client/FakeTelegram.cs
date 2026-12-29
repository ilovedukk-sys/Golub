using System.Numerics;
using System.Security.Cryptography;
using Golub.Client;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

/// <summary>
/// Аккаунт на стороне сервера: переписка, счётчики обновлений, вход. Написан по документации, отдельно от клиента.
/// Обновления можно терять, повторять и переставлять — клиент всё равно должен прийти к тому же состоянию.
/// </summary>
sealed partial class FakeTelegram
{
    public const long SelfId = 100;
    const int Now = 1_700_000_000;

    readonly FakeServer _server;
    readonly Dictionary<PeerId, FakeChat> _chats = [];
    readonly Box _common = new();
    readonly Dictionary<long, MessageBase> _sentByRandomId = [];
    readonly List<(UpdatesBase Updates, long Except)> _held = [];
    long _caller; // сессия, запрос которой выполняется
    long _except; // сессия, которой сообщать об изменении не нужно
    int _commonMessageId;
    int _seq = 1;
    int _clock;

    public FakeTelegram(FakeServer server)
    {
        _server = server;
        server.OnCall = Answer;
        Users[SelfId] = new User { Id = SelfId, Self = true, AccessHash = 1, FirstName = "Я", Phone = "79990000000" };
    }

    public Dictionary<long, User> Users { get; } = [];
    public Dictionary<PeerId, ChatBase> Groups { get; } = [];

    // Вход.
    public int HomeDc = 2;
    public bool IsAuthorized;
    public string Code = "12345";
    public string Password;
    public byte[] FutureToken;
    public AuthSentCodeTypeBase CodeType = new AuthSentCodeTypeApp { Length = 5 };
    public bool IsQrScanned;
    public bool IsRegistered = true;
    public List<string> QrTokens { get; } = [];

    // Как сервер ведёт себя с обновлениями.
    public int SliceSize = 100;
    public int HistoryPageSize = 100;
    public int CommonBoxSize = 1_000_000;
    public int ChannelBoxSize = 1_000_000;
    public Func<bool> LoseUpdate = () => false;
    public bool HoldUpdates; // копить, чтобы затем отдать в другом порядке
    public bool ShortForm; // личные сообщения и ответы на отправку — в сокращённом виде
    public Func<TLObject, TLObject> OnAnswer = answer => answer;
    public Func<ServerCall, TLObject> Override = _ => null;

    public int Pts => _common.Pts;
    public List<uint> Methods { get; } = [];

    /// <summary>Общие настройки уведомлений: люди, группы, каналы.</summary>
    public PeerNotifySettings[] NotifyDefaults { get; } = [new(), new(), new()];

    public DialogFilterBase[] Folders { get; private set; } = [];

    /// <summary>Папки настроили на другом устройстве.</summary>
    public void SetFolders(params DialogFilterBase[] folders) => _server.Locked(() =>
    {
        Folders = folders;
        Send(new UpdateDialogFilters(), ordered: false);
    });

    /// <summary>Как к этому собеседнику обращается клиент.</summary>
    public InputPeerBase Input(PeerId id) => id.Id == SelfId && id.IsUser ? new InputPeerSelf() : id.IsUser ? new InputPeerUser { UserId = id.Id, AccessHash = id.Id * 7 }
        : id.IsChannel ? new InputPeerChannel { ChannelId = id.Id, AccessHash = id.Id * 11 } : new InputPeerChat { ChatId = id.Id };

    public void SetNotifyDefaults(NotifyPeerBase scope, PeerNotifySettings settings) => _server.Locked(() =>
    {
        NotifyDefaults[scope switch { NotifyUsers => 0, NotifyChats => 1, _ => 2 }] = settings;
        Send(new UpdateNotifySettings { Peer = scope, NotifySettings = settings }, ordered: false);
    });

    public FakeChat this[PeerId id] => _chats[id];
    public IEnumerable<FakeChat> Chats => _chats.Values;

    #region Содержимое аккаунта

    // Чаты добавляют и посреди теста, когда сервер уже отвечает на запросы из других потоков: отсюда блокировка.
    public PeerId AddUser(long id, string name, bool isMin = false) => _server.Locked(() =>
    {
        Users[id] = new User { Id = id, FirstName = name, AccessHash = isMin ? null : id * 7, Min = isMin };
        _chats[PeerId.User(id)] = new FakeChat(PeerId.User(id), _common);
        return PeerId.User(id);
    });

    /// <summary>«Избранное»: переписка с самим собой.</summary>
    public PeerId AddSavedMessages() => _server.Locked(() =>
    {
        var self = PeerId.User(SelfId);
        _chats[self] = new FakeChat(self, _common);
        return self;
    });

    public PeerId AddGroup(long id, string title) => _server.Locked(() =>
    {
        var peer = PeerId.Group(id);
        Groups[peer] = new Chat { Id = id, Title = title, Photo = new ChatPhotoEmpty(), Date = Now, ParticipantsCount = 3, Version = 1 };
        _chats[peer] = new FakeChat(peer, _common);
        return peer;
    });

    public PeerId AddChannel(long id, string title, int pts = 1) => _server.Locked(() =>
    {
        var peer = PeerId.Channel(id);
        Groups[peer] = new Channel { Id = id, Title = title, AccessHash = id * 11, Megagroup = true, Photo = new ChatPhotoEmpty(), Date = Now };
        _chats[peer] = new FakeChat(peer, new Box { Pts = pts });
        return peer;
    });

    /// <summary>Открытый канал, в котором аккаунт не состоит.</summary>
    public PeerId AddPublicChannel(long id, string title, string username, bool isBroadcast = true) => _server.Locked(() =>
    {
        var peer = AddChannel(id, title);
        var channel = (Channel)Groups[peer];
        (channel.Username, channel.Broadcast, channel.Megagroup, channel.Left) = (username, isBroadcast, !isBroadcast, true);
        _chats[peer].IsLeft = true;
        return peer;
    });

    int NextId(FakeChat chat) => chat.Id.IsChannel ? ++chat.LastId : chat.LastId = ++_commonMessageId;

    /// <summary>Сообщение, которое пришло аккаунту или было отправлено с другого устройства.</summary>
    public Message Receive(PeerId id, string text, long? from = null, bool mentioned = false) => _server.Locked(() =>
    {
        var chat = _chats[id];
        var message = NewMessage(chat, text, from ?? (id.IsUser ? id.Id : 101));
        message.Mentioned = message.MediaUnread = mentioned;
        Publish(chat, new UpdateNewMessage { Message = message });
        return message;
    });

    Message NewMessage(FakeChat chat, string text, long from)
    {
        var message = new Message
        {
            Id = NextId(chat),
            Out = from == SelfId,
            FromId = chat.Id.IsUser && from != SelfId ? null : new PeerUser { UserId = from },
            PeerId = chat.Id.ToPeer(),
            Date = Now + ++_clock,
            MessageValue = text,
        };
        chat.Messages.Add(message.Id, message);
        return message;
    }

    public void Edit(PeerId id, int messageId, string text) => _server.Locked(() =>
    {
        var chat = _chats[id];
        var message = Copy((Message)chat.Messages[messageId]);
        message.MessageValue = text;
        message.EditDate = (message.EditDate ?? message.Date) + 1;
        chat.Messages[messageId] = message;
        Publish(chat, new UpdateEditMessage { Message = message });
    });

    public void Delete(PeerId id, params int[] messageIds) => _server.Locked(() =>
    {
        var chat = _chats[id];
        foreach (var messageId in messageIds)
            chat.Messages.Remove(messageId);
        Publish(chat, new UpdateDeleteMessages { Messages = messageIds }, messageIds.Length);
    });

    /// <summary>Аккаунт прочитал чат на другом устройстве.</summary>
    public void ReadInbox(PeerId id, int maxId) => _server.Locked(() =>
    {
        var chat = _chats[id];
        chat.ReadInboxMaxId = Math.Max(chat.ReadInboxMaxId, maxId);
        chat.IsMarkedUnread = false;
        if (id.IsChannel)
            Send(new UpdateReadChannelInbox { ChannelId = id.Id, MaxId = chat.ReadInboxMaxId, StillUnreadCount = chat.Unread, Pts = chat.Box.Pts });
        else
            Publish(chat, new UpdateReadHistoryInbox { Peer = id.ToPeer(), MaxId = chat.ReadInboxMaxId, StillUnreadCount = chat.Unread });
    });

    public void ReadOutbox(PeerId id, int maxId) => _server.Locked(() =>
    {
        var chat = _chats[id];
        chat.ReadOutboxMaxId = Math.Max(chat.ReadOutboxMaxId, maxId);
        if (id.IsChannel)
            Send(new UpdateReadChannelOutbox { ChannelId = id.Id, MaxId = maxId });
        else
            Publish(chat, new UpdateReadHistoryOutbox { Peer = id.ToPeer(), MaxId = maxId });
    });

    /// <summary>Упоминание увидели или голосовое прослушали.</summary>
    public void ReadContents(PeerId id, params int[] messageIds) => _server.Locked(() =>
    {
        var chat = _chats[id];
        foreach (var messageId in messageIds)
            if (chat.Messages.TryGetValue(messageId, out var message))
            {
                message = Copy((Message)message);
                ((Message)message).MediaUnread = false;
                chat.Messages[messageId] = message;
            }
        if (id.IsChannel)
            Send(new UpdateChannelReadMessagesContents { ChannelId = id.Id, Messages = messageIds });
        else
            Publish(chat, new UpdateReadMessagesContents { Messages = messageIds }, messageIds.Length);
    });

    public void Pin(PeerId id, bool isPinned) => _server.Locked(() =>
    {
        foreach (var other in _chats.Values.Where(c => isPinned && c.PinOrder > 0))
            other.PinOrder++;
        _chats[id].PinOrder = isPinned ? 1 : 0;
        Send(new UpdateDialogPinned { Pinned = isPinned, Peer = new DialogPeer { Peer = id.ToPeer() } }, ordered: true);
    });

    /// <summary>Чат убрали в архив с другого устройства.</summary>
    public void Archive(PeerId id, int folder = 1) => _server.Locked(() =>
    {
        _chats[id].FolderId = folder;
        _chats[id].PinOrder = 0;
        // Счётчик у этого события общий, даже если в архив убрали канал.
        Publish(_chats.Values.First(c => !c.Id.IsChannel), new UpdateFolderPeers { FolderPeers = [new FolderPeer { Peer = id.ToPeer(), FolderId = folder }] });
    });

    public void MarkUnread(PeerId id, bool isUnread) => _server.Locked(() =>
    {
        _chats[id].IsMarkedUnread = isUnread;
        Send(new UpdateDialogUnreadMark { Peer = new DialogPeer { Peer = id.ToPeer() }, Unread = isUnread });
    });

    public void Leave(PeerId id) => _server.Locked(() =>
    {
        var channel = Copy((Channel)Groups[id]);
        channel.Left = true;
        Groups[id] = channel;
        _chats[id].IsLeft = true;
        Send(new UpdateChannel { ChannelId = id.Id });
    });

    public void Join(PeerId id) => _server.Locked(() =>
    {
        var channel = Copy((Channel)Groups[id]);
        channel.Left = false;
        Groups[id] = channel;
        _chats[id].IsLeft = false;
        Send(new UpdateChannel { ChannelId = id.Id });
    });

    MessagesChatInviteJoinResultOk Joined(FakeChat chat)
    {
        UpdateBase[] updates = [new UpdateChannel { ChannelId = chat.Id.Id }];
        Quietly(() => Join(chat.Id));
        if (((Channel)Groups[chat.Id]).Megagroup) // в группе об этом появляется и сообщение
        {
            Quietly(() => Receive(chat.Id, "теперь с нами", from: SelfId));
            updates = [.. updates, chat.Box.Log[^1].Update];
        }
        return new() { Updates = Container(updates) };
    }

    // Открытый канал можно читать и не вступая в него.
    bool IsClosed(FakeChat chat) => chat.IsLeft && Groups[chat.Id] is not Channel { Username: not null };

    /// <summary>Приглашения: код и чат, куда он ведёт.</summary>
    public Dictionary<string, (PeerId Chat, ChatInvite Info)> Invites { get; } = [];

    /// <summary>Закрытый канал или группа, где аккаунта нет, и приглашение туда.</summary>
    public PeerId AddInvite(string code, PeerId chat, Action<ChatInvite> change = null) => _server.Locked(() =>
    {
        _chats[chat].IsLeft = true;
        var channel = Groups[chat] as Channel;
        if (channel != null)
            channel.Left = true;
        else
            ((Chat)Groups[chat]).Left = true;
        var info = new ChatInvite
        {
            Channel = channel != null, Broadcast = channel?.Broadcast == true, Megagroup = channel?.Megagroup == true,
            Title = channel?.Title ?? ((Chat)Groups[chat]).Title, About = "О чём здесь говорят", Photo = new PhotoEmpty(), ParticipantsCount = 21,
        };
        change?.Invoke(info);
        Invites[code] = (chat, info);
        return chat;
    });

    bool IsMember(PeerId chat) => Groups[chat] is Channel { Left: false } or Chat { Left: false };

    TLObject CheckInvite(string code) => !Invites.TryGetValue(code, out var invite) ? Error(400, "INVITE_HASH_EXPIRED")
        : IsMember(invite.Chat) ? new ChatInviteAlready { Chat = Groups[invite.Chat] } : invite.Info;

    TLObject UseInvite(string code)
    {
        if (!Invites.TryGetValue(code, out var invite))
            return Error(400, "INVITE_HASH_EXPIRED");
        if (IsMember(invite.Chat))
            return Error(400, "USER_ALREADY_PARTICIPANT");
        if (invite.Info.RequestNeeded)
            return Error(400, "INVITE_REQUEST_SENT");
        MessagesChatInviteJoinResultOk answer;
        if (invite.Chat.IsChannel)
        {
            answer = Joined(_chats[invite.Chat]);
        }
        else
        {
            var group = Copy((Chat)Groups[invite.Chat]);
            group.Left = _chats[invite.Chat].IsLeft = false;
            Groups[invite.Chat] = group;
            Quietly(() => Receive(invite.Chat, "теперь с нами", from: SelfId));
            answer = new() { Updates = Container([_chats[invite.Chat].Box.Log[^1].Update]) };
        }
        // Настоящий сервер перечисляет только те чаты, о которых речь, и связанный чат может стоять первым.
        ((Updates)answer.Updates).Chats = [.. Groups.Values.Where(g => !IsMember(PeerId.From(g))).Take(1), Groups[invite.Chat]];
        return answer;
    }

    // Из обычной группы вышли, но она остаётся в списке чатов, пока в ней есть сообщения.
    TLObject LeaveGroup(MessagesDeleteChatUser request)
    {
        Assert.IsType<InputUserSelf>(request.UserId);
        var chat = _chats[PeerId.Group(request.ChatId)];
        var group = Copy((Chat)Groups[chat.Id]);
        if (group.Left)
            return Error(400, "USER_NOT_PARTICIPANT");
        group.Left = true;
        Groups[chat.Id] = group;
        Quietly(() => Receive(chat.Id, "вышел", from: SelfId));
        return Container([chat.Box.Log[^1].Update]);
    }

    /// <summary>Последнюю удалённую переписку удалили и у собеседника.</summary>
    public bool IsDeletedForBoth { get; private set; }

    MessagesAffectedHistory DeleteHistory(FakeChat chat)
    {
        var deleted = Delete(chat, [.. chat.Messages.Keys.Reverse().Take(HistoryPageSize)]);
        return new() { Pts = deleted.Pts, PtsCount = deleted.PtsCount, Offset = chat.Top?.Id() ?? 0 };
    }

    public static T Copy<T>(T value) where T : TLObject
    {
        var r = new TLReader(value.ToBytes());
        return (T)(TLObject)(value switch
        {
            MessageBase => MessageBase.Read(r),
            ChatBase => ChatBase.Read(r),
            UserBase => UserBase.Read(r),
            _ => throw new NotSupportedException(),
        });
    }

    #endregion

    #region Обновления

    /// <summary>Записывает событие в последовательность чата и сообщает клиенту.</summary>
    void Publish(FakeChat chat, UpdateBase update, int count = 1)
    {
        chat.Box.Pts += count;
        update = Numbered(chat, update, count);
        chat.Box.Log.Add(new(chat.Box.Pts, update));
        if (!IsAuthorized || chat.IsLeft || LoseUpdate())
            return;
        if (ShortForm && update is UpdateNewMessage { Message: Message { Media: null, Mentioned: false } m } added && !chat.Id.IsChannel)
        {
            SendNow(chat.Id.IsUser
                ? new UpdateShortMessage { Id = m.Id, UserId = chat.Id.Id, Out = m.Out, Message = m.MessageValue, Date = m.Date, Pts = added.Pts, PtsCount = 1 }
                : new UpdateShortChatMessage
                {
                    Id = m.Id, ChatId = chat.Id.Id, FromId = ((PeerUser)m.FromId).UserId, Out = m.Out, Message = m.MessageValue,
                    Date = m.Date, Pts = added.Pts, PtsCount = 1,
                });
            return;
        }
        SendNow(Container([update]));
    }

    static UpdateBase Numbered(FakeChat chat, UpdateBase update, int count)
    {
        var pts = chat.Box.Pts;
        switch (update)
        {
            case UpdateNewMessage u when chat.Id.IsChannel:
                return new UpdateNewChannelMessage { Message = u.Message, Pts = pts, PtsCount = count };
            case UpdateEditMessage u when chat.Id.IsChannel:
                return new UpdateEditChannelMessage { Message = u.Message, Pts = pts, PtsCount = count };
            case UpdateDeleteMessages u when chat.Id.IsChannel:
                return new UpdateDeleteChannelMessages { ChannelId = chat.Id.Id, Messages = u.Messages, Pts = pts, PtsCount = count };
            case UpdateNewMessage u:
                (u.Pts, u.PtsCount) = (pts, count);
                return u;
            case UpdateEditMessage u:
                (u.Pts, u.PtsCount) = (pts, count);
                return u;
            case UpdateDeleteMessages u:
                (u.Pts, u.PtsCount) = (pts, count);
                return u;
            case UpdateReadHistoryInbox u:
                (u.Pts, u.PtsCount) = (pts, count);
                return u;
            case UpdateReadHistoryOutbox u:
                (u.Pts, u.PtsCount) = (pts, count);
                return u;
            case UpdateReadMessagesContents u:
                (u.Pts, u.PtsCount) = (pts, count);
                return u;
            case UpdateFolderPeers u:
                (u.Pts, u.PtsCount) = (pts, count);
                return u;
            default:
                throw new NotSupportedException();
        }
    }

    /// <summary>Обновление без pts. С ordered — с номером seq.</summary>
    public void Send(UpdateBase update, bool ordered = false) => _server.Locked(() =>
    {
        var container = Container([update]);
        if (ordered)
            container.Seq = ++_seq;
        _common.Unordered.Add(new(_seq, update));
        if (IsAuthorized && !LoseUpdate())
            SendNow(container);
    });

    public Updates Container(UpdateBase[] updates) => new()
    {
        UpdatesValue = updates,
        Users = [.. Users.Values],
        Chats = [.. Groups.Values],
        Date = Now,
    };

    public void SendNow(UpdatesBase updates)
    {
        if (HoldUpdates)
            _held.Add((updates, _except));
        else
            _server.SendUpdate(updates, _except);
    }

    /// <summary>Отдаёт накопленные обновления в указанном порядке. Номера могут повторяться и пропускаться.</summary>
    public void Release(Func<int, IEnumerable<int>> order) => _server.Locked(() =>
    {
        foreach (var index in order(_held.Count).ToList())
            _server.SendUpdate(_held[index].Updates, _held[index].Except);
        _held.Clear();
        HoldUpdates = false;
    });

    UpdatesState State(int? pts = null) => new() { Pts = pts ?? _common.Pts, Qts = 1, Date = Now, Seq = _seq };

    TLObject Difference(UpdatesGetDifference request)
    {
        Assert.InRange(request.Pts, 1, _common.Pts);
        if (request.Pts + request.PtsTotalLimit < _common.Pts || request.Pts < _common.Pts - CommonBoxSize)
            return new UpdatesDifferenceTooLong { Pts = _common.Pts };
        var events = _common.Log.Where(e => e.Pts > request.Pts).Take(SliceSize).ToList();
        var isLast = events.Count == 0 || events[^1].Pts == _common.Pts;
        var (messages, updates) = Split(events);
        if (isLast)
        {
            // Каких каналов коснулись изменения, сервер сообщает отдельно. Имитация называет все.
            updates.AddRange(_chats.Values.Where(c => c.Id.IsChannel && !c.IsLeft).Select(c => new UpdateChannelTooLong { ChannelId = c.Id.Id, Pts = c.Box.Pts }));
            updates.AddRange(_common.Unordered.Select(e => e.Update));
        }
        if (isLast && messages.Count == 0 && updates.Count == 0)
            return new UpdatesDifferenceEmpty { Date = Now, Seq = _seq };
        if (isLast)
            return new UpdatesDifference
            {
                NewMessages = [.. messages], OtherUpdates = [.. updates], NewEncryptedMessages = [],
                Users = [.. Users.Values], Chats = [.. Groups.Values], State = State(),
            };
        return new UpdatesDifferenceSlice
        {
            NewMessages = [.. messages], OtherUpdates = [.. updates], NewEncryptedMessages = [],
            Users = [.. Users.Values], Chats = [.. Groups.Values], IntermediateState = State(events[^1].Pts),
        };
    }

    // Новые сообщения сервер присылает отдельным списком, уже в последней редакции; удалённых среди них нет.
    (List<MessageBase> Messages, List<UpdateBase> Updates) Split(List<Event> events)
    {
        List<MessageBase> messages = [];
        List<UpdateBase> updates = [];
        foreach (var update in events.Select(e => e.Update))
        {
            var message = (update as UpdateNewMessage)?.Message ?? (update as UpdateNewChannelMessage)?.Message;
            if (message == null)
            {
                updates.Add(update);
                continue;
            }
            if (_chats[PeerId.Of(message)].Messages.TryGetValue(message.Id(), out var current))
                messages.Add(current);
            foreach (var (randomId, sent) in _sentByRandomId)
                if (PeerId.Of(sent) == PeerId.Of(message) && sent.Id() == message.Id())
                    updates.Add(new UpdateMessageID { Id = sent.Id(), RandomId = randomId });
        }
        return (messages, updates);
    }

    TLObject ChannelDifference(UpdatesGetChannelDifference request)
    {
        var chat = ChatOf(request.Channel);
        if (IsClosed(chat))
            return Error(400, "CHANNEL_PRIVATE");
        Assert.InRange(request.Pts, 1, chat.Box.Pts);
        Assert.InRange(request.Limit, 10, 100);
        if (request.Pts == chat.Box.Pts)
            return new UpdatesChannelDifferenceEmpty { Final = true, Pts = chat.Box.Pts, Timeout = 1 };
        if (request.Pts < chat.Box.Pts - ChannelBoxSize)
            return new UpdatesChannelDifferenceTooLong
            {
                Final = true, Timeout = 1, Dialog = Dialog(chat), Messages = [.. chat.Messages.Values.TakeLast(3).Reverse()],
                Users = [.. Users.Values], Chats = [.. Groups.Values],
            };
        var events = chat.Box.Log.Where(e => e.Pts > request.Pts).Take(Math.Min(SliceSize, request.Limit)).ToList();
        var (messages, updates) = Split(events);
        return new UpdatesChannelDifference
        {
            Final = events[^1].Pts == chat.Box.Pts, Pts = events[^1].Pts, Timeout = 1,
            NewMessages = [.. messages], OtherUpdates = [.. updates], Users = [.. Users.Values], Chats = [.. Groups.Values],
        };
    }

    #endregion

    #region Запросы

    static RpcErrorObject Error(int code, string message) => new(code, message);

    static TLOpaque Bool(bool value) => new(BitConverter.GetBytes(value ? 0x997275b5 : 0xbc799737));

    static TLOpaque Vector(IEnumerable<TLObject> items)
    {
        var all = items.ToList();
        return new([.. BitConverter.GetBytes(0x1cb5c415), .. BitConverter.GetBytes(all.Count), .. all.SelectMany(item => item.ToBytes())]);
    }

    /// <summary>Что сервер ответил бы на запрос пропущенного прямо сейчас.</summary>
    public TLObject DifferenceNow(ServerCall call) => _server.Locked(() => (TLObject)Difference(UpdatesGetDifference.ReadBody(call.Body)));

    TLObject Answer(ServerCall call)
    {
        Methods.Add(call.Method);
        _caller = call.Session;
        return OnAnswer(Override(call) ?? AnswerFiles(call) ?? AnswerLogin(call) ?? (IsAuthorized ? AnswerBots(call) ?? AnswerPolls(call) ?? AnswerStickers(call) ?? AnswerReactions(call) ?? AnswerSettings(call) ?? AnswerCalls(call) : null) ?? AnswerAccount(call));
    }

    TLObject AnswerAccount(ServerCall call)
    {
        if (!IsAuthorized || call.Dc != HomeDc)
            return call.Method == HelpGetConfig.TLId ? Config(call.Dc) : Error(401, "AUTH_KEY_UNREGISTERED");
        switch (call.Method)
        {
            case HelpGetConfig.TLId:
                return Config(call.Dc);
            case UpdatesGetState.TLId:
                return State();
            case UpdatesGetDifference.TLId:
                return Difference(UpdatesGetDifference.ReadBody(call.Body));
            case UpdatesGetChannelDifference.TLId:
                return ChannelDifference(UpdatesGetChannelDifference.ReadBody(call.Body));
            case MessagesGetPinnedDialogs.TLId:
                var pinned = _chats.Values.Where(c => c.PinOrder > 0 && !c.IsLeft).OrderBy(c => c.PinOrder).ToList();
                return PeerDialogs(MessagesGetPinnedDialogs.ReadBody(call.Body).FolderId == 0 ? pinned : []);
            case MessagesGetDialogFilters.TLId:
                return new MessagesDialogFilters { Filters = Folders };
            case MessagesGetPeerDialogs.TLId:
                var asked = MessagesGetPeerDialogs.ReadBody(call.Body).Peers.Select(p => ChatOf(((InputDialogPeer)p).Peer)).ToList();
                return asked.Any(IsClosed) ? Error(400, "CHANNEL_PRIVATE") : PeerDialogs(asked);
            case MessagesGetDialogs.TLId:
                return Dialogs(MessagesGetDialogs.ReadBody(call.Body));
            case MessagesGetHistory.TLId:
                return History(MessagesGetHistory.ReadBody(call.Body));
            case MessagesSendMessage.TLId:
                var plain = MessagesSendMessage.ReadBody(call.Body);
                return Send(plain.Peer, plain.Message, plain.RandomId, plain.ReplyTo, null);
            case MessagesSendMedia.TLId:
                return SendMedia(MessagesSendMedia.ReadBody(call.Body));
            case MessagesUploadMedia.TLId:
                return UploadMedia(MessagesUploadMedia.ReadBody(call.Body));
            case MessagesSendMultiMedia.TLId:
                return SendAlbum(MessagesSendMultiMedia.ReadBody(call.Body));
            case MessagesGetMessages.TLId:
                return FindMessages(null, MessagesGetMessages.ReadBody(call.Body).Id);
            case ChannelsGetMessages.TLId:
                var sought = ChannelsGetMessages.ReadBody(call.Body);
                return FindMessages(ChatOf(sought.Channel), sought.Id);
            case AuthExportAuthorization.TLId:
                return Export(AuthExportAuthorization.ReadBody(call.Body));
            case MessagesReadHistory.TLId:
                var read = MessagesReadHistory.ReadBody(call.Body);
                Quietly(() => ReadInbox(ChatOf(read.Peer).Id, read.MaxId));
                return new MessagesAffectedMessages { Pts = _common.Pts, PtsCount = 1 };
            case ChannelsReadHistory.TLId:
                var readChannel = ChannelsReadHistory.ReadBody(call.Body);
                Quietly(() => ReadInbox(ChatOf(readChannel.Channel).Id, readChannel.MaxId));
                return Bool(true);
            case MessagesReadMessageContents.TLId:
                var ids = MessagesReadMessageContents.ReadBody(call.Body).Id;
                var mentioned = _chats.Values.FirstOrDefault(c => !c.Id.IsChannel && ids.Any(c.Messages.ContainsKey));
                if (mentioned == null) // сообщения уже удалены, а клиент об этом ещё не знает
                    return new MessagesAffectedMessages { Pts = _common.Pts };
                Quietly(() => ReadContents(mentioned.Id, ids));
                return new MessagesAffectedMessages { Pts = _common.Pts, PtsCount = ids.Length };
            case ChannelsReadMessageContents.TLId:
                var contents = ChannelsReadMessageContents.ReadBody(call.Body);
                Quietly(() => ReadContents(ChatOf(contents.Channel).Id, contents.Id));
                return Bool(true);
            case ChannelsJoinChannel.TLId:
                return Joined(ChatOf(ChannelsJoinChannel.ReadBody(call.Body).Channel));
            case MessagesToggleDialogPin.TLId:
                var pin = MessagesToggleDialogPin.ReadBody(call.Body);
                Quietly(() => Pin(ChatOf(((InputDialogPeer)pin.Peer).Peer).Id, pin.Pinned));
                return Bool(true);
            case MessagesMarkDialogUnread.TLId:
                var mark = MessagesMarkDialogUnread.ReadBody(call.Body);
                Quietly(() => MarkUnread(ChatOf(((InputDialogPeer)mark.Peer).Peer).Id, mark.Unread));
                return Bool(true);
            case FoldersEditPeerFolders.TLId:
                var move = FoldersEditPeerFolders.ReadBody(call.Body).FolderPeers.Single();
                Quietly(() => Archive(ChatOf(move.Peer).Id, move.FolderId));
                return Container([_common.Log[^1].Update]);
            case MessagesCheckChatInvite.TLId:
                return CheckInvite(MessagesCheckChatInvite.ReadBody(call.Body).Hash);
            case MessagesImportChatInvite.TLId:
                return UseInvite(MessagesImportChatInvite.ReadBody(call.Body).Hash);
            case MessagesDeleteChatUser.TLId:
                return LeaveGroup(MessagesDeleteChatUser.ReadBody(call.Body));
            case MessagesDeleteHistory.TLId:
                var erase = MessagesDeleteHistory.ReadBody(call.Body);
                IsDeletedForBoth = erase.Revoke;
                return DeleteHistory(ChatOf(erase.Peer));
            case ChannelsLeaveChannel.TLId:
                var leaving = ChatOf(ChannelsLeaveChannel.ReadBody(call.Body).Channel);
                if (((Channel)Groups[leaving.Id]).Creator)
                    return Error(400, "USER_CREATOR");
                Quietly(() => Leave(leaving.Id));
                return Container([new UpdateChannel { ChannelId = leaving.Id.Id }]);
            case ContactsResolveUsername.TLId:
                var username = ContactsResolveUsername.ReadBody(call.Body).Username;
                var channel = Groups.Values.OfType<Channel>().FirstOrDefault(c => c.Username == username);
                if (channel != null)
                    return new ContactsResolvedPeer { Peer = new PeerChannel { ChannelId = channel.Id }, Users = [], Chats = [channel] };
                var user = Users.Values.FirstOrDefault(u => u.Username == username);
                return user == null
                    ? Error(400, "USERNAME_NOT_OCCUPIED")
                    : new ContactsResolvedPeer { Peer = new PeerUser { UserId = user.Id }, Users = [user], Chats = [] };
            case AuthLogOut.TLId:
                IsAuthorized = false;
                _importedDcs.Clear();
                return new AuthLoggedOut { FutureAuthToken = FutureToken };
            default:
                return AnswerActions(call) ?? Error(400, "METHOD_NOT_IMPLEMENTED_" + call.Method.ToString("x8"));
        }
    }

    // Тому, кто сам сделал изменение, сервер обновления о нём не присылает: всё нужное есть в ответе. Другие сеансы,
    // в том числе открытый после перезапуска, узнают как обычно.
    void Quietly(Action change)
    {
        _except = _caller;
        change();
        _except = 0;
    }

    static Config Config(int dc) => new()
    {
        ThisDc = dc, DcOptions = [], DcTxtDomainName = "", MeUrlPrefix = "", ReactionsDefault = null,
    };

    FakeChat ChatOf(TLObject peer)
    {
        // Сервер отвергает обращение без верного access_hash.
        switch (peer)
        {
            case InputPeerSelf:
                return _chats[PeerId.User(SelfId)];
            case InputPeerUser user:
                Assert.Equal(Users[user.UserId].AccessHash, user.AccessHash);
                return _chats[PeerId.User(user.UserId)];
            case InputPeerUserFromMessage user:
                var seen = (Message)ChatOf(user.Peer).Messages[user.MsgId];
                Assert.Contains(user.UserId, new[] { (seen.FromId as PeerUser)?.UserId, (seen.FwdFrom?.FromId as PeerUser)?.UserId }.OfType<long>());
                return _chats[PeerId.User(user.UserId)];
            case InputPeerChat group:
                return _chats[PeerId.Group(group.ChatId)];
            case InputPeerChannel channel:
                Assert.Equal(((Channel)Groups[PeerId.Channel(channel.ChannelId)]).AccessHash, channel.AccessHash);
                return _chats[PeerId.Channel(channel.ChannelId)];
            case InputChannel channel:
                Assert.Equal(((Channel)Groups[PeerId.Channel(channel.ChannelId)]).AccessHash, channel.AccessHash);
                return _chats[PeerId.Channel(channel.ChannelId)];
            default:
                throw new InvalidDataException("Неверный адрес: " + peer);
        }
    }

    Dialog Dialog(FakeChat chat) => new()
    {
        Peer = chat.Id.ToPeer(), TopMessage = chat.Top?.Id() ?? 0, UnreadCount = chat.Unread, UnreadMentionsCount = chat.UnreadMentions,
        ReadInboxMaxId = chat.ReadInboxMaxId, ReadOutboxMaxId = chat.ReadOutboxMaxId, NotifySettings = chat.Notifications, FolderId = chat.FolderId == 0 ? null : chat.FolderId,
        Pts = chat.Id.IsChannel ? chat.Box.Pts : null, Pinned = chat.PinOrder > 0, UnreadMark = chat.IsMarkedUnread,
    };

    MessagesPeerDialogs PeerDialogs(List<FakeChat> chats) => new()
    {
        Dialogs = [.. chats.Select(Dialog)], Messages = [.. chats.Where(c => c.Top != null).Select(c => c.Top)],
        Users = [.. Users.Values], Chats = [.. Groups.Values], State = State(),
    };

    TLObject Dialogs(MessagesGetDialogs request)
    {
        var all = _chats.Values.Where(c => c.Top != null && (c.PinOrder == 0 || !request.ExcludePinned) && !c.IsLeft && c.FolderId == (request.FolderId ?? 0))
            .OrderBy(c => c.PinOrder == 0).ThenBy(c => c.PinOrder).ThenByDescending(c => c.Top.Date()).ThenByDescending(c => c.Top.Id()).ToList();
        var offset = request.OffsetDate == 0 ? 0 : all.TakeWhile(c => c.Top.Date() >= request.OffsetDate && (c.Top.Date() > request.OffsetDate || c.Top.Id() >= request.OffsetId)).Count();
        var page = all.Skip(offset).Take(request.Limit).ToList();
        if (offset == 0 && page.Count == all.Count)
            return new MessagesDialogs
            {
                Dialogs = [.. page.Select(Dialog)], Messages = [.. page.Select(c => c.Top)], Users = [.. Users.Values], Chats = [.. Groups.Values],
            };
        return new MessagesDialogsSlice
        {
            Count = all.Count, Dialogs = [.. page.Select(Dialog)], Messages = [.. page.Select(c => c.Top)],
            Users = [.. Users.Values], Chats = [.. Groups.Values],
        };
    }

    TLObject History(MessagesGetHistory request)
    {
        var chat = ChatOf(request.Peer);
        var page = chat.Messages.Values.Reverse().Where(m => request.OffsetId == 0 || m.Id() < request.OffsetId)
            .Take(Math.Min(request.Limit, HistoryPageSize)).ToArray();
        if (chat.Id.IsChannel)
            return new MessagesChannelMessages
            {
                Pts = chat.Box.Pts, Count = chat.Messages.Count, Messages = page, Topics = [], Users = [.. Users.Values], Chats = [.. Groups.Values],
            };
        if (page.Length == chat.Messages.Count)
            return new MessagesMessages { Messages = page, Topics = [], Users = [.. Users.Values], Chats = [.. Groups.Values] };
        return new MessagesMessagesSlice { Count = chat.Messages.Count, Messages = page, Topics = [], Users = [.. Users.Values], Chats = [.. Groups.Values] };
    }

    TLObject Send(InputPeerBase peer, string text, long randomId, InputReplyToBase replyTo, MessageMediaBase media, long? group = null)
    {
        var chat = ChatOf(peer);
        if (!_sentByRandomId.TryGetValue(randomId, out var message))
        {
            var added = NewMessage(chat, text, SelfId);
            (added.Media, added.GroupedId) = (media, group);
            if (replyTo is InputReplyToMessage reply)
                added.ReplyTo = new MessageReplyHeader { ReplyToMsgId = reply.ReplyToMsgId };
            message = added;
            _sentByRandomId.Add(randomId, message);
            Quietly(() => Publish(chat, new UpdateNewMessage { Message = message }));
        }
        var update = chat.Box.Log.Select(e => e.Update).First(u => ((u as UpdateNewMessage)?.Message ?? (u as UpdateNewChannelMessage)?.Message)?.Id() == message.Id());
        if (ShortForm && update is UpdateNewMessage { Message: Message { Media: null } } n)
            return new UpdateShortSentMessage { Out = true, Id = message.Id(), Date = message.Date(), Pts = n.Pts, PtsCount = n.PtsCount };
        return Container([new UpdateMessageID { Id = message.Id(), RandomId = randomId }, update]);
    }

    #endregion

    #region Вход

    static readonly BigInteger P = new(HandshakeTests.ServerInner.DhPrime, isUnsigned: true, isBigEndian: true);
    readonly byte[] _salt1 = RandomNumberGenerator.GetBytes(40), _salt2 = RandomNumberGenerator.GetBytes(16);
    BigInteger _b, _gB, _v;
    BigInteger? _verifier; // пароль поставил клиент, и самого пароля сервер не знает
    byte[] _currentSalt1;
    long _srpId;
    bool _needPassword;

    TLObject AnswerLogin(ServerCall call)
    {
        switch (call.Method)
        {
            case AuthSendCode.TLId:
                var send = AuthSendCode.ReadBody(call.Body);
                Assert.Equal(("79990000000", 42, "hash"), (send.PhoneNumber, send.ApiId, send.ApiHash));
                if (call.Dc != HomeDc)
                    return Error(303, "PHONE_MIGRATE_" + HomeDc);
                if (FutureToken != null && send.Settings.LogoutTokens?.Any(t => t.SequenceEqual(FutureToken)) == true)
                    return Authorize() is AuthAuthorization a ? new AuthSentCodeSuccess { Authorization = a } : Error(401, "SESSION_PASSWORD_NEEDED");
                return new AuthSentCode { PhoneCodeHash = "h1", Type = CodeType, NextType = new AuthCodeTypeSms(), Timeout = 60 };
            case AuthResendCode.TLId:
                Assert.Equal("h1", AuthResendCode.ReadBody(call.Body).PhoneCodeHash);
                return new AuthSentCode { PhoneCodeHash = "h2", Type = new AuthSentCodeTypeSms { Length = 5 } };
            case AuthCancelCode.TLId:
                Assert.Contains(AuthCancelCode.ReadBody(call.Body).PhoneCodeHash, new[] { "h1", "h2" });
                return Bool(true);
            case AuthSignIn.TLId:
                var signIn = AuthSignIn.ReadBody(call.Body);
                Assert.Equal(call.Dc, HomeDc);
                Assert.Contains(signIn.PhoneCodeHash, new[] { "h1", "h2" });
                Assert.Equal(CodeType is AuthSentCodeTypeEmailCode, signIn.EmailVerification != null);
                if ((signIn.PhoneCode ?? ((EmailVerificationCode)signIn.EmailVerification).Code) != Code)
                    return Error(400, "PHONE_CODE_INVALID");
                if (!IsRegistered)
                    return new AuthAuthorizationSignUpRequired();
                return Authorize();
            case AccountSendVerifyEmailCode.TLId:
                Assert.Equal("me@example.com", AccountSendVerifyEmailCode.ReadBody(call.Body).Email);
                return new AccountSentEmailCode { EmailPattern = "m*@example.com", Length = 6 };
            case AccountVerifyEmail.TLId:
                if (((EmailVerificationCode)AccountVerifyEmail.ReadBody(call.Body).Verification).Code != "654321")
                    return Error(400, "EMAIL_VERIFY_EXPIRED");
                CodeType = new AuthSentCodeTypeEmailCode { EmailPattern = "m*@example.com", Length = 5 };
                return new AccountEmailVerifiedLogin { Email = "me@example.com", SentCode = new AuthSentCode { PhoneCodeHash = "h2", Type = CodeType } };
            case AccountGetPassword.TLId:
                return PasswordParameters();
            case AuthCheckPassword.TLId:
                Assert.True(_needPassword);
                if (!IsPasswordRight((InputCheckPasswordSRP)AuthCheckPassword.ReadBody(call.Body).Password))
                    return Error(400, "PASSWORD_HASH_INVALID");
                _needPassword = false;
                return Authorized();
            case AuthExportLoginToken.TLId:
                if (IsQrScanned && call.Dc != HomeDc)
                    return new AuthLoginTokenMigrateTo { DcId = HomeDc, Token = [9, 9, 9] };
                if (IsQrScanned)
                    return Authorize() is AuthAuthorization b ? new AuthLoginTokenSuccess { Authorization = b } : Error(401, "SESSION_PASSWORD_NEEDED");
                var token = RandomNumberGenerator.GetBytes(36);
                QrTokens.Add(Convert.ToBase64String(token).Replace('+', '-').Replace('/', '_').TrimEnd('='));
                return new AuthLoginToken { Token = token, Expires = (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30 };
            case AuthImportLoginToken.TLId:
                Assert.Equal((HomeDc, "090909"), (call.Dc, Convert.ToHexString(AuthImportLoginToken.ReadBody(call.Body).Token)));
                return Authorize() is AuthAuthorization c ? new AuthLoginTokenSuccess { Authorization = c } : Error(401, "SESSION_PASSWORD_NEEDED");
            default:
                return null;
        }
    }

    TLObject Authorize()
    {
        _needPassword = HasPassword;
        return _needPassword ? Error(401, "SESSION_PASSWORD_NEEDED") : Authorized();
    }

    AuthAuthorization Authorized()
    {
        IsAuthorized = true;
        return new AuthAuthorization { User = Users[SelfId] };
    }

    static byte[] Bytes256(BigInteger value)
    {
        var bytes = value.ToByteArray(isUnsigned: true, isBigEndian: true);
        return [.. new byte[256 - bytes.Length], .. bytes];
    }

    static BigInteger Number(byte[] value) => new(value, isUnsigned: true, isBigEndian: true);

    AccountPassword PasswordParameters()
    {
        var offered = Algorithm(_salt1);
        if (!HasPassword)
            return new AccountPassword { NewAlgo = offered, NewSecureAlgo = new SecurePasswordKdfAlgoUnknown(), SecureRandom = [] };
        if (Password != null)
            _currentSalt1 = _salt1;
        _v = _verifier ?? BigInteger.ModPow(3, Number(Reference.PasswordHash(Password, _salt1, _salt2)), P);
        _b = Number(RandomNumberGenerator.GetBytes(256));
        _gB = (Number(SHA256.HashData([.. Bytes256(P), .. Bytes256(3)])) * _v + BigInteger.ModPow(3, _b, P)) % P;
        return new AccountPassword
        {
            HasPassword = true, HasRecovery = true, Hint = PasswordHint, CurrentAlgo = Algorithm(_currentSalt1), NewAlgo = offered,
            NewSecureAlgo = new SecurePasswordKdfAlgoUnknown(), SecureRandom = [], SrpB = Bytes256(_gB), SrpId = ++_srpId,
        };
    }

    PasswordKdfAlgoSHA256SHA256PBKDF2HMACSHA512iter100000SHA256ModPow Algorithm(byte[] salt1) => new() { Salt1 = salt1, Salt2 = _salt2, G = 3, P = Bytes256(P) };

    // Серверная сторона SRP: пароля сервер не знает, только v.
    bool IsPasswordRight(InputCheckPasswordSRP proof)
    {
        Assert.Equal(_srpId, proof.SrpId);
        var u = Number(SHA256.HashData([.. proof.A, .. Bytes256(_gB)]));
        var s = BigInteger.ModPow(Number(proof.A) * BigInteger.ModPow(_v, u, P), _b, P);
        var mix = Reference.Xor(SHA256.HashData(Bytes256(P)), SHA256.HashData(Bytes256(3)));
        var expected = SHA256.HashData([.. mix, .. SHA256.HashData(_currentSalt1), .. SHA256.HashData(_salt2), .. proof.A, .. Bytes256(_gB), .. SHA256.HashData(Bytes256(s))]);
        return proof.M1.SequenceEqual(expected);
    }

    #endregion

    public sealed record Event(int Pts, UpdateBase Update);

    public sealed class Box
    {
        public int Pts = 1;
        public List<Event> Log { get; } = [];
        public List<Event> Unordered { get; } = []; // номер — seq
    }

    public sealed class FakeChat(PeerId id, Box box)
    {
        public PeerId Id { get; } = id;
        public Box Box { get; } = box;
        public SortedDictionary<int, MessageBase> Messages { get; } = [];
        public int LastId, ReadInboxMaxId, ReadOutboxMaxId, PinOrder;
        public bool IsLeft, IsMarkedUnread;
        public int FolderId;
        public PeerNotifySettings Notifications = new();

        public MessageBase Top => Messages.Count == 0 ? null : Messages.Values.Last();
        public int Unread => Messages.Values.Count(m => m.Id() > ReadInboxMaxId && !m.IsOutgoing());
        public int UnreadMentions => Messages.Values.OfType<Message>().Count(m => m.Mentioned && m.MediaUnread);
    }
}

/// <summary>Ошибка вызова: rpc_error внутри rpc_result.</summary>
sealed class RpcErrorObject(int code, string message) : TLObject
{
    readonly Golub.TL.Proto.RpcError _error = new() { ErrorCode = code, ErrorMessage = message };

    public string Message => _error.ErrorMessage;
    public override uint Constructor => _error.Constructor;
    public override void WriteBody(TLWriter w) => _error.WriteBody(w);
}
