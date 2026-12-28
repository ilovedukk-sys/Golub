using System;
using System.Collections.Generic;
using System.Linq;
using Golub.TL.Api;

namespace Golub.Client
{
    /// <summary>
    /// Переносит содержимое обновлений в данные клиента и сообщает о переменах. О порядке и пропусках
    /// заботится <see cref="UpdateSequencer"/>. Вызывается под общей блокировкой.
    /// </summary>
    internal sealed class UpdateHandler
    {
        private readonly Peers _peers;
        private readonly History _history;
        private readonly Dialogs _dialogs;
        private readonly Outgoing _outgoing;
        private readonly ClientEvents _events;

        // Ссылки, для которых сервер ещё готовит описание: номер страницы → сообщения с ней.
        private readonly Dictionary<long, List<KeyValuePair<PeerId, int>>> _pendingPages = new Dictionary<long, List<KeyValuePair<PeerId, int>>>();

        public UpdateHandler(Peers peers, History history, Dialogs dialogs, Outgoing outgoing, ClientEvents events)
        {
            _peers = peers;
            _history = history;
            _dialogs = dialogs;
            _outgoing = outgoing;
            _events = events;
        }

        /// <summary>Счётчики чата известны неточно, нужно запросить их у сервера.</summary>
        public event Action<PeerId> DialogNeeded;

        /// <summary>Порядок закреплённых чатов в папке неизвестен.</summary>
        public event Action<int> PinnedNeeded;

        /// <summary>Аккаунт больше не участник канала.</summary>
        public event Action<PeerId> ChannelLeft;

        /// <summary>Настройки или адреса серверов изменились.</summary>
        public event Action ConfigNeeded;

        /// <summary>Звонят или что-то случилось с нынешним разговором.</summary>
        public event Action<PhoneCallBase> CallUpdated;

        /// <summary>Служебный пакет собеседника.</summary>
        public event Action<UpdatePhoneCallSignalingData> CallSignaled;

        /// <summary>Папки изменились на другом устройстве.</summary>
        public event Action FoldersNeeded;

        /// <summary>
        /// false — в обновлении упомянут кто-то, о ком сервер не сообщил. Показать такое сообщение нельзя,
        /// нужно загрузить разницу: в ней перечислены все.
        /// </summary>
        public bool CanApply(UpdateBase update)
        {
            var message = (update as UpdateNewMessage)?.Message ?? (update as UpdateNewChannelMessage)?.Message
                ?? (update as UpdateEditMessage)?.Message ?? (update as UpdateEditChannelMessage)?.Message;
            if (message == null || message is MessageEmpty)
                return true;
            var ordinary = message as Message;
            var via = ordinary?.ViaBotId;
            return IsKnown(PeerId.Of(message)) && IsKnown(message.Author(_peers.SelfId))
                && IsKnown(PeerId.From(ordinary?.FwdFrom?.FromId)) && (via == null || _peers.Knows(PeerId.User(via.Value)));
        }

        public void MergePeers(UserBase[] users, ChatBase[] groups)
        {
            var left = groups.Select(Peers.IdOf).Where(_peers.IsLeftChannel).ToList();
            foreach (var peer in _peers.Merge(users, groups))
            {
                _events.RaisePeer(peer);
                if (peer.IsChannel && _peers.IsLeftChannel(peer) && _dialogs.Find(peer) != null)
                    LoseChannel(peer, true);
            }
            // Аккаунт вступил в канал. О том, что вышло в нём раньше, обновлений не будет, а канал может быть открыт на экране.
            foreach (var peer in left.Where(peer => !_peers.IsLeftChannel(peer)))
                _events.RaiseHistoryLost(peer);
        }

        /// <param name="isOutdated">
        /// Обновление пришло вместе с более новыми сообщениями, и те уже применены: счётчики в нём их не учитывают.
        /// </param>
        public void Apply(UpdateBase update, bool isOutdated = false)
        {
            try
            {
                Dispatch(update, isOutdated);
            }
            catch (Exception e)
            {
                // Одно непонятное обновление не должно остановить остальные.
                _events.RaiseFailed(e);
            }
        }

