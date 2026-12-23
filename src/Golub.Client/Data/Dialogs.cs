using System;
using System.Collections.Generic;
using System.Linq;
using Golub.TL;
using Golub.TL.Api;

namespace Golub.Client
{
    /// <summary>
    /// Список чатов: последнее сообщение, счётчики, закрепление. Снимки с сервера и обновления приходят
    /// независимо, поэтому снимок может оказаться старее уже применённых обновлений — это учитывает <see cref="Merge"/>.
    /// Вызывается под общей блокировкой.
    /// </summary>
    internal sealed class Dialogs
    {
        public const int ArchiveFolder = 1;

        private readonly Database _database;
        private readonly History _history;
        private readonly Peers _peers;
        private readonly Dictionary<PeerId, Entry> _entries = new Dictionary<PeerId, Entry>();
        private readonly Dictionary<int, Folder> _folders = new Dictionary<int, Folder>();
        private readonly NotifyDefaults _defaults = new NotifyDefaults();

        public Dialogs(Database database, History history, Peers peers)
        {
            _database = database;
            _history = history;
            _peers = peers;
            foreach (var pair in database.All(Table.Dialog))
                _entries.Add(new PeerId(pair.Key.Id), new Entry { Dialog = (Dialog)DialogBase.Read(new TLReader(pair.Value)) });
            foreach (var pair in database.All(Table.Folder))
                _folders.Add((int)pair.Key.Id, Folder.Read(new TLReader(pair.Value)));
            foreach (var pair in database.All(Table.NotifyDefaults))
                _defaults.Set(NotifyDefaults.Scopes[pair.Key.Id], PeerNotifySettings.Read(new TLReader(pair.Value)));
        }

        public PeerNotifySettings GetNotifyDefaults(int scope)
        {
            return _defaults[scope] ?? new PeerNotifySettings();
        }

        /// <summary>Запоминает общую настройку уведомлений.</summary>
        /// <returns>Чаты, на которые она действует; пусто, если она не изменилась.</returns>
        public List<PeerId> SetNotifyDefaults(NotifyPeerBase scope, PeerNotifySettings settings)
        {
            if (!_defaults.Set(scope, settings))
                return new List<PeerId>();
            _database.Put(new DbKey(Table.NotifyDefaults, NotifyDefaults.IndexOf(scope)), settings);
            return _entries.Keys.Where(chat => _defaults.For(chat, _peers.Group(chat)) == settings).ToList();
        }

        public Dialog Find(PeerId chat)
        {
            Entry entry;
            return _entries.TryGetValue(chat, out entry) ? entry.Dialog : null;
        }

        public ChatItem Item(PeerId chat)
        {
            Entry entry;
            return _entries.TryGetValue(chat, out entry) ? Item(chat, entry, entry.Dialog.Pinned) : null;
        }

        /// <summary>
        /// Чаты папки по порядку. Список с сервера загружается частями; чаты, известные из обновлений, но стоящие
        /// ниже загруженной части, не показываются: между ними были бы пропуски.
        /// </summary>
        public List<ChatItem> List(int folderId)
        {
            var folder = FolderOf(folderId);
            var chats = _entries
                .Where(pair => (pair.Value.Dialog.FolderId ?? 0) == folderId && !_peers.IsMigratedGroup(pair.Key))
                .Select(pair => Item(pair.Key, pair.Value, pair.Value.Dialog.Pinned))
                .Where(item => item.Date != 0 && (item.IsPinned || IsLoaded(item, folder)));
            return Sort(chats, folder.Pinned);
        }

        /// <summary>Чаты папки, которую настроил пользователь.</summary>
        /// <param name="now">Секунды с 1970 года.</param>
        /// <param name="withGaps">Вместе с чатами, которые стоят ниже загруженной части: для счётчика пропуски между ними неважны.</param>
        public List<ChatItem> List(FolderRules rules, double now, bool withGaps)
        {
            var sources = SourcesOf(rules).Select(FolderOf).ToList();
            var chats = _entries
                .Where(pair => !_peers.IsMigratedGroup(pair.Key))
                .Select(pair => Item(pair.Key, pair.Value, rules.Pinned.Contains(pair.Key)))
                .Where(item => item.Date != 0 && rules.Contains(item, item.Id.IsUser ? _peers.User(item.Id.Id) : null, _peers.Group(item.Id), _peers.SelfId, now))
                // Чаты собираются из общего списка и архива, и ниже того места, докуда загружены оба, были бы пропуски.
                .Where(item => withGaps || item.IsPinned || !rules.HasKinds || sources.TrueForAll(source => IsLoaded(item, source)));
            return Sort(chats, rules.Pinned);
        }

