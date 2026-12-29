using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.MTProto;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Client
{
    /// <summary>
    /// Всё, что относится к одному входу в аккаунт: данные, обновления и запросы. После выхода объект закрывается
    /// и больше ничего не меняет. Данные меняются только под общей блокировкой; запросы ждут ответа без неё.
    /// </summary>
    internal sealed class Account
    {
        private const int FirstChats = 20;
        private const int MoreChats = 100;
        private const int MoreInFolder = 15;
        private const int MaxDialogsInRequest = 100;
        private const int MaxDialogAttempts = 5;
        private const int MaxSendFailures = 5;

        // Больше в одном альбоме сервер не разрешает.
        private const int MaxAlbum = 10;
        private const int MaxFileRestarts = 3;

        private readonly object _sync;
        private readonly Database _database;
        private readonly MtpClient _client;
        private readonly ICrypto _crypto;
        private readonly ClientEvents _events;
        private readonly ClientTimings _timings;
        private readonly ApiConnection _api;
        private readonly FileStore _files;
        private readonly Peers _peers;
        private readonly History _history;
        private readonly Dialogs _dialogs;
        private readonly Outgoing _outgoing;
        private readonly PendingReads _reads;
        private readonly ChatFolders _folders;
        private readonly UpdateHandler _handler;
        private readonly UpdateSequencer _sequencer;

        private readonly Dictionary<int, Task> _loadingChats = new Dictionary<int, Task>();
        private readonly HashSet<PeerId> _neededDialogs = new HashSet<PeerId>();
        private readonly Dictionary<PeerId, int> _dialogAttempts = new Dictionary<PeerId, int>();
        private readonly HashSet<PeerId> _sending = new HashSet<PeerId>();
        private readonly HashSet<PeerId> _sendingReads = new HashSet<PeerId>();
        private readonly HashSet<PeerId> _askedForFolders = new HashSet<PeerId>();
        private bool _isLoadingDialogs;
        private bool _isLoadingFolders;
        private bool _areFoldersNeeded;
        private CancellationTokenSource _polling;

        public Account(object sync, Database database, long selfId, MtpClient client, ApiConnection api, FileStore files,
            TelegramOptions options, ClientEvents events)
        {
            _sync = sync;
            _database = database;
            _client = client;
            _api = api;
            _files = files;
            _crypto = options.Connection.Crypto;
            _events = events;
            _timings = options.Timings;
            _peers = new Peers(database, selfId);
            _history = new History(database);
            _dialogs = new Dialogs(database, _history, _peers);
            _outgoing = new Outgoing(database);
            _reads = new PendingReads(database);
            _folders = new ChatFolders(database, selfId);
            _handler = new UpdateHandler(_peers, _history, _dialogs, _outgoing, events);
            _sequencer = new UpdateSequencer(sync, database, _peers, _handler, api, events, _timings);
            Lookup = new Lookup(sync, api, _peers, _handler);
            Ads = new Ads(sync, api, _peers, _handler);
            Stickers = new StickerSets(api);
            Reactions = new Reactions(sync, api, _peers, _handler, Accept);
            Calls = new Calls(sync, api, _peers, _handler, events, _crypto, _timings, Now);
            Calls.Accepted += _sequencer.Process;
            Settings = new AccountSettings(sync, api, _peers, _dialogs, _handler, _crypto);
            Files = new AccountFiles(sync, database, api, files, options.MaxFilesSize, _peers, _history, _outgoing, events, _crypto);

            _handler.DialogNeeded += NeedDialog;
            _handler.PinnedNeeded += folder => _api.Run(() => LoadPinnedAsync(folder));
            _handler.ChannelLeft += chat => _sequencer.ForgetChannel(chat.Id);
            _handler.ConfigNeeded += () => _api.Run(LoadConfigAsync);
            _handler.FoldersNeeded += NeedFolders;
            _sequencer.Restarted += OnRestarted;
            _sequencer.Filled += StartLoadingDialogs;
            Files.Uploads.Uploaded += message => StartSending(message.Chat);
            Files.Uploads.Failed += (message, error) =>
            {
                Fail(message, error);
                StartSending(message.Chat); // остальные фото альбома могли ждать только его
            };
        }

        public AccountFiles Files { get; }
        public Lookup Lookup { get; }
        public Ads Ads { get; }
        public StickerSets Stickers { get; }
        public Reactions Reactions { get; }
        public AccountSettings Settings { get; }
        public Calls Calls { get; }

        public Peers Peers
        {
            get { return _peers; }
        }

        public Dialogs Dialogs
        {
            get { return _dialogs; }
        }

        public ChatFolders Folders
        {
            get { return _folders; }
        }

        public History History
        {
            get { return _history; }
        }

        public Outgoing Outgoing
        {
            get { return _outgoing; }
        }

        public bool IsSyncing
        {
            get { return !_sequencer.IsReady || _sequencer.IsFilling(PeerId.User(_peers.SelfId)); }
        }

        /// <summary>Догружает пропущенное за время отсутствия и отправляет то, что не успело уйти.</summary>
        public void Start()
        {
            _sequencer.FillCommon();
            // Прошлый запуск мог прерваться раньше, чем загрузились первые чаты.
            if (_sequencer.IsReady && !HasFirstChats())
                LoadFirstChats();
            foreach (var message in _outgoing.WithFiles().Where(m => m.IsWaiting && !m.File.IsUploaded))
                Files.Uploads.Start(message);
            foreach (var chat in _outgoing.Chats())
                StartSending(chat);
            foreach (var chat in _reads.Chats())
                StartSendingRead(chat);
            foreach (var pair in _database.All(Table.DialogNeeded))
                NeedDialog(new PeerId(pair.Key.Id));
            _api.Run(LoadConfigAsync);
            _api.Run(LoadNotifyDefaultsAsync);
            NeedFolders();
            _api.Run(WatchIdleAsync);
        }

        public void Process(UpdatesBase updates)
        {
            _sequencer.Process(updates);
        }

        /// <summary>Сервер мог прислать обновления, которых мы не получили.</summary>
        public void OnUpdatesLost()
        {
            _sequencer.FillCommon();
        }

        #region Список чатов

        /// <summary>Загружает следующую часть списка. Одновременные вызовы ждут одного запроса.</summary>
        /// <returns>false, если список загружен целиком.</returns>
        public async Task<bool> LoadMoreChatsAsync(int folderId, CancellationToken cancellation)
        {
            Task loading;
            lock (_sync)
            {
                if (_dialogs.FolderOf(folderId).IsComplete)
                    return false;
                if (!_loadingChats.TryGetValue(folderId, out loading))
                    _loadingChats.Add(folderId, loading = Task.Run(() => LoadChatsAsync(folderId)));
            }
            await Cancellable(loading, cancellation).ConfigureAwait(false);
            lock (_sync)
                return !_dialogs.FolderOf(folderId).IsComplete;
        }

        /// <summary>Загруженная часть списка, по порядку.</summary>
        /// <param name="folderId">0 — все чаты, 1 — архив, остальное — папки пользователя.</param>
        /// <param name="withGaps">Для счётчика: вместе с чатами ниже загруженной части папки.</param>
        public List<ChatItem> ChatsOf(int folderId, bool withGaps = false)
        {
            if (folderId <= Dialogs.ArchiveFolder)
                return _dialogs.List(folderId);
            var rules = _folders.Find(folderId);
            return rules == null ? new List<ChatItem>() : _dialogs.List(rules, Now(), withGaps);
        }

        /// <summary>
        /// Загружает следующую часть папки. Сервер папок не собирает: приходится листать общий список, пока в нём
        /// не найдётся достаточно подходящих чатов.
        /// </summary>
        /// <returns>false, если папка загружена целиком.</returns>
        public async Task<bool> LoadMoreOfFolderAsync(int folderId, CancellationToken cancellation)
        {
            FolderRules rules;
            List<PeerId> unknown;
            int wanted;
            lock (_sync)
            {
                rules = _folders.Find(folderId);
                if (rules == null)
                    return false;
                wanted = ChatsOf(folderId).Count + MoreInFolder;
                unknown = rules.Included.Where(id => _dialogs.Find(id) == null && _askedForFolders.Add(id)).ToList();
            }
            await Cancellable(LoadIncludedAsync(rules, unknown), cancellation).ConfigureAwait(false);
            if (!rules.HasKinds)
                return false;
            while (true)
            {
                int source;
                lock (_sync)
                {
                    // Дальше всех отстаёт тот список, где последний загруженный чат новее: из-за него и не видно остального.
                    var incomplete = Dialogs.SourcesOf(rules).Where(id => !_dialogs.FolderOf(id).IsComplete)
                        .OrderByDescending(id => _dialogs.FolderOf(id).OffsetDate == 0 ? int.MaxValue : _dialogs.FolderOf(id).OffsetDate).ToList();
                    if (incomplete.Count == 0)
                        return false;
                    if (ChatsOf(folderId).Count >= wanted)
                        return true;
                    source = incomplete[0];
                }
                await LoadMoreChatsAsync(source, cancellation).ConfigureAwait(false);
            }
        }

        // Чаты, добавленные в папку по одному, могут стоять в общем списке очень далеко.
        private async Task LoadIncludedAsync(FolderRules rules, List<PeerId> chats)
        {
            // Сразу после входа отсчёта обновлений ещё нет: между загрузкой чата и первым из них остался бы пропуск.
            while (chats.Count > 0)
            {
                lock (_sync)
                    if (_sequencer.IsReady)
                        break;
                await Task.Delay(_timings.Gap, _api.Closed).ConfigureAwait(false);
            }
            for (var i = 0; i < chats.Count; i += MaxDialogsInRequest)
            {
                var part = chats.Skip(i).Take(MaxDialogsInRequest).ToList();
                if (!await TryLoadDialogsAsync(part, rules).ConfigureAwait(false) && part.Count > 1)
                    foreach (var chat in part)
                        await TryLoadDialogsAsync(new List<PeerId> { chat }, rules).ConfigureAwait(false);
            }
        }

        /// <summary>Что задано в папке; у новой номер ещё свободен.</summary>
        public FolderDraft EditFolder(int id)
        {
            return _folders.Edit(id);
        }

        public async Task SaveFolderAsync(FolderDraft draft, CancellationToken cancellation)
        {
            DialogFilter filter;
            lock (_sync)
                filter = _folders.Build(draft, chat => _peers.InputPeer(chat));
            await _api.CallAsync(new MessagesUpdateDialogFilter { Id = filter.Id, Filter = filter }, cancellation).ConfigureAwait(false);
            await ReloadFoldersAsync(cancellation).ConfigureAwait(false);
        }

        public async Task DeleteFolderAsync(int id, CancellationToken cancellation)
        {
            await _api.CallAsync(new MessagesUpdateDialogFilter { Id = id }, cancellation).ConfigureAwait(false);
            await ReloadFoldersAsync(cancellation).ConfigureAwait(false);
        }

        /// <param name="ids">Все папки по порядку; 0 — «все чаты».</param>
        public async Task OrderFoldersAsync(int[] ids, CancellationToken cancellation)
        {
            await _api.CallAsync(new MessagesUpdateDialogFiltersOrder { Order = ids }, cancellation).ConfigureAwait(false);
            await ReloadFoldersAsync(cancellation).ConfigureAwait(false);
        }

        /// <summary>Папки, которые советует Telegram.</summary>
        public Task<DialogFilterSuggested[]> GetSuggestedFoldersAsync(CancellationToken cancellation)
        {
            return _api.CallAsync(new MessagesGetSuggestedDialogFilters(), cancellation);
        }

        // Сервер мог что-то поправить, поэтому показываем то, что он сохранил.
        private async Task ReloadFoldersAsync(CancellationToken cancellation)
        {
            var answer = await _api.CallAsync(new MessagesGetDialogFilters(), cancellation).ConfigureAwait(false);
            lock (_sync)
            {
                _api.Closed.ThrowIfCancellationRequested();
                if (_folders.Set(answer))
                    _events.RaiseFolders();
            }
        }

        private void NeedFolders()
        {
            _areFoldersNeeded = true;
            if (_isLoadingFolders)
                return;
            _isLoadingFolders = true;
            _api.Run(LoadFoldersAsync);
        }

        private async Task LoadFoldersAsync()
        {
            try
            {
                while (true)
                {
                    lock (_sync)
                    {
                        if (!_areFoldersNeeded)
                        {
                            _isLoadingFolders = false;
                            return;
                        }
                        _areFoldersNeeded = false;
                    }
                    var answer = await _api.CallAsync(new MessagesGetDialogFilters()).ConfigureAwait(false);
                    lock (_sync)
                    {
                        _api.Closed.ThrowIfCancellationRequested();
                        if (_folders.Set(answer))
                            _events.RaiseFolders();
                    }
                }
            }
            catch (Exception)
            {
                lock (_sync)
                    _isLoadingFolders = false;
                throw;
            }
        }

        private async Task LoadChatsAsync(int folderId)
        {
            try
            {
                MessagesGetDialogs request;
                Dialogs.Folder folder;
                while (true)
                {
                    lock (_sync)
                    {
                        // Без точки отсчёта между загрузкой и первым обновлением остался бы пропуск.
                        if (_sequencer.IsReady)
                        {
                            folder = _dialogs.FolderOf(folderId);
                            var isFirst = folder.OffsetDate == 0;
                            request = new MessagesGetDialogs
                            {
                                ExcludePinned = true,
                                FolderId = folderId,
                                OffsetDate = folder.OffsetDate,
                                OffsetId = folder.OffsetId,
                                OffsetPeer = (folder.OffsetPeer.IsEmpty ? null : _peers.InputPeer(folder.OffsetPeer)) ?? new InputPeerEmpty(),
                                Limit = isFirst ? FirstChats : MoreChats,
                            };
                            break;
                        }
                    }
                    await Task.Delay(_timings.Gap, _api.Closed).ConfigureAwait(false);
                }
                if (request.OffsetDate == 0)
                    await LoadPinnedAsync(folderId).ConfigureAwait(false);
                var answer = await _api.CallAsync(request).ConfigureAwait(false);
                lock (_sync)
                {
                    _api.Closed.ThrowIfCancellationRequested();
                    if (_dialogs.FolderOf(folderId) == folder) // иначе список начали загружать заново
                        AddChats(folderId, folder, answer);
                }
            }
            finally
            {
                lock (_sync)
                    _loadingChats.Remove(folderId);
            }
        }

        private void AddChats(int folderId, Dialogs.Folder folder, MessagesDialogsBase answer)
        {
            var all = answer as MessagesDialogs;
            var slice = answer as MessagesDialogsSlice;
            var dialogs = all?.Dialogs ?? slice?.Dialogs ?? new DialogBase[0];
            var messages = all?.Messages ?? slice?.Messages ?? new MessageBase[0];
            _handler.MergePeers(all?.Users ?? slice?.Users ?? new UserBase[0], all?.Chats ?? slice?.Chats ?? new ChatBase[0]);

            // Следующая часть начинается после последнего чата, у которого известна дата.
            var last = dialogs.OfType<Dialog>().Select(d => messages.FirstOrDefault(m => m.Id() == d.TopMessage && PeerId.Of(m) == PeerId.From(d.Peer)))
                .LastOrDefault(m => m != null && m.Date() != 0);
            folder.IsComplete = slice == null || last == null;
            if (last != null)
            {
                folder.OffsetDate = last.Date();
                folder.OffsetId = last.Id();
                folder.OffsetPeer = PeerId.Of(last);
            }
            _handler.MergeDialogs(dialogs, messages, (chat, dialog) => IsExact(chat, dialog, null));
            _dialogs.SaveFolder(folderId);
        }

        private async Task LoadPinnedAsync(int folderId)
        {
            for (var attempt = 1;; attempt++)
            {
                var answer = await _api.CallAsync(new MessagesGetPinnedDialogs { FolderId = folderId }).ConfigureAwait(false);
                lock (_sync)
                {
                    _api.Closed.ThrowIfCancellationRequested();
                    _handler.MergePeers(answer.Users, answer.Chats);
                    _handler.SetPinned(folderId, answer.Dialogs.OfType<Dialog>().Select(d => PeerId.From(d.Peer)).ToList());
                    _handler.MergeDialogs(answer.Dialogs, answer.Messages, (chat, dialog) => IsExact(chat, dialog, answer.State));
                    // Порядок могли изменить, пока шёл ответ.
                    if (answer.State.Seq == _sequencer.Seq || attempt == MaxDialogAttempts)
                        return;
                }
                await Task.Delay(_timings.Gap, _api.Closed).ConfigureAwait(false);
            }
        }

        private bool IsExact(PeerId chat, Dialog dialog, UpdatesState state)
        {
            var pts = chat.IsChannel ? dialog.Pts : state?.Pts;
            return pts != null && _sequencer.IsAt(chat, pts.Value);
        }

        private void OnRestarted()
        {
            foreach (var chat in _history.Chats().Where(chat => !chat.IsChannel))
            {
                _history.Reset(chat);
                _events.RaiseHistoryLost(chat);
            }
            // Эти сообщения доставлены, но обновления о них уже не придут.
            foreach (var chat in _outgoing.Chats())
                foreach (var sent in _outgoing.Of(chat).Where(m => m.SentId != 0 && !chat.IsChannel))
                {
                    _outgoing.Remove(sent);
                    _events.RaiseOutgoingRemoved(sent, null);
                }
            _dialogs.Reset();
            foreach (var chat in _neededDialogs.ToList())
                ForgetNeed(chat);
            LoadFirstChats();
        }

        private bool HasFirstChats()
        {
            var folder = _dialogs.FolderOf(0);
            return folder.IsComplete || folder.OffsetDate != 0;
        }

        private void LoadFirstChats()
        {
            _api.Run(async () =>
            {
                for (var delay = _timings.Retry;; delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, _timings.MaxRetry.Ticks)))
                {
                    try
                    {
                        await LoadMoreChatsAsync(0, _api.Closed).ConfigureAwait(false);
                        lock (_sync)
                        {
                            // Если отсчёт начат заново во время загрузки, её результат отброшен.
                            if (HasFirstChats())
                                return;
                        }
                        continue;
                    }
                    catch (RpcException e)
                    {
                        _events.RaiseFailed(e);
                    }
                    await Task.Delay(delay, _api.Closed).ConfigureAwait(false);
                }
            });
        }

        /// <summary>
        /// Запрашивает с сервера счётчики и последнее сообщение чата. Ответ верен, только если сделан в том же месте
        /// последовательности обновлений, где находится клиент; иначе запрос повторяется.
        /// </summary>
        public void NeedDialog(PeerId chat)
        {
            _neededDialogs.Add(chat);
            _database.Put(new DbKey(Table.DialogNeeded, chat.Value), new byte[0]);
            StartLoadingDialogs();
        }

        private void ForgetNeed(PeerId chat)
        {
            _neededDialogs.Remove(chat);
            _dialogAttempts.Remove(chat);
            _database.Remove(new DbKey(Table.DialogNeeded, chat.Value));
        }

        private void StartLoadingDialogs()
        {
            if (_isLoadingDialogs || _neededDialogs.Count == 0)
                return;
            _isLoadingDialogs = true;
            _api.Run(LoadNeededDialogsAsync);
        }

        private async Task LoadNeededDialogsAsync()
        {
            while (true)
            {
                List<PeerId> chats;
                lock (_sync)
                {
                    // О чате, к которому нельзя обратиться, сервер спросить невозможно.
                    foreach (var chat in _neededDialogs.Where(id => _peers.InputPeer(id) == null).ToList())
                        ForgetNeed(chat);
                    // Во время догрузки ответ опередил бы обновления (она закончится событием Filled),
                    // а пока сервер не знает о прочитанном здесь, его счётчики устарели.
                    chats = _neededDialogs.Where(id => !_sequencer.IsFilling(id) && _reads.Of(id) == null).Take(MaxDialogsInRequest).ToList();
                    if (chats.Count == 0)
                    {
                        _isLoadingDialogs = false;
                        return;
                    }
                    _neededDialogs.ExceptWith(chats);
                }
                // Из-за одного недоступного чата сервер отвергает весь запрос. Тогда спрашиваем по одному.
                if (!await TryLoadDialogsAsync(chats, null).ConfigureAwait(false) && chats.Count > 1)
                    foreach (var chat in chats)
                        await TryLoadDialogsAsync(new List<PeerId> { chat }, null).ConfigureAwait(false);

                bool isRepeated;
                lock (_sync)
                {
                    foreach (var chat in chats.Where(id => !_neededDialogs.Contains(id)))
                    {
                        int attempts;
                        _dialogAttempts.TryGetValue(chat, out attempts);
                        if (_dialogs.Find(chat) == null || _dialogs.IsExact(chat) || attempts + 1 >= MaxDialogAttempts)
                        {
                            ForgetNeed(chat);
                            continue;
                        }
                        _dialogAttempts[chat] = attempts + 1;
                        _neededDialogs.Add(chat);
                    }
                    isRepeated = _neededDialogs.Overlaps(chats);
                }
                if (isRepeated)
                    await Task.Delay(_timings.Gap, _api.Closed).ConfigureAwait(false);
            }
        }

        /// <param name="rules">Папка, из-за которой чаты понадобились: в ней записано, как к ним обратиться. Может быть null.</param>
        private async Task<bool> TryLoadDialogsAsync(List<PeerId> chats, FolderRules rules)
        {
            try
            {
                await LoadDialogsAsync(chats, rules).ConfigureAwait(false);
                return true;
            }
            catch (RpcException e)
            {
                if (chats.Count == 1 && (e.Type == "CHANNEL_PRIVATE" || e.Type == "CHANNEL_INVALID"))
                    lock (_sync)
                        _handler.LoseChannel(chats[0], true);
                else
                    _events.RaiseFailed(e);
                return false;
            }
        }

        private async Task LoadDialogsAsync(List<PeerId> chats, FolderRules rules)
        {
            InputDialogPeerBase[] peers;
            lock (_sync)
            {
                peers = chats.Select(id => (InputDialogPeerBase)new InputDialogPeer { Peer = _peers.InputPeer(id) ?? rules?.AddressOf(id) }).ToArray();
                foreach (var chat in chats)
                    _history.BeginLoading(chat);
            }
            try
            {
                var answer = await _api.CallAsync(new MessagesGetPeerDialogs { Peers = peers }).ConfigureAwait(false);
                lock (_sync)
                {
                    _api.Closed.ThrowIfCancellationRequested();
                    _handler.MergePeers(answer.Users, answer.Chats);
                    _handler.MergeDialogs(answer.Dialogs, answer.Messages, (chat, dialog) => IsExact(chat, dialog, answer.State));
                }
            }
            finally
            {
                lock (_sync)
                    foreach (var chat in chats)
                        _history.EndLoading(chat);
            }
        }

        #endregion

        #region Переписка

        public async Task<HistoryPage> GetHistoryAsync(PeerId chat, int before, int limit, CancellationToken cancellation)
        {
            InputPeerBase peer;
            lock (_sync)
            {
                var cached = _history.Read(chat, before, limit);
                if (cached.IsComplete && _sequencer.IsTracked(chat) && !_sequencer.IsFilling(chat))
                    return cached;
                peer = InputPeer(chat);
                _history.BeginLoading(chat);
            }
            try
            {
                var answer = await _api.CallAsync(new MessagesGetHistory { Peer = peer, OffsetId = before, Limit = limit }, cancellation).ConfigureAwait(false);
                lock (_sync)
                {
                    _api.Closed.ThrowIfCancellationRequested();
                    return AddHistory(chat, before, answer);
                }
            }
            finally
            {
                lock (_sync)
                    _history.EndLoading(chat);
            }
        }

        private HistoryPage AddHistory(PeerId chat, int before, MessagesMessagesBase answer)
        {
            var all = answer as MessagesMessages;
            var slice = answer as MessagesMessagesSlice;
            var channel = answer as MessagesChannelMessages;
            var messages = all?.Messages ?? slice?.Messages ?? channel?.Messages ?? new MessageBase[0];
            _handler.MergePeers(all?.Users ?? slice?.Users ?? channel?.Users ?? new UserBase[0],
                all?.Chats ?? slice?.Chats ?? channel?.Chats ?? new ChatBase[0]);
            // Сервер вправе вернуть меньше, чем просили, поэтому короткая страница ещё не означает начало переписки.
            var hasStart = messages.Length == 0 || all != null && before == 0;
            messages = _history.Extend(chat, before, messages, hasStart, _sequencer.IsTracked(chat));
            foreach (var message in messages)
                _peers.RememberContext(message);
            return new HistoryPage(messages, hasStart, true);
        }

        /// <summary>Отмечает чат прочитанным до указанного сообщения включительно. Без связи сервер узнает об этом позже.</summary>
        public void MarkRead(PeerId chat, int maxId)
        {
            bool isCountUnsure;
            var isChanged = _handler.ReadHere(chat, maxId, out isCountUnsure);
            var mentions = _handler.ReadMentionsHere(chat, maxId);
            if (!isChanged && mentions.Length == 0)
                return;
            _reads.Add(chat, isChanged ? maxId : 0, mentions, isCountUnsure);
            StartSendingRead(chat);
        }

        /// <summary>Голосовое прослушано. Без связи отправитель узнает об этом позже.</summary>
        public void MarkListened(PeerId chat, int id)
        {
            _handler.ListenHere(chat, id);
            _reads.Add(chat, 0, new[] { id }, false);
            StartSendingRead(chat);
        }

        private void StartSendingRead(PeerId chat)
        {
            if (_sendingReads.Add(chat))
                _api.Run(() => SendReadsAsync(chat));
        }

        private async Task SendReadsAsync(PeerId chat)
        {
            var delay = _timings.Retry;
            while (true)
            {
                PendingReads.Item read;
                InputPeerBase peer;
                InputChannelBase channel;
                lock (_sync)
                {
                    read = _reads.Of(chat);
                    peer = _peers.InputPeer(chat);
                    channel = chat.IsChannel ? _peers.InputChannel(chat) : null;
                    if (read == null || peer == null)
                    {
                        _reads.Remove(chat);
                        _sendingReads.Remove(chat);
                        return;
                    }
                }
                try
                {
                    await SendReadAsync(chat, read, peer, channel).ConfigureAwait(false);
                }
                catch (RpcException e)
                {
                    _events.RaiseFailed(e);
                    if (IsTemporary(e))
                    {
                        await Task.Delay(delay, _api.Closed).ConfigureAwait(false);
                        delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, _timings.MaxRetry.Ticks));
                        continue;
                    }
                }
                lock (_sync)
                {
                    _api.Closed.ThrowIfCancellationRequested();
                    if (_reads.Of(chat) == read) // иначе за это время прочитано ещё
                        _reads.Remove(chat);
                    if (read.IsCountUnsure || read.Mentions.Length > 0)
                        NeedDialog(chat);
                    else
                        StartLoadingDialogs();
                }
            }
        }

        private async Task SendReadAsync(PeerId chat, PendingReads.Item read, InputPeerBase peer, InputChannelBase channel)
        {
            if (channel != null)
            {
                if (read.MaxId != 0)
                    await _api.CallAsync(new ChannelsReadHistory { Channel = channel, MaxId = read.MaxId }).ConfigureAwait(false);
                if (read.Mentions.Length > 0)
                    await _api.CallAsync(new ChannelsReadMessageContents { Channel = channel, Id = read.Mentions }).ConfigureAwait(false);
                return;
            }
            if (read.MaxId != 0)
                Advance(chat, await _api.CallAsync(new MessagesReadHistory { Peer = peer, MaxId = read.MaxId }).ConfigureAwait(false));
            if (read.Mentions.Length > 0)
                Advance(chat, await _api.CallAsync(new MessagesReadMessageContents { Id = read.Mentions }).ConfigureAwait(false));
        }

        // После такой ошибки запрос мог и выполниться, и потеряться; его нужно повторить.
        private static bool IsTemporary(RpcException e)
        {
            return e.Code >= 500 || e.Code < 0 || e.Code == 420;
        }

        private void Advance(PeerId chat, MessagesAffectedMessages affected)
        {
            lock (_sync)
            {
                _api.Closed.ThrowIfCancellationRequested();
                _sequencer.Advance(chat, affected.Pts, affected.PtsCount);
            }
        }

        /// <summary>Чат открыт на экране. Для канала без этого приходят не все обновления.</summary>
        public void Open(PeerId chat)
        {
            Close();
            if (_peers.InputPeer(chat) == null)
                return;
            NeedDialog(chat);
            if (!chat.IsChannel)
                return;
            _polling = CancellationTokenSource.CreateLinkedTokenSource(_api.Closed);
            var token = _polling.Token;
            _api.Run(() => _sequencer.PollChannelAsync(chat.Id, token));
        }

        public void Close()
        {
            _polling?.Cancel();
            _polling = null;
        }

        #endregion

        #region Отправка

        public OutgoingMessage Send(PeerId chat, string text, int? replyTo)
        {
            InputPeer(chat); // ошибка сразу, а не после закрытия экрана
            if (_dialogs.Find(chat)?.Draft is DraftMessage)
                SetDraft(chat, ""); // на сервере его сотрёт сама отправка
            return Send(chat, text, null, replyTo);
        }

        public OutgoingMessage Send(PeerId chat, Sticker sticker, int? replyTo)
        {
            InputPeer(chat);
            return Send(chat, "", sticker, replyTo);
        }

        private OutgoingMessage Send(PeerId chat, string text, Sticker sticker, int? replyTo)
        {
            var message = _outgoing.Add(_crypto.RandomInt64(), chat, text, null, sticker, replyTo, Now());
            _events.RaiseOutgoing(message);
            StartSending(chat);
            return message;
        }

        /// <summary>Отправляет несколько фото одним сообщением. Одному альбому сервер разрешает десять, остальные уйдут следующим.</summary>
        /// <param name="photos">Открывают фото по очереди: сразу все в память могли бы не поместиться.</param>
        public async Task<IReadOnlyList<OutgoingMessage>> SendPhotosAsync(PeerId chat, IReadOnlyList<Func<Task<Stream>>> photos, string caption, int? replyTo, CancellationToken cancellation)
        {
            lock (_sync)
                InputPeer(chat);
            var ids = photos.Select(_ => _crypto.RandomInt64()).ToArray();
            var files = new List<OutgoingFile>();
            var uses = new List<IDisposable>();
            try
            {
                foreach (var id in ids)
                {
                    var copy = OutgoingMessage.FileNameOf(id);
                    uses.Add(_files.Use(copy));
                    using (var content = await photos[files.Count]().ConfigureAwait(false))
                        files.Add(new OutgoingFile("photo.jpg", "image/jpeg", await Files.CopyAsync(content, copy, cancellation).ConfigureAwait(false), true));
                    if (files.Last().Size == 0 || files.Last().IsBig)
                        throw new ArgumentException("Фото должно быть не пустым и не больше 10 МБ", nameof(photos));
                }
                // В очередь все попадают разом: если приложение закроют посреди копирования, половина альбома не уйдёт.
                lock (_sync)
                {
                    _api.Closed.ThrowIfCancellationRequested();
                    var messages = new List<OutgoingMessage>();
                    for (var i = 0; i < files.Count; i++)
                    {
                        var isAlone = i / MaxAlbum == (files.Count - 1) / MaxAlbum && files.Count % MaxAlbum == 1;
                        messages.Add(_outgoing.Add(ids[i], chat, i == 0 ? caption : "", files[i], null, i == 0 ? replyTo : null, Now(), isAlone ? 0 : ids[i / MaxAlbum * MaxAlbum]));
                    }
                    foreach (var message in messages)
                    {
                        _events.RaiseOutgoing(message);
                        Files.Uploads.Start(message);
                    }
                    return messages;
                }
            }
            finally
            {
                foreach (var use in uses)
                    use.Dispose();
            }
        }

        public async Task<OutgoingMessage> SendFileAsync(PeerId chat, Stream content, string name, string mimeType, bool isPhoto,
            VoiceInfo voice, RoundInfo round, string caption, int? replyTo, CancellationToken cancellation)
        {
            lock (_sync)
                InputPeer(chat);
            var randomId = _crypto.RandomInt64();
            var copy = OutgoingMessage.FileNameOf(randomId);
            using (_files.Use(copy))
            {
                var size = await Files.CopyAsync(content, copy, cancellation).ConfigureAwait(false);
                if (size == 0)
                    throw new ArgumentException("Пустой файл отправить нельзя", nameof(content));
                var file = new OutgoingFile(name, mimeType, size, isPhoto, voice, round);
                if (isPhoto && file.IsBig)
                    throw new ArgumentException("Фото больше 10 МБ можно отправить только как файл", nameof(content));
                lock (_sync)
                {
                    _api.Closed.ThrowIfCancellationRequested();
                    var message = _outgoing.Add(randomId, chat, caption, file, null, replyTo, Now());
                    _events.RaiseOutgoing(message);
                    Files.Uploads.Start(message);
                    return message;
                }
            }
        }

        /// <summary>Меняет текст или подпись. Оформление при этом пропадает.</summary>
        public async Task EditAsync(PeerId chat, int messageId, string text, CancellationToken cancellation)
        {
            InputPeerBase peer;
            lock (_sync)
                peer = InputPeer(chat);
            try
            {
                Accept(await _api.CallAsync(new MessagesEditMessage { Peer = peer, Id = messageId, Message = text }, cancellation).ConfigureAwait(false));
            }
            catch (RpcException e) when (e.Type == "MESSAGE_NOT_MODIFIED")
            {
                // Текст остался прежним.
            }
        }

        public async Task DeleteAsync(PeerId chat, int[] messageIds, bool forEveryone, CancellationToken cancellation)
        {
            UpdateBase update;
            if (chat.IsChannel)
            {
                InputChannelBase channel;
                lock (_sync)
                    channel = _peers.InputChannel(chat);
                var deleted = await _api.CallAsync(new ChannelsDeleteMessages { Channel = channel, Id = messageIds }, cancellation).ConfigureAwait(false);
                update = new UpdateDeleteChannelMessages { ChannelId = chat.Id, Messages = messageIds, Pts = deleted.Pts, PtsCount = deleted.PtsCount };
            }
            else
            {
                var deleted = await _api.CallAsync(new MessagesDeleteMessages { Id = messageIds, Revoke = forEveryone }, cancellation).ConfigureAwait(false);
                update = new UpdateDeleteMessages { Messages = messageIds, Pts = deleted.Pts, PtsCount = deleted.PtsCount };
            }
            // Самого обновления сервер не присылает, а в ответе есть всё, чтобы применить его в свою очередь.
            lock (_sync)
            {
                _api.Closed.ThrowIfCancellationRequested();
                _sequencer.Sequence(update);
            }
        }

        public async Task ForwardAsync(PeerId from, int[] messageIds, PeerId to, CancellationToken cancellation)
        {
            MessagesForwardMessages request;
            lock (_sync)
                request = new MessagesForwardMessages
                {
                    FromPeer = InputPeer(from),
                    ToPeer = InputPeer(to),
                    Id = messageIds.OrderBy(id => id).ToArray(),
                    RandomId = messageIds.Select(_ => _crypto.RandomInt64()).ToArray(),
                };
            Accept(await _api.CallAsync(request, cancellation).ConfigureAwait(false));
        }

        public async Task<JoinResult> JoinAsync(PeerId chat, CancellationToken cancellation)
        {
            ChannelsJoinChannel request;
            lock (_sync)
                request = new ChannelsJoinChannel { Channel = _peers.InputChannel(chat) };
            return (await JoinAsync(request, cancellation).ConfigureAwait(false)).Result;
        }

        public Task<InviteAnswer> JoinAsync(string invite, CancellationToken cancellation)
        {
            return JoinAsync(new MessagesImportChatInvite { Hash = invite }, cancellation);
        }

        private async Task<InviteAnswer> JoinAsync(TLMethod<MessagesChatInviteJoinResultBase> request, CancellationToken cancellation)
        {
            MessagesChatInviteJoinResultBase answer;
            try
            {
                answer = await _api.CallAsync(request, cancellation).ConfigureAwait(false);
            }
            catch (RpcException e) when (e.Type == "INVITE_REQUEST_SENT")
            {
                return new InviteAnswer(JoinResult.Requested, default(PeerId));
            }
            var updates = (answer as MessagesChatInviteJoinResultOk)?.Updates;
            if (updates == null)
                return new InviteAnswer(JoinResult.NeedsCheck, default(PeerId));
            Accept(updates);
            // Вместе с каналом сервер может прислать и связанную с ним группу, в которую никто не вступал.
            var chats = (updates as Updates)?.Chats ?? (updates as UpdatesCombined)?.Chats ?? new ChatBase[0];
            var joined = chats.FirstOrDefault(chat => (chat as Channel)?.Left == false || (chat as Chat)?.Left == false);
            return new InviteAnswer(JoinResult.Joined, joined == null ? default(PeerId) : PeerId.From(joined));
        }

        public async Task LeaveAsync(PeerId chat, bool deletesHistory, CancellationToken cancellation)
        {
            TLMethod<UpdatesBase> request;
            lock (_sync)
                request = chat.IsChannel ? (TLMethod<UpdatesBase>)new ChannelsLeaveChannel { Channel = _peers.InputChannel(chat) }
                    : new MessagesDeleteChatUser { ChatId = chat.Id, UserId = new InputUserSelf() };
            Accept(await _api.CallAsync(request, cancellation).ConfigureAwait(false));
            // Обычная группа после выхода остаётся в списке чатов, пока в ней есть сообщения.
            if (deletesHistory && !chat.IsChannel)
                await DeleteChatAsync(chat, false, cancellation).ConfigureAwait(false);
        }

        public async Task DeleteChatAsync(PeerId chat, bool forBoth, CancellationToken cancellation)
        {
            MessagesDeleteHistory request;
            lock (_sync)
                request = new MessagesDeleteHistory { Peer = InputPeer(chat), Revoke = forBoth };
            int left;
            do
            {
                // Длинную переписку сервер удаляет частями.
                var answer = await _api.CallAsync(request, cancellation).ConfigureAwait(false);
                Advance(chat, new MessagesAffectedMessages { Pts = answer.Pts, PtsCount = answer.PtsCount });
                left = answer.Offset;
            }
            while (left > 0);
            lock (_sync)
            {
                _api.Closed.ThrowIfCancellationRequested();
                _handler.Forget(chat);
            }
        }

        /// <param name="isMuted">true — без звука и уведомлений, пока не включат обратно.</param>
        public async Task SetMutedAsync(PeerId chat, bool isMuted, CancellationToken cancellation)
        {
            InputPeerBase peer;
            lock (_sync)
                peer = InputPeer(chat);
            var until = isMuted ? int.MaxValue : 0;
            await _api.CallAsync(new AccountUpdateNotifySettings
            {
                Peer = new InputNotifyPeer { Peer = peer },
                Settings = new InputPeerNotifySettings { MuteUntil = until },
            }, cancellation).ConfigureAwait(false);
            ApplyOwn(() =>
            {
                var settings = _dialogs.Find(chat)?.NotifySettings ?? new PeerNotifySettings();
                settings.MuteUntil = until;
                _handler.Apply(new UpdateNotifySettings { Peer = new NotifyPeer { Peer = chat.ToPeer() }, NotifySettings = settings });
            });
        }

        /// <summary>Запоминает недописанное сообщение; оно появится и на других устройствах.</summary>
        public void SaveDraft(PeerId chat, string text)
        {
            var peer = _peers.InputPeer(chat);
            var known = _dialogs.Find(chat)?.Draft as DraftMessage;
            if (peer == null || (known?.Message ?? "") == text)
                return;
            SetDraft(chat, text);
            _api.Run(() => _api.CallAsync(new MessagesSaveDraft { Peer = peer, Message = text }));
        }

        private void SetDraft(PeerId chat, string text)
        {
            var draft = text == "" ? (DraftMessageBase)new DraftMessageEmpty() : new DraftMessage { Message = text, Date = Now() };
            _handler.Apply(new UpdateDraftMessage { Peer = chat.ToPeer(), Draft = draft });
        }

        #region Список чатов

        // На эти действия сервер отвечает только «да», поэтому изменение применяется здесь же. Другие устройства узнают о нём сами.

        public async Task PinAsync(PeerId chat, bool isPinned, CancellationToken cancellation)
        {
            InputDialogPeer peer;
            lock (_sync)
                peer = new InputDialogPeer { Peer = InputPeer(chat) };
            await _api.CallAsync(new MessagesToggleDialogPin { Peer = peer, Pinned = isPinned }, cancellation).ConfigureAwait(false);
            ApplyOwn(() => ShowPinned(chat, isPinned));
        }

        /// <summary>
        /// Применяет то, что сделал сам пользователь. Если в это время идёт догрузка, в ней могут оказаться прежние изменения того же
        /// самого: они придут позже и отменили бы новое. Поэтому после неё оно применяется ещё раз.
        /// </summary>
        private void ApplyOwn(Action change)
        {
            lock (_sync)
            {
                _api.Closed.ThrowIfCancellationRequested();
                change();
                if (!_sequencer.IsFillingCommon)
                    return;
            }
            _api.Run(async () =>
            {
                while (true)
                {
                    await Task.Delay(_timings.Gap, _api.Closed).ConfigureAwait(false);
                    lock (_sync)
                    {
                        if (_sequencer.IsFillingCommon)
                            continue;
                        change();
                        return;
                    }
                }
            });
        }

        private void ShowPinned(PeerId chat, bool isPinned)
        {
            _handler.Apply(new UpdateDialogPinned { Peer = new DialogPeer { Peer = chat.ToPeer() }, Pinned = isPinned, FolderId = _dialogs.Find(chat)?.FolderId });
        }

        public async Task ArchiveAsync(PeerId chat, bool isArchived, CancellationToken cancellation)
        {
            InputFolderPeer peer;
            lock (_sync)
                peer = new InputFolderPeer { Peer = InputPeer(chat), FolderId = isArchived ? Dialogs.ArchiveFolder : 0 };
            var answer = await _api.CallAsync(new FoldersEditPeerFolders { FolderPeers = new[] { peer } }, cancellation).ConfigureAwait(false);
            lock (_sync)
            {
                _api.Closed.ThrowIfCancellationRequested();
                // Закреплён чат был в прежнем списке, на новое место это не переносится.
                if (_dialogs.Find(chat)?.Pinned == true)
                    ShowPinned(chat, false);
                _sequencer.Process(answer);
            }
        }

        public async Task MarkUnreadAsync(PeerId chat, bool isUnread, CancellationToken cancellation)
        {
            InputDialogPeer peer;
            lock (_sync)
                peer = new InputDialogPeer { Peer = InputPeer(chat) };
            await _api.CallAsync(new MessagesMarkDialogUnread { Peer = peer, Unread = isUnread }, cancellation).ConfigureAwait(false);
            ApplyOwn(() => _handler.Apply(new UpdateDialogUnreadMark { Peer = new DialogPeer { Peer = chat.ToPeer() }, Unread = isUnread }));
        }

        #endregion

        #region Опросы

        /// <param name="options">Пусто — отозвать голос.</param>
        public async Task VoteAsync(PeerId chat, int messageId, byte[][] options, CancellationToken cancellation)
        {
            MessagesSendVote request;
            lock (_sync)
                request = new MessagesSendVote { Peer = InputPeer(chat), MsgId = messageId, Options = options };
            var answer = await _api.CallAsync(request, cancellation).ConfigureAwait(false);
            NamePolls(chat, messageId, answer);
            Accept(answer);
        }

        public async Task RefreshPollAsync(PeerId chat, int messageId, long hash, CancellationToken cancellation)
        {
            MessagesGetPollResults request;
            int moment;
            lock (_sync)
            {
                moment = _handler.PollMoment;
                request = new MessagesGetPollResults { Peer = InputPeer(chat), MsgId = messageId, PollHash = hash };
            }
            var answer = await _api.CallAsync(request, cancellation).ConfigureAwait(false);
            var polls = NamePolls(chat, messageId, answer);
            lock (_sync)
            {
                // Пока шёл ответ, проголосовал сам пользователь или кто-то ещё, и об этом уже известно. Старые результаты это стёрли бы.
                if (!polls.Any(poll => _handler.IsPollChangedAfter(poll.PollId, moment)))
                    Accept(answer);
            }
        }

        // О каком сообщении ответ, сервер пишет не всегда, а здесь это известно. Без этого результаты не попали бы в кэш.
        private static UpdateMessagePoll[] NamePolls(PeerId chat, int messageId, UpdatesBase answer)
        {
            var updates = (answer as Updates)?.UpdatesValue ?? (answer as UpdatesCombined)?.Updates ?? new[] { (answer as UpdateShort)?.Update };
            var polls = updates.OfType<UpdateMessagePoll>().ToArray();
            foreach (var poll in polls.Where(poll => poll.MsgId == null))
            {
                poll.Peer = chat.ToPeer();
                poll.MsgId = messageId;
            }
            return polls;
        }

        #endregion

        #region Боты

        public async Task<MessagesBotCallbackAnswer> PressAsync(PeerId chat, int messageId, byte[] data, CancellationToken cancellation)
        {
            MessagesGetBotCallbackAnswer request;
            lock (_sync)
                request = new MessagesGetBotCallbackAnswer { Peer = InputPeer(chat), MsgId = messageId, Data = data };
            // Бот мог получить нажатие и просто не успеть ответить: второе нажатие вместо пользователя делать нельзя.
            return await _api.CallOnceAsync(request, cancellation).ConfigureAwait(false);
        }

        public async Task StartBotAsync(PeerId bot, string parameter)
        {
            MessagesStartBot request;
            lock (_sync)
                request = new MessagesStartBot { Bot = _peers.InputUser(bot), Peer = InputPeer(bot), RandomId = _crypto.RandomInt64(), StartParam = parameter };
            Accept(await _api.CallAsync(request).ConfigureAwait(false));
        }

        /// <summary>Отвечает боту карточкой владельца аккаунта: имя и номер.</summary>
        public Task SendOwnContactAsync(PeerId chat, int replyTo)
        {
            User self;
            lock (_sync)
                self = _peers.User(_peers.SelfId);
            return AnswerBotAsync(chat, replyTo, new InputMediaContact { PhoneNumber = self.Phone, FirstName = self.FirstName ?? "", LastName = self.LastName ?? "", Vcard = "" });
        }

        /// <summary>Отвечает боту местом на карте.</summary>
        public Task SendLocationAsync(PeerId chat, int replyTo, double latitude, double longitude)
        {
            return AnswerBotAsync(chat, replyTo, new InputMediaGeoPoint { GeoPoint = new InputGeoPoint { Lat = latitude, Long = longitude } });
        }

        private async Task AnswerBotAsync(PeerId chat, int replyTo, InputMediaBase media)
        {
            MessagesSendMedia request;
            lock (_sync)
                request = new MessagesSendMedia { Peer = InputPeer(chat), Message = "", RandomId = _crypto.RandomInt64(), ReplyTo = new InputReplyToMessage { ReplyToMsgId = replyTo }, Media = media };
            Accept(await _api.CallAsync(request).ConfigureAwait(false));
        }

        #endregion

        /// <summary>Сообщает собеседнику, что пользователь печатает. Это видно ему шесть секунд.</summary>
        public void SendTyping(PeerId chat)
        {
            var peer = _peers.InputPeer(chat);
            if (peer != null)
                _api.Run(() => _api.CallAsync(new MessagesSetTyping { Peer = peer, Action = new SendMessageTypingAction() }));
        }

        private void Accept(UpdatesBase answer)
        {
            lock (_sync)
            {
                _api.Closed.ThrowIfCancellationRequested();
                _sequencer.Process(answer);
            }
        }

        private int Now()
        {
            return (int)(_client.ServerTime - Epoch).TotalSeconds;
        }

        /// <summary>Пробует отправить ещё раз. Число random_id прежнее, поэтому второй копии не будет.</summary>
        public void Resend(OutgoingMessage message)
        {
            if (message.Error == null || _outgoing.Find(message.RandomId) != message)
                return;
            message.Error = null;
            // Альбом не отправился целиком — целиком и пробует снова, иначе фото ушли бы по одному.
            foreach (var other in _outgoing.Of(message.Chat).Where(m => m.AlbumId != 0 && m.AlbumId == message.AlbumId && m.Error != null))
                Resend(other);
            if (message.File != null)
                message.File.Restarts = 0;
            _outgoing.Save(message);
            _events.RaiseOutgoing(message);
            if (message.File?.IsUploaded == false)
                Files.Uploads.Start(message);
            else
                StartSending(message.Chat);
        }

        /// <summary>Убирает сообщение из очереди. Если запрос уже ушёл, оно всё равно может появиться в чате.</summary>
        public void Cancel(OutgoingMessage message)
        {
            if (_outgoing.Find(message.RandomId) != message)
                return;
            _outgoing.Remove(message);
            _events.RaiseOutgoingRemoved(message, null);
            StartSending(message.Chat); // его могли ждать остальные фото альбома
        }

        // Сообщения одного чата уходят строго по очереди: иначе сервер мог бы поменять их местами.
        private void StartSending(PeerId chat)
        {
            if (_sending.Add(chat))
                _api.Run(() => SendAllAsync(chat));
        }

        private async Task SendAllAsync(PeerId chat)
        {
            var failures = 0;
            while (true)
            {
                OutgoingMessage next;
                List<OutgoingMessage> album;
                TLMethod<UpdatesBase> request = null;
                MessagesUploadMedia preparing = null;
                lock (_sync)
                {
                    next = _outgoing.Next(chat);
                    if (next == null)
                    {
                        _sending.Remove(chat);
                        return;
                    }
                    var peer = _peers.InputPeer(chat);
                    if (peer == null)
                    {
                        Fail(next, "PEER_ID_INVALID");
                        continue;
                    }
                    album = _outgoing.AlbumOf(next);
                    var raw = album.Count > 1 ? album.Find(m => m.Prepared == null) : null;
                    if (raw != null)
                    {
                        // Сначала сервер сохраняет каждое фото, и только потом их можно отправить вместе.
                        next = raw;
                        preparing = new MessagesUploadMedia { Peer = peer, Media = MediaOf(raw.File) };
                    }
                    else
                    {
                        request = album.Count > 1 ? AlbumRequest(album, peer) : SendRequest(next, peer);
                    }
                }
                TimeSpan delay;
                try
                {
                    if (preparing != null)
                    {
                        var saved = await _api.CallAsync(preparing).ConfigureAwait(false);
                        lock (_sync)
                            if ((next.Prepared = AddressOf(saved)) == null)
                                Fail(next, "MEDIA_INVALID");
                        failures = 0;
                        continue;
                    }
                    var answer = await _api.CallAsync(request).ConfigureAwait(false);
                    lock (_sync)
                    {
                        _api.Closed.ThrowIfCancellationRequested();
                        OnSent(album, answer);
                    }
                    failures = 0;
                    continue;
                }
                catch (RpcException e)
                {
                    if (e.Type == "FLOOD_WAIT" || e.Type == "FLOOD_PREMIUM_WAIT" || e.Type == "SLOWMODE_WAIT")
                    {
                        delay = _timings.Seconds(e.Parameter);
                    }
                    else if (IsFileLost(e, next))
                    {
                        lock (_sync)
                            Files.Uploads.Restart(next);
                        continue;
                    }
                    else if (next.Sticker != null && !next.Sticker.IsRefreshed && e.Type.StartsWith("FILE_REFERENCE_", StringComparison.Ordinal))
                    {
                        delay = await TryRefreshAsync(next).ConfigureAwait(false) ? TimeSpan.Zero : _timings.Seconds(1);
                    }
                    else if (preparing == null && album.Count > 1 && e.Type.StartsWith("FILE_REFERENCE_", StringComparison.Ordinal) && ++failures < MaxSendFailures)
                    {
                        lock (_sync)
                            foreach (var message in album)
                                message.Prepared = null; // фото пролежали на сервере слишком долго
                        continue;
                    }
                    else if ((IsTemporary(e) || e.Type == "RANDOM_ID_DUPLICATE") && ++failures < MaxSendFailures) // сервер ещё занят прошлой попыткой
                    {
                        delay = _timings.Seconds(failures);
                    }
                    else
                    {
                        lock (_sync)
                            foreach (var message in preparing == null ? album : new List<OutgoingMessage> { next })
                                Fail(message, e.Error);
                        failures = 0;
                        continue;
                    }
                }
                await Task.Delay(delay, _api.Closed).ConfigureAwait(false);
            }
        }

        private async Task<bool> TryRefreshAsync(OutgoingMessage message)
        {
            try
            {
                await Stickers.RefreshAsync(message.Sticker).ConfigureAwait(false);
                lock (_sync)
                    _outgoing.Save(message);
                return true;
            }
            catch (RpcException e)
            {
                _events.RaiseFailed(e);
                return false;
            }
        }

        private static TLMethod<UpdatesBase> SendRequest(OutgoingMessage message, InputPeerBase peer)
        {
            var replyTo = message.ReplyTo == null ? null : new InputReplyToMessage { ReplyToMsgId = message.ReplyTo.Value };
            var file = message.File;
            if (message.Sticker != null)
                return new MessagesSendMedia { Peer = peer, Media = new InputMediaDocument { Id = message.Sticker.Address }, Message = "", RandomId = message.RandomId, ReplyTo = replyTo };
            if (file == null)
                return new MessagesSendMessage { Peer = peer, Message = message.Text, RandomId = message.RandomId, ReplyTo = replyTo, ClearDraft = true };

            return new MessagesSendMedia { Peer = peer, Media = MediaOf(file), Message = message.Text, RandomId = message.RandomId, ReplyTo = replyTo };
        }

        private static TLMethod<UpdatesBase> AlbumRequest(List<OutgoingMessage> album, InputPeerBase peer)
        {
            var replyTo = album.Select(message => message.ReplyTo).FirstOrDefault(id => id != null);
            return new MessagesSendMultiMedia
            {
                Peer = peer, ReplyTo = replyTo == null ? null : new InputReplyToMessage { ReplyToMsgId = replyTo.Value },
                MultiMedia = album.Select(message => new InputSingleMedia { Media = message.Prepared, RandomId = message.RandomId, Message = message.Text }).ToArray(),
            };
        }

        /// <summary>Как обратиться к вложению, которое сервер уже сохранил.</summary>
        private static InputMediaBase AddressOf(MessageMediaBase media)
        {
            var photo = (media as MessageMediaPhoto)?.Photo as Photo;
            return photo == null ? null : new InputMediaPhoto { Id = new InputPhoto { Id = photo.Id, AccessHash = photo.AccessHash, FileReference = photo.FileReference } };
        }

        private static InputMediaBase MediaOf(OutgoingFile file)
        {
            var uploaded = file.IsBig
                ? (InputFileBase)new InputFileBig { Id = file.FileId, Parts = file.Parts, Name = file.Name }
                : new InputFile { Id = file.FileId, Parts = file.Parts, Name = file.Name, Md5Checksum = "" }; // целость уже проверил протокол
            if (file.IsPhoto)
                return new InputMediaUploadedPhoto { File = uploaded };
            var attribute = file.Voice != null ? new DocumentAttributeAudio { Voice = true, Duration = file.Voice.Seconds, Waveform = file.Voice.Waveform }
                : file.Round != null ? new DocumentAttributeVideo { RoundMessage = true, SupportsStreaming = true, Duration = file.Round.Seconds, W = file.Round.Side, H = file.Round.Side }
                : (DocumentAttributeBase)new DocumentAttributeFilename { FileName = file.Name };
            return new InputMediaUploadedDocument
            {
                File = uploaded,
                MimeType = file.MimeType,
                ForceFile = file.Voice == null && file.Round == null, // иначе картинку, отправленную файлом, сервер превратил бы в фото
                Attributes = new[] { attribute },
            };
        }

        // FILE_PART_5_MISSING: сервер хранит загруженные части недолго.
        private static bool IsFileLost(RpcException e, OutgoingMessage message)
        {
            return message.File != null && message.File.Restarts < MaxFileRestarts &&
                   e.Error.StartsWith("FILE_PART_", StringComparison.Ordinal) && e.Error.EndsWith("_MISSING", StringComparison.Ordinal);
        }

        private void OnSent(List<OutgoingMessage> album, UpdatesBase answer)
        {
            if (album.Count > 1)
            {
                _sequencer.Process(answer);
                foreach (var message in album.Where(message => message.SentId == 0))
                    Cancel(message);
                return;
            }
            var sent = album[0];
            if (sent.Sticker != null)
                Stickers.ForgetRecent();
            var shortAnswer = answer as UpdateShortSentMessage;
            if (shortAnswer != null)
            {
                _handler.Apply(new UpdateMessageID { Id = shortAnswer.Id, RandomId = sent.RandomId });
                _sequencer.Sequence(ShortMessages.Expand(shortAnswer, sent, _peers.SelfId));
                return;
            }
            _sequencer.Process(answer);
            if (sent.SentId == 0)
                Cancel(sent); // сервер принял сообщение, но не назвал его номер; само оно придёт обновлением
        }

        private void Fail(OutgoingMessage message, string error)
        {
            if (_outgoing.Find(message.RandomId) != message)
                return;
            message.Error = error;
            _outgoing.Save(message);
            _events.RaiseOutgoing(message);
        }

        #endregion

        public void MergeSelf(UserBase self)
        {
            _handler.MergePeers(new[] { self }, new ChatBase[0]);
        }

        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private InputPeerBase InputPeer(PeerId chat)
        {
            var peer = _peers.InputPeer(chat);
            if (peer == null)
                throw new ArgumentException("Неизвестный чат: " + chat);
            return peer;
        }

        private async Task LoadConfigAsync()
        {
            _client.UpdateAddresses(await _api.CallAsync(new HelpGetConfig()).ConfigureAwait(false));
        }

        private async Task LoadNotifyDefaultsAsync()
        {
            var settings = await NotifyDefaults.LoadAsync(method => _api.CallAsync(method)).ConfigureAwait(false);
            lock (_sync)
            {
                _api.Closed.ThrowIfCancellationRequested();
                for (var i = 0; i < settings.Length; i++)
                    _handler.Apply(new UpdateNotifySettings { Peer = NotifyDefaults.Scopes[i], NotifySettings = settings[i] });
            }
        }

        private async Task WatchIdleAsync()
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromTicks(_timings.Idle.Ticks / 5), _api.Closed).ConfigureAwait(false);
                lock (_sync)
                    _sequencer.CheckIdle();
            }
        }

        private static async Task Cancellable(Task task, CancellationToken cancellation)
        {
            var cancelled = new TaskCompletionSource<bool>();
            using (cancellation.Register(() => cancelled.TrySetCanceled()))
                await (await Task.WhenAny(task, cancelled.Task).ConfigureAwait(false)).ConfigureAwait(false);
        }
    }
}