        private void Dispatch(UpdateBase update, bool isOutdated)
        {
            switch (update.Constructor)
            {
                case UpdateNewMessage.TLId:
                    AddMessage(((UpdateNewMessage)update).Message);
                    break;
                case UpdateNewChannelMessage.TLId:
                    AddMessage(((UpdateNewChannelMessage)update).Message);
                    break;
                case UpdateEditMessage.TLId:
                    EditMessage(((UpdateEditMessage)update).Message);
                    break;
                case UpdateEditChannelMessage.TLId:
                    EditMessage(((UpdateEditChannelMessage)update).Message);
                    break;
                case UpdateMessageID.TLId:
                    OnSent((UpdateMessageID)update);
                    break;
                case UpdateDeleteMessages.TLId:
                    DeleteMessages(((UpdateDeleteMessages)update).Messages);
                    break;
                case UpdateDeleteChannelMessages.TLId:
                    var deleted = (UpdateDeleteChannelMessages)update;
                    DeleteMessages(PeerId.Channel(deleted.ChannelId), deleted.Messages);
                    break;
                case UpdateChannelAvailableMessages.TLId:
                    var available = (UpdateChannelAvailableMessages)update;
                    var hidden = PeerId.Channel(available.ChannelId);
                    DeleteMessages(hidden, _history.Ids(hidden).Where(id => id <= available.AvailableMinId).ToArray());
                    break;

                case UpdateReadHistoryInbox.TLId:
                    var inbox = (UpdateReadHistoryInbox)update;
                    if (inbox.TopMsgId == null)
                        ReadInbox(PeerId.From(inbox.Peer), inbox.MaxId, inbox.StillUnreadCount, isOutdated);
                    break;
                case UpdateReadHistoryOutbox.TLId:
                    ReadOutbox(PeerId.From(((UpdateReadHistoryOutbox)update).Peer), ((UpdateReadHistoryOutbox)update).MaxId);
                    break;
                case UpdateReadChannelOutbox.TLId:
                    ReadOutbox(PeerId.Channel(((UpdateReadChannelOutbox)update).ChannelId), ((UpdateReadChannelOutbox)update).MaxId);
                    break;
                case UpdateReadMessagesContents.TLId:
                    foreach (var id in ((UpdateReadMessagesContents)update).Messages)
                    {
                        var readIn = _history.ChatOf(id);
                        foreach (var chat in readIn.IsEmpty ? _dialogs.WithMentions() : new List<PeerId> { readIn })
                            ReadContents(chat, id);
                    }
                    break;
                case UpdateChannelReadMessagesContents.TLId:
                    var contents = (UpdateChannelReadMessagesContents)update;
                    foreach (var id in contents.Messages)
                        ReadContents(PeerId.Channel(contents.ChannelId), id);
                    break;

                case UpdatePinnedMessages.TLId:
                    var pinned = (UpdatePinnedMessages)update;
                    PinMessages(PeerId.From(pinned.Peer), pinned.Messages, pinned.Pinned);
                    break;
                case UpdatePinnedChannelMessages.TLId:
                    var pinnedInChannel = (UpdatePinnedChannelMessages)update;
                    PinMessages(PeerId.Channel(pinnedInChannel.ChannelId), pinnedInChannel.Messages, pinnedInChannel.Pinned);
                    break;
                case UpdateWebPage.TLId:
                    SetWebPage(((UpdateWebPage)update).Webpage);
                    break;
                case UpdateChannelWebPage.TLId:
                    SetWebPage(((UpdateChannelWebPage)update).Webpage);
                    break;
                case UpdateChannelMessageViews.TLId:
                    var views = (UpdateChannelMessageViews)update;
                    Change(PeerId.Channel(views.ChannelId), views.Id, m => SetViews(m, Math.Max(m.Views ?? 0, views.Views), m.Forwards ?? 0));
                    break;
                case UpdateChannelMessageForwards.TLId:
                    var forwards = (UpdateChannelMessageForwards)update;
                    Change(PeerId.Channel(forwards.ChannelId), forwards.Id, m => SetViews(m, m.Views ?? 0, forwards.Forwards));
                    break;
                case UpdateMessageReactions.TLId:
                    var reactions = (UpdateMessageReactions)update;
                    var reactedIn = PeerId.From(reactions.Peer);
                    if (_history.Get(reactedIn, reactions.MsgId) != null)
                        Change(reactedIn, reactions.MsgId, m => m.Reactions = Reactions.Merge(m.Reactions, reactions.Reactions));
                    else
                        _events.RaiseReactions(reactedIn, reactions.MsgId, reactions.Reactions); // в кэше его уже нет, но на экране оно может быть
                    break;

                case UpdateFolderPeers.TLId:
                    foreach (var item in ((UpdateFolderPeers)update).FolderPeers)
                        Change(PeerId.From(item.Peer), dialog => dialog.FolderId = item.FolderId);
                    break;
                case UpdateDialogPinned.TLId:
                    PinDialog((UpdateDialogPinned)update);
                    break;
                case UpdatePinnedDialogs.TLId:
                    PinDialogs((UpdatePinnedDialogs)update);
                    break;
                case UpdateMessagePoll.TLId:
                    var poll = (UpdateMessagePoll)update;
                    _pollChanges[poll.PollId] = ++PollMoment;
                    if (poll.MsgId != null)
                        Change(PeerId.From(poll.Peer), poll.MsgId.Value, m => Polls.Merge(m, poll));
                    _events.RaisePoll(poll); // тот же опрос могли переслать, и обновление его называет, а сообщение — не всегда
                    break;
                case UpdateDialogUnreadMark.TLId:
                    var mark = (UpdateDialogUnreadMark)update;
                    if (mark.SavedPeerId == null)
                        Change(PeerId.From((mark.Peer as DialogPeer)?.Peer), dialog => dialog.UnreadMark = mark.Unread);
                    break;
                case UpdateDraftMessage.TLId:
                    var draft = (UpdateDraftMessage)update;
                    if (draft.TopMsgId == null && draft.SavedPeerId == null)
                        Change(PeerId.From(draft.Peer), dialog => dialog.Draft = draft.Draft);
                    break;
                case UpdateDialogFilter.TLId:
                case UpdateDialogFilterOrder.TLId:
                case UpdateDialogFilters.TLId:
                    FoldersNeeded?.Invoke();
                    break;
                case UpdateNotifySettings.TLId:
                    var settings = (UpdateNotifySettings)update;
                    var notifyPeer = settings.Peer as NotifyPeer;
                    if (notifyPeer != null)
                        Change(PeerId.From(notifyPeer.Peer), dialog => dialog.NotifySettings = settings.NotifySettings);
                    else if (NotifyDefaults.IndexOf(settings.Peer) >= 0)
                        foreach (var chat in _dialogs.SetNotifyDefaults(settings.Peer, settings.NotifySettings))
                            _events.RaiseChat(chat);
                    else
                        _events.RaiseOther(update);
                    break;

                case UpdateUserStatus.TLId:
                    var status = (UpdateUserStatus)update;
                    RaisePeer(status.UserId, _peers.SetStatus(status.UserId, status.Status));
                    break;
                case UpdateUserName.TLId:
                    var name = (UpdateUserName)update;
                    RaisePeer(name.UserId, _peers.SetName(name));
                    break;
                case UpdateUserPhone.TLId:
                    var phone = (UpdateUserPhone)update;
                    RaisePeer(phone.UserId, _peers.SetPhone(phone.UserId, phone.Phone));
                    break;
                case UpdateChannel.TLId:
                    OnChannel(PeerId.Channel(((UpdateChannel)update).ChannelId));
                    break;

                case UpdateUserTyping.TLId:
                    var typing = (UpdateUserTyping)update;
                    _events.RaiseTyping(PeerId.User(typing.UserId), PeerId.User(typing.UserId), typing.Action);
                    break;
                case UpdateChatUserTyping.TLId:
                    var groupTyping = (UpdateChatUserTyping)update;
                    _events.RaiseTyping(PeerId.Group(groupTyping.ChatId), PeerId.From(groupTyping.FromId), groupTyping.Action);
                    break;
                case UpdateChannelUserTyping.TLId:
                    var channelTyping = (UpdateChannelUserTyping)update;
                    _events.RaiseTyping(PeerId.Channel(channelTyping.ChannelId), PeerId.From(channelTyping.FromId), channelTyping.Action);
                    break;

                case UpdatePhoneCall.TLId:
                    CallUpdated?.Invoke(((UpdatePhoneCall)update).PhoneCall);
                    break;
                case UpdatePhoneCallSignalingData.TLId:
                    CallSignaled?.Invoke((UpdatePhoneCallSignalingData)update);
                    break;
                case UpdateServiceNotification.TLId:
                    _events.RaiseNotice((UpdateServiceNotification)update);
                    break;
                case UpdateConfig.TLId:
                case UpdateDcOptions.TLId:
                    ConfigNeeded?.Invoke();
                    break;
                default:
                    _events.RaiseOther(update);
                    break;
            }
        }