        /// <summary>Какие списки нужно загрузить, чтобы в папке были все чаты.</summary>
        public static int[] SourcesOf(FolderRules rules)
        {
            return rules.HasArchived ? new[] { 0, ArchiveFolder } : new[] { 0 };
        }

        private static List<ChatItem> Sort(IEnumerable<ChatItem> chats, List<PeerId> pinned)
        {
            var places = pinned.Select((id, index) => new { id, index }).ToDictionary(p => p.id, p => p.index);
            return chats
                .OrderBy(item => item.IsPinned ? 0 : 1)
                .ThenBy(item => item.IsPinned ? PinnedIndex(places, item.Id) : 0)
                .ThenByDescending(item => item.Date)
                .ThenByDescending(item => item.LastMessage?.Id() ?? 0)
                .ThenBy(item => item.Id.Value)
                .ToList();
        }

        /// <summary>
        /// Личные чаты и обычные группы, где сообщение с этим номером могло быть непрочитанным, хотя в кэше его нет.
        /// Об удалении сервер сообщает без указания чата.
        /// </summary>
        public List<PeerId> WithUnseen(int messageId)
        {
            // Упоминания считаются отдельно: чат может быть прочитан дальше, а упоминание — ещё нет.
            return _entries.Where(pair => !pair.Key.IsChannel && messageId < pair.Value.Dialog.TopMessage
                    && (pair.Value.Dialog.UnreadCount > 0 && messageId > pair.Value.Dialog.ReadInboxMaxId || pair.Value.Dialog.UnreadMentionsCount > 0))
                .Select(pair => pair.Key).ToList();
        }

        /// <summary>Личные чаты и обычные группы, где есть непрочитанные упоминания.</summary>
        public List<PeerId> WithMentions()
        {
            return _entries.Where(pair => !pair.Key.IsChannel && pair.Value.Dialog.UnreadMentionsCount > 0).Select(pair => pair.Key).ToList();
        }

        /// <summary>Сохраняет изменённый диалог.</summary>
        public void Save(PeerId chat)
        {
            _database.Put(new DbKey(Table.Dialog, chat.Value), _entries[chat].Dialog);
        }

        /// <summary>
        /// Чат, о котором стало известно из нового сообщения. Счётчики в нём неточные: их нужно запросить у сервера.
        /// </summary>
        public Dialog Create(PeerId chat)
        {
            var dialog = new Dialog { Peer = chat.ToPeer(), NotifySettings = new PeerNotifySettings() };
            _entries.Add(chat, new Entry { Dialog = dialog });
            return dialog;
        }

        public void Remove(PeerId chat)
        {
            if (!_entries.Remove(chat))
                return;
            _database.Remove(new DbKey(Table.Dialog, chat.Value));
        }

        /// <summary>Ставит последнее сообщение; null — пока неизвестно, нужно спросить у сервера.</summary>
        public void SetTop(PeerId chat, MessageBase message)
        {
            var entry = _entries[chat];
            entry.Top = message;
            entry.Dialog.TopMessage = message?.Id() ?? 0;
            Save(chat);
        }

        /// <summary>
        /// Снимок сделан ровно на том месте, до которого применены обновления, поэтому счётчики чата верны.
        /// Иначе неизвестно, учтены ли в снимке удаления, обновления о которых придут следом.
        /// </summary>
        public bool IsExact(PeerId chat)
        {
            Entry entry;
            return _entries.TryGetValue(chat, out entry) && entry.IsExact;
        }

        public void SetInexact(PeerId chat)
        {
            _entries[chat].IsExact = false;
        }

        /// <summary>Накладывает снимок диалога, полученный от сервера.</summary>
        /// <param name="top">Последнее сообщение из того же ответа.</param>
        public void Merge(Dialog dialog, MessageBase top, bool isExact)
        {
            var chat = PeerId.From(dialog.Peer);
            Entry entry;
            if (_entries.TryGetValue(chat, out entry))
            {
                var known = entry.Dialog;
                if (known.TopMessage > dialog.TopMessage && !isExact)
                {
                    // Снимок старее обновлений: сообщения, пришедшие после него, сервер ещё не посчитал.
                    var newer = _history.After(chat, dialog.TopMessage);
                    dialog.UnreadCount += newer?.Count(id => id > known.ReadInboxMaxId && id <= known.TopMessage && !_history.Get(chat, id).IsOutgoing()) ?? 0;
                    dialog.TopMessage = known.TopMessage;
                    top = entry.Top;
                }
                if (known.ReadInboxMaxId > dialog.ReadInboxMaxId)
                {
                    // Чат прочитан на этом телефоне, а сервер ещё не знает: сколько осталось, он скажет позже.
                    dialog.ReadInboxMaxId = known.ReadInboxMaxId;
                    dialog.UnreadCount = known.UnreadCount;
                    dialog.UnreadMentionsCount = known.UnreadMentionsCount;
                    if (!isExact && known.TopMessage != 0)
                    {
                        // Эти счётчики не знают о сообщениях, которые новее известных. Их прибавят обновления, они ещё в пути.
                        dialog.TopMessage = known.TopMessage;
                        top = entry.Top;
                    }
                    isExact = false;
                }
                dialog.ReadOutboxMaxId = Math.Max(dialog.ReadOutboxMaxId, known.ReadOutboxMaxId);
            }
            // О закреплении сообщают отдельные обновления; порядок закреплённых известен только из них.
            dialog.Pinned = FolderOf(dialog.FolderId ?? 0).Pinned.Contains(chat);
            _entries[chat] = new Entry { Dialog = dialog, Top = top, IsExact = isExact };
            Save(chat);
        }

