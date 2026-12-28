using Golub.Client;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

/// <summary>Действия с сообщениями, поиск и сведения о людях.</summary>
sealed partial class FakeTelegram
{
    /// <summary>Сколько сообщений отдаёт поиск за раз.</summary>
    public int SearchPageSize = 3;

    public Dictionary<PeerId, SponsoredMessage> Ads { get; } = [];

    /// <summary>Что клиент сообщил о рекламе.</summary>
    public List<string> AdLog { get; } = [];

    public List<long> Contacts { get; } = [];

    /// <returns>null, если запрос не об этом.</returns>
    TLObject AnswerActions(ServerCall call)
    {
        switch (call.Method)
        {
            case MessagesEditMessage.TLId:
                var edit = MessagesEditMessage.ReadBody(call.Body);
                var edited = ChatOf(edit.Peer);
                if (edited.Messages.GetValueOrDefault(edit.Id) is not Message { Out: true } own)
                    return Error(400, "MESSAGE_ID_INVALID");
                if (own.MessageValue == edit.Message)
                    return Error(400, "MESSAGE_NOT_MODIFIED");
                Quietly(() => Edit(edited.Id, edit.Id, edit.Message));
                return Container([edited.Box.Log[^1].Update]);
            case MessagesDeleteMessages.TLId:
                var ids = MessagesDeleteMessages.ReadBody(call.Body).Id;
                var owner = _chats.Values.FirstOrDefault(c => !c.Id.IsChannel && ids.Any(c.Messages.ContainsKey));
                return owner == null ? new MessagesAffectedMessages { Pts = _common.Pts } : Delete(owner, ids);
            case ChannelsDeleteMessages.TLId:
                var channel = ChannelsDeleteMessages.ReadBody(call.Body);
                return Delete(ChatOf(channel.Channel), channel.Id);
            case MessagesForwardMessages.TLId:
                return Forward(MessagesForwardMessages.ReadBody(call.Body));
            case MessagesSetTyping.TLId:
                ChatOf(MessagesSetTyping.ReadBody(call.Body).Peer);
                return Bool(true);
            case AccountGetNotifySettings.TLId:
                return NotifyDefaults[AccountGetNotifySettings.ReadBody(call.Body).Peer switch { InputNotifyUsers => 0, InputNotifyChats => 1, _ => 2 }];
            case AccountUpdateNotifySettings.TLId:
                var notify = AccountUpdateNotifySettings.ReadBody(call.Body);
                if (notify.Peer is InputNotifyPeer one)
                {
                    ChatOf(one.Peer).Notifications = new() { MuteUntil = notify.Settings.MuteUntil };
                    return Bool(true);
                }
                ref var common = ref NotifyDefaults[notify.Peer switch { InputNotifyUsers => 0, InputNotifyChats => 1, _ => 2 }];
                common = new() { MuteUntil = notify.Settings.MuteUntil ?? common.MuteUntil, ShowPreviews = notify.Settings.ShowPreviews ?? common.ShowPreviews };
                return Bool(true);
            case MessagesSaveDraft.TLId:
                ChatOf(MessagesSaveDraft.ReadBody(call.Body).Peer);
                return Bool(true);
            case MessagesGetSponsoredMessages.TLId:
                var adPlace = ChatOf(MessagesGetSponsoredMessages.ReadBody(call.Body).Peer).Id;
                return Ads.TryGetValue(adPlace, out var ad) ? new MessagesSponsoredMessages { Messages = [ad], Users = [], Chats = [] } : new MessagesSponsoredMessagesEmpty();
            case MessagesViewSponsoredMessage.TLId:
                AdLog.Add("показ " + MessagesViewSponsoredMessage.ReadBody(call.Body).RandomId[0]);
                return Bool(true);
            case MessagesClickSponsoredMessage.TLId:
                var click = MessagesClickSponsoredMessage.ReadBody(call.Body);
                AdLog.Add((click.Media ? "нажатие на вложение " : "нажатие ") + click.RandomId[0]);
                return Bool(true);
            case MessagesReportSponsoredMessage.TLId:
                var complaint = MessagesReportSponsoredMessage.ReadBody(call.Body);
                AdLog.Add($"жалоба {complaint.RandomId[0]}: {string.Join(",", complaint.Option)}");
                return complaint.Option is [2] ? new ChannelsSponsoredMessageReportResultReported()
                    : new ChannelsSponsoredMessageReportResultChooseOption { Title = "Что не так?", Options = [new() { Text = "Обман", Option = [2] }, new() { Text = "Другое", Option = [3] }] };
            case ContactsSearch.TLId:
                var q = ContactsSearch.ReadBody(call.Body).Q;
                var people = Users.Values.Where(u => u.Id != SelfId && (u.FirstName ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
                return new ContactsFound
                {
                    MyResults = [.. people.Where(u => _chats[PeerId.User(u.Id)].Messages.Count > 0).Select(u => new PeerUser { UserId = u.Id })],
                    Results = [.. people.Select(u => new PeerUser { UserId = u.Id })],
                    Users = [.. people], Chats = [],
                };
            case ContactsGetContacts.TLId:
                return new ContactsContacts
                {
                    Contacts = [.. Contacts.Select(id => new Contact { UserId = id })], Users = [.. Contacts.Select(id => Users[id])],
                };
            case MessagesSearch.TLId:
                var search = MessagesSearch.ReadBody(call.Body);
                return Found([ChatOf(search.Peer)], search.Q, search.OffsetId, _ => true);
            case MessagesSearchGlobal.TLId:
                // Номера сообщений в разных чатах независимы, поэтому место в поиске задаёт время.
                var global = MessagesSearchGlobal.ReadBody(call.Body);
                Assert.Equal(global.OffsetRate == 0, global.OffsetPeer is InputPeerEmpty);
                return Found(_chats.Values.Where(c => !c.IsLeft), global.Q, 0, m => global.OffsetRate == 0 || m.Date < global.OffsetRate);
            case UsersGetFullUser.TLId:
                var user = UsersGetFullUser.ReadBody(call.Body).Id;
                var id = user is InputUserSelf ? SelfId : ((InputUser)user).UserId;
                Assert.True(user is InputUserSelf || Users[id].AccessHash == ((InputUser)user).AccessHash);
                return new UsersUserFull
                {
                    FullUser = new UserFull { Id = id, About = id == SelfId ? About : "о себе", Birthday = id == SelfId ? Birthday : null, Blocked = Blocked.Contains(id), CommonChatsCount = 2, Settings = new PeerSettings(), NotifySettings = new PeerNotifySettings(), BotInfo = BotInfos.GetValueOrDefault(id) },
                    Users = [Users[id]], Chats = [],
                };
            case MessagesGetFullChat.TLId:
                var chatId = MessagesGetFullChat.ReadBody(call.Body).ChatId;
                return new MessagesChatFull
                {
                    FullChat = new ChatFull
                    {
                        Id = chatId, About = "о группе", AvailableReactions = AllowedReactions, BotInfo = BotInfos.Count == 0 ? null : [.. BotInfos.Values], NotifySettings = new PeerNotifySettings(),
                        Participants = new ChatParticipants { ChatId = chatId, Participants = [new ChatParticipant { UserId = 101 }, new ChatParticipantCreator { UserId = SelfId }] },
                    },
                    Users = [], Chats = [Groups[PeerId.Group(chatId)]],
                };
            case ChannelsGetFullChannel.TLId:
                var full = ChatOf(ChannelsGetFullChannel.ReadBody(call.Body).Channel);
                return new MessagesChatFull
                {
                    FullChat = new ChannelFull
                    {
                        Id = full.Id.Id, About = "о канале", AvailableReactions = AllowedReactions, ParticipantsCount = 12345, ChatPhoto = new PhotoEmpty(), NotifySettings = new PeerNotifySettings(), BotInfo = [],
                    },
                    Users = [], Chats = [Groups[full.Id]],
                };
            default:
                return null;
        }
    }

    MessagesAffectedMessages Delete(FakeChat chat, int[] ids)
    {
        var existing = ids.Where(chat.Messages.ContainsKey).ToArray();
        if (existing.Length > 0)
            Quietly(() => Delete(chat.Id, existing));
        return new() { Pts = chat.Box.Pts, PtsCount = existing.Length };
    }

    TLObject Forward(MessagesForwardMessages request)
    {
        var from = ChatOf(request.FromPeer);
        var to = ChatOf(request.ToPeer);
        Assert.Equal(request.Id.Length, request.RandomId.Length);
        Assert.Equal(request.Id.Order(), request.Id);
        List<UpdateBase> updates = [];
        for (var i = 0; i < request.Id.Length; i++)
        {
            if (from.Messages.GetValueOrDefault(request.Id[i]) is not Message source)
                return Error(400, "MESSAGE_ID_INVALID");
            var copy = NewMessage(to, source.MessageValue, SelfId);
            copy.Media = source.Media;
            copy.FwdFrom = new MessageFwdHeader { FromId = source.FromId ?? from.Id.ToPeer(), Date = source.Date };
            updates.Add(new UpdateMessageID { Id = copy.Id, RandomId = request.RandomId[i] });
            Quietly(() => Publish(to, new UpdateNewMessage { Message = copy }));
            updates.Add(to.Box.Log[^1].Update);
        }
        return Container([.. updates]);
    }

    MessagesMessagesBase Found(IEnumerable<FakeChat> chats, string text, int before, Func<Message, bool> filter)
    {
        var all = chats.SelectMany(c => c.Messages.Values).OfType<Message>()
            .Where(m => m.MessageValue.Contains(text, StringComparison.OrdinalIgnoreCase) && (before == 0 || m.Id < before) && filter(m))
            .OrderByDescending(m => m.Date).ToArray();
        var page = all.Take(SearchPageSize).ToArray();
        return new MessagesMessagesSlice
        {
            Count = all.Length, Messages = page, NextRate = page.LastOrDefault()?.Date, Topics = [], Users = [.. Users.Values], Chats = [.. Groups.Values],
        };
    }
}