        #region Сообщения

        private void AddMessage(MessageBase message)
        {
            var chat = PeerId.Of(message);
            if (message is MessageEmpty || chat.IsEmpty)
                return;
            var id = message.Id();
            _history.Add(chat, message);
            Remember(chat, message);

            var sent = message.IsOutgoing() ? _outgoing.FindSent(chat, id) : null;
            if (sent != null)
                RemoveOutgoing(sent, message); // раньше остальных: тогда на экране меняется отметка, а не появляется вторая копия
            _events.RaiseAdded(chat, message);

            var dialog = _dialogs.Find(chat);
            if (dialog == null)
            {
                if (_peers.IsLeftChannel(chat))
                    return;
                dialog = _dialogs.Create(chat);
                DialogNeeded?.Invoke(chat);
            }
            if (id <= dialog.TopMessage)
                return; // уже учтено в счётчиках, которые прислал сервер
            // Между ними есть сообщения, загруженные с историей, а обновлений о них не было: значит, их уже удалили.
            // Обновление об удалении ещё придёт, но в счётчике этих сообщений нет.
            if (_history.Ids(chat).Any(i => i > dialog.TopMessage && i < id))
                _dialogs.SetInexact(chat);
            if (!message.IsOutgoing() && id > dialog.ReadInboxMaxId)
                dialog.UnreadCount++;
            if (message.IsUnreadMention())
                dialog.UnreadMentionsCount++;
            _dialogs.SetTop(chat, message);
            _events.RaiseChat(chat);
        }