        #region Папки: основной список и архив

        public Folder FolderOf(int id)
        {
            Folder folder;
            if (!_folders.TryGetValue(id, out folder))
                _folders.Add(id, folder = new Folder());
            return folder;
        }

        public void SaveFolder(int id)
        {
            _database.Put(new DbKey(Table.Folder, id), FolderOf(id).ToBytes());
        }

        /// <summary>Список нужно загрузить заново: обновления за время отсутствия потеряны.</summary>
        public void Reset()
        {
            foreach (var chat in _entries.Keys.ToList())
                Remove(chat);
            foreach (var id in _folders.Keys.ToList())
            {
                _folders[id] = new Folder();
                SaveFolder(id);
            }
        }

        public void SetPinned(int folderId, List<PeerId> order)
        {
            foreach (var pair in _entries.Where(pair => (pair.Value.Dialog.FolderId ?? 0) == folderId).ToList())
                if (pair.Value.Dialog.Pinned != order.Contains(pair.Key))
                {
                    pair.Value.Dialog.Pinned = !pair.Value.Dialog.Pinned;
                    Save(pair.Key);
                }
            FolderOf(folderId).Pinned = order;
            SaveFolder(folderId);
        }

        private static bool IsLoaded(ChatItem item, Folder folder)
        {
            return folder.IsComplete || folder.OffsetDate != 0 && item.Date >= folder.OffsetDate;
        }

        private static int PinnedIndex(Dictionary<PeerId, int> pinned, PeerId chat)
        {
            int index;
            return pinned.TryGetValue(chat, out index) ? index : int.MaxValue;
        }

        #endregion

        private ChatItem Item(PeerId chat, Entry entry, bool isPinned)
        {
            if (entry.Top == null && entry.Dialog.TopMessage != 0)
                entry.Top = _history.Get(chat, entry.Dialog.TopMessage);
            entry.TopDate = entry.Top?.Date() ?? entry.TopDate;
            var date = Math.Max(entry.TopDate, (entry.Dialog.Draft as DraftMessage)?.Date ?? 0);
            return new ChatItem(chat, _peers.Title(chat), entry.Dialog, entry.Top, date, _defaults.For(chat, _peers.Group(chat)), isPinned);
        }

        private sealed class Entry
        {
            public Dialog Dialog;

            // Чтобы не разбирать сообщение при каждом показе списка.
            public MessageBase Top;

            // Если последнее сообщение удалили, чат остаётся на месте, пока сервер не назовёт предыдущее.
            public int TopDate;

            public bool IsExact;
        }

        /// <summary>Докуда загружен список папки.</summary>
        internal sealed class Folder
        {
            public bool IsComplete;
            public int OffsetDate;
            public int OffsetId;
            public PeerId OffsetPeer;
            public List<PeerId> Pinned = new List<PeerId>();

            public static Folder Read(TLReader r)
            {
                return new Folder
                {
                    IsComplete = r.ReadBool(),
                    OffsetDate = r.ReadInt32(),
                    OffsetId = r.ReadInt32(),
                    OffsetPeer = new PeerId(r.ReadInt64()),
                    Pinned = r.ReadVector(TLReader.ReadInt64).Select(id => new PeerId(id)).ToList(),
                };
            }

            public byte[] ToBytes()
            {
                var w = new TLWriter();
                w.WriteBool(IsComplete);
                w.WriteInt32(OffsetDate);
                w.WriteInt32(OffsetId);
                w.WriteInt64(OffsetPeer.Value);
                w.WriteVector(Pinned.Select(id => id.Value).ToArray(), "pinned");
                return w.ToArray();
            }
        }
    }
}