        private void EditMessage(MessageBase message)
        {
            var chat = PeerId.Of(message);
            Remember(chat, message);
            var ordinary = message as Message;
            if (ordinary?.Reactions != null)
                ordinary.Reactions = Reactions.Merge((_history.Get(chat, message.Id()) as Message)?.Reactions, ordinary.Reactions);
            if (_history.Replace(chat, message))
                OnChanged(chat, message);
            else
                _events.RaiseChanged(chat, message); // в кэше его уже нет, но на экране оно может быть
        }

        private void Change(PeerId chat, int id, Action<Message> change)
        {
            var message = _history.Get(chat, id) as Message;
            if (message == null)
                return;
            change(message);
            _history.Replace(chat, message);
            OnChanged(chat, message);
        }

        // В схеме это одно необязательное поле из двух чисел: по отдельности они не записываются.
        private static void SetViews(Message message, int views, int forwards)
        {
            message.Views = views;
            message.Forwards = forwards;
        }

        private void OnChanged(PeerId chat, MessageBase message)
        {
            _events.RaiseChanged(chat, message);
            if (_dialogs.Find(chat)?.TopMessage != message.Id())
                return;
            _dialogs.SetTop(chat, message);
            _events.RaiseChat(chat);
        }

        private void DeleteMessages(int[] ids)
        {
            foreach (var group in ids.GroupBy(id => _history.ChatOf(id)).ToList())
            {
                if (!group.Key.IsEmpty)
                {
                    DeleteMessages(group.Key, group.ToArray());
                    continue;
                }
                foreach (var id in group)
                {
                    _history.RemoveUnknown(id);
                    // Чей счётчик изменился, знает только сервер.
                    foreach (var chat in _dialogs.WithUnseen(id))
                        DialogNeeded?.Invoke(chat);
                }
                _events.RaiseDeleted(default(PeerId), group.ToArray());
            }
            // Отправленное сообщение могли удалить с другого устройства раньше, чем мы о нём узнали.
            foreach (var sent in ids.Select(id => _outgoing.FindSent(id)).Where(m => m != null).ToList())
                RemoveOutgoing(sent, null);
        }

        private void DeleteMessages(PeerId chat, int[] ids)
        {
            var dialog = _dialogs.Find(chat);
            var isCountUnsure = false;
            var isExact = _dialogs.IsExact(chat);
            foreach (var id in ids)
            {
                var message = _history.Remove(chat, id);
                var sent = _outgoing.FindSent(chat, id);
                if (sent != null)
                    RemoveOutgoing(sent, null);
                // Сообщение новее top загружено вместе с историей, и в счётчиках его ещё нет.
                if (dialog == null || message != null && id > dialog.TopMessage)
                    continue;
                if (message.IsUnreadMention())
                {
                    dialog.UnreadMentionsCount = Math.Max(0, dialog.UnreadMentionsCount - 1);
                    isCountUnsure |= !isExact;
                }
                if (message == null && dialog.UnreadMentionsCount > 0)
                    isCountUnsure = true;
                if (id <= dialog.ReadInboxMaxId)
                    continue;
                if (message == null)
                {
                    isCountUnsure = true;
                    continue;
                }
                if (message.IsOutgoing())
                    continue;
                dialog.UnreadCount = Math.Max(0, dialog.UnreadCount - 1);
                isCountUnsure |= !isExact;
            }
            _events.RaiseDeleted(chat, ids);
            if (dialog == null)
                return;

            if (ids.Contains(dialog.TopMessage))
            {
                var last = _history.Get(chat, _history.Ids(chat).LastOrDefault(id => id < dialog.TopMessage));
                _dialogs.SetTop(chat, last);
                isCountUnsure |= last == null;
            }
            else
            {
                _dialogs.Save(chat);
            }
            if (isCountUnsure)
                DialogNeeded?.Invoke(chat);
            _events.RaiseChat(chat);
        }

        private void PinMessages(PeerId chat, int[] ids, bool isPinned)
        {
            foreach (var id in ids)
                Change(chat, id, message => message.Pinned = isPinned);
        }

        private void OnSent(UpdateMessageID update)
        {
            var sent = _outgoing.Find(update.RandomId);
            if (sent == null)
                return;
            var message = _history.Get(sent.Chat, update.Id);
            if (message != null)
            {
                RemoveOutgoing(sent, message);
                return;
            }
            sent.SentId = update.Id;
            sent.Error = null;
            _outgoing.Save(sent);
        }

        private void RemoveOutgoing(OutgoingMessage sent, MessageBase message)
        {
            _outgoing.Remove(sent, message);
            _events.RaiseOutgoingRemoved(sent, message);
        }

        private void Remember(PeerId chat, MessageBase message)
        {
            _peers.RememberContext(message);
            var page = ((message as Message)?.Media as MessageMediaWebPage)?.Webpage as WebPagePending;
            if (page == null)
                return;
            List<KeyValuePair<PeerId, int>> messages;
            if (!_pendingPages.TryGetValue(page.Id, out messages))
                _pendingPages.Add(page.Id, messages = new List<KeyValuePair<PeerId, int>>());
            messages.Add(new KeyValuePair<PeerId, int>(chat, message.Id()));
        }

        private void SetWebPage(WebPageBase page)
        {
            var id = (page as WebPage)?.Id ?? (page as WebPageEmpty)?.Id ?? 0;
            List<KeyValuePair<PeerId, int>> messages;
            if (!_pendingPages.TryGetValue(id, out messages))
                return;
            _pendingPages.Remove(id);
            foreach (var message in messages)
                Change(message.Key, message.Value, m =>
                {
                    var media = m.Media as MessageMediaWebPage;
                    if (media != null)
                        media.Webpage = page;
                });
        }

        #endregion

        #region Прочтение

        /// <param name="stillUnread">Сколько осталось непрочитанных на момент обновления.</param>
        /// <param name="isOutdated">Обновление старее уже известных сообщений: в stillUnread они не учтены.</param>
        public void ReadInbox(PeerId chat, int maxId, int stillUnread, bool isOutdated)
        {
            var dialog = _dialogs.Find(chat);
            if (dialog == null || maxId < dialog.ReadInboxMaxId)
                return;
            if (maxId > dialog.ReadInboxMaxId)
            {
                dialog.ReadInboxMaxId = maxId;
                var counted = isOutdated ? CountUnread(chat, maxId) : stillUnread;
                dialog.UnreadCount = counted ?? stillUnread;
                if (counted == null)
                    DialogNeeded?.Invoke(chat);
            }
            dialog.UnreadMark = false;
            OnDialogChanged(chat);
        }

        /// <summary>Чат прочитан на этом телефоне.</summary>
        /// <param name="isCountUnsure">Сколько осталось непрочитанных, знает только сервер.</param>
        /// <returns>false, если до этого места он уже был прочитан.</returns>
        public bool ReadHere(PeerId chat, int maxId, out bool isCountUnsure)
        {
            isCountUnsure = false;
            var dialog = _dialogs.Find(chat);
            if (dialog == null || maxId <= dialog.ReadInboxMaxId && !dialog.UnreadMark)
                return false;
            dialog.ReadInboxMaxId = Math.Max(maxId, dialog.ReadInboxMaxId);
            var counted = maxId >= dialog.TopMessage ? 0 : CountUnread(chat, maxId);
            isCountUnsure = counted == null;
            dialog.UnreadCount = Math.Min(dialog.UnreadCount, counted ?? dialog.UnreadCount);
            dialog.UnreadMark = false;
            OnDialogChanged(chat);
            return true;
        }

        /// <summary>Сообщения с упоминаниями, которые пользователь увидел, прочитав чат до этого места.</summary>
        public int[] ReadMentionsHere(PeerId chat, int maxId)
        {
            if (!(_dialogs.Find(chat)?.UnreadMentionsCount > 0))
                return new int[0];
            var ids = _history.Ids(chat).Where(id => id <= maxId && _history.Get(chat, id).IsUnreadMention()).ToArray();
            foreach (var id in ids)
                ReadContents(chat, id);
            return ids;
        }

        /// <summary>Пользователь прослушал голосовое на этом телефоне.</summary>
        public void ListenHere(PeerId chat, int id)
        {
            ReadContents(chat, id);
        }

        // null — в кэше есть не всё.
        private int? CountUnread(PeerId chat, int maxId)
        {
            var top = _dialogs.Find(chat).TopMessage;
            if (_history.LastId(chat) < top)
                return null;
            // Сообщения новее top загружены вместе с историей: их посчитают, когда придут обновления о них.
            return _history.After(chat, maxId)?.Count(id => id <= top && !_history.Get(chat, id).IsOutgoing());
        }

        private void ReadOutbox(PeerId chat, int maxId)
        {
            Change(chat, dialog => dialog.ReadOutboxMaxId = Math.Max(maxId, dialog.ReadOutboxMaxId));
        }

        private void ReadContents(PeerId chat, int id)
        {
            var message = _history.Get(chat, id);
            var dialog = _dialogs.Find(chat);
            var isMention = message.IsUnreadMention();
            // Упоминание новее top загружено вместе с историей, и в счётчике его ещё нет.
            if (dialog != null && dialog.UnreadMentionsCount > 0 && !(isMention && id > dialog.TopMessage))
            {
                if (isMention)
                {
                    dialog.UnreadMentionsCount--;
                    OnDialogChanged(chat);
                }
                // Сообщения нет в кэше или оно загружено уже прочитанным: было ли оно учтено, неизвестно.
                // В канале у этого обновления нет порядкового номера, и сервер мог уже вычесть его в присланном счётчике.
                if (!isMention || chat.IsChannel || !_dialogs.IsExact(chat))
                    DialogNeeded?.Invoke(chat);
            }
            if (message == null)
            {
                _history.ReadWhileLoading(chat, id);
                return;
            }
            message.SetContentRead();
            _history.Replace(chat, message);
            OnChanged(chat, message);
        }

        #endregion

        #region Список чатов

        /// <summary>Чаты, полученные от сервера: из списка, по отдельности или вместе с разницей канала.</summary>
        /// <param name="isExact">
        /// Соответствует ли снимок чата применённым обновлениям. Вызывается до того, как его сообщения попадут в кэш.
        /// </param>
        public void MergeDialogs(IEnumerable<DialogBase> dialogs, MessageBase[] messages, Func<PeerId, Dialog, bool> isExact)
        {
            var tops = new Dictionary<KeyValuePair<PeerId, int>, MessageBase>();
            foreach (var message in messages)
                tops[new KeyValuePair<PeerId, int>(PeerId.Of(message), message.Id())] = message;
            foreach (var dialog in dialogs.OfType<Dialog>())
            {
                var chat = PeerId.From(dialog.Peer);
                if (_peers.IsLeftChannel(chat))
                    continue; // канал открыли, не вступая в него: в списке чатов ему не место
                MessageBase top;
                tops.TryGetValue(new KeyValuePair<PeerId, int>(chat, dialog.TopMessage), out top);
                if (top is MessageEmpty)
                    top = null;
                if (_history.IsDeletedWhileLoading(chat, dialog.TopMessage))
                {
                    top = null;
                    dialog.TopMessage = 0;
                    DialogNeeded?.Invoke(chat);
                }
                var isPinned = dialog.Pinned;
                _dialogs.Merge(dialog, top, isExact(chat, dialog));
                if (dialog.Pinned != isPinned)
                    PinnedNeeded?.Invoke(dialog.FolderId ?? 0);
                if (top != null)
                {
                    if (_history.LastId(chat) == 0)
                        _history.Add(chat, top);
                    Remember(chat, top);
                }
                _events.RaiseChat(chat);
            }
        }

        /// <summary>В канале пропущено слишком много: всё известное о нём заменяется тем, что прислал сервер.</summary>
        public void ReplaceChannel(Dialog dialog, MessageBase[] messages)
        {
            var chat = PeerId.From(dialog.Peer);
            _history.Reset(chat);
            _dialogs.Remove(chat);
            MergeDialogs(new[] { dialog }, messages, (id, snapshot) => true);
            _events.RaiseHistoryLost(chat);
        }

        /// <param name="isGone">false — канал остался, но начать отслеживать его нужно заново.</param>
        public void LoseChannel(PeerId chat, bool isGone)
        {
            _history.Reset(chat);
            _dialogs.Remove(chat);
            if (isGone)
                ChannelLeft?.Invoke(chat);
            else
                DialogNeeded?.Invoke(chat);
            _events.RaiseHistoryLost(chat);
            _events.RaiseChat(chat);
        }

        // Когда в последний раз менялся каждый опрос.
        private readonly Dictionary<long, int> _pollChanges = new Dictionary<long, int>();

        /// <summary>Растёт с каждым изменением любого опроса.</summary>
        public int PollMoment { get; private set; }

        /// <summary>Опрос изменился после этого момента: результаты, запрошенные раньше, уже устарели.</summary>
        public bool IsPollChangedAfter(long pollId, int moment)
        {
            int changed;
            return _pollChanges.TryGetValue(pollId, out changed) && changed > moment;
        }

        /// <summary>Переписку удалили целиком: чата в списке больше нет.</summary>
        public void Forget(PeerId chat)
        {
            _history.Reset(chat);
            _dialogs.Remove(chat);
            _events.RaiseHistoryLost(chat);
            _events.RaiseChat(chat);
        }

        // Пользователь вступил в канал, вышел из него или изменились его права. Сам канал пришёл вместе с обновлением.
        private void OnChannel(PeerId chat)
        {
            if (_peers.Group(chat) != null && !_peers.IsLeftChannel(chat) && _dialogs.Find(chat) == null)
                DialogNeeded?.Invoke(chat);
        }

        private void PinDialog(UpdateDialogPinned update)
        {
            var chat = PeerId.From((update.Peer as DialogPeer)?.Peer);
            if (chat.IsEmpty)
                return;
            var folder = update.FolderId ?? 0;
            var order = _dialogs.FolderOf(folder).Pinned.Where(id => id != chat).ToList();
            if (update.Pinned)
                order.Insert(0, chat);
            SetPinned(folder, order);
            if (update.Pinned && _dialogs.Find(chat) == null)
                DialogNeeded?.Invoke(chat);
        }

        private void PinDialogs(UpdatePinnedDialogs update)
        {
            var folder = update.FolderId ?? 0;
            if (update.Order == null)
            {
                PinnedNeeded?.Invoke(folder);
                return;
            }
            var order = update.Order.OfType<DialogPeer>().Select(p => PeerId.From(p.Peer)).ToList();
            SetPinned(folder, order);
            foreach (var chat in order.Where(id => _dialogs.Find(id) == null))
                DialogNeeded?.Invoke(chat);
        }

        public void SetPinned(int folder, List<PeerId> order)
        {
            var changed = _dialogs.FolderOf(folder).Pinned.Union(order).ToList();
            _dialogs.SetPinned(folder, order);
            foreach (var chat in changed)
                _events.RaiseChat(chat);
        }

        private void Change(PeerId chat, Action<Dialog> change)
        {
            var dialog = _dialogs.Find(chat);
            if (dialog == null)
                return;
            change(dialog);
            OnDialogChanged(chat);
        }

        private void OnDialogChanged(PeerId chat)
        {
            _dialogs.Save(chat);
            _events.RaiseChat(chat);
        }

        #endregion

        private bool IsKnown(PeerId peer)
        {
            return peer.IsEmpty || _peers.Knows(peer);
        }

        private void RaisePeer(long userId, bool isKnown)
        {
            if (isKnown)
                _events.RaisePeer(PeerId.User(userId));
        }
    }
}
