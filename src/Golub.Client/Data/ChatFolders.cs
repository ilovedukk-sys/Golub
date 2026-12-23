using System;
using System.Collections.Generic;
using System.Linq;
using Golub.TL;
using Golub.TL.Api;

namespace Golub.Client
{
    /// <summary>
    /// Папка со списком чатов. Папки настраивают в Telegram, и они одинаковы на всех устройствах:
    /// https://core.telegram.org/api/folders
    /// </summary>
    public sealed class ChatFolder
    {
        internal ChatFolder(int id, string title)
        {
            Id = id;
            Title = title;
        }

        /// <summary>0 — все чаты. Номер 1 всегда занят архивом, его среди папок нет.</summary>
        public int Id { get; }

        /// <summary>null для папки «все чаты».</summary>
        public string Title { get; }
    }

    /// <summary>Настройка папки: что в ней показывать.</summary>
    public sealed class FolderDraft
    {
        internal FolderDraft(int id, DialogFilter source)
        {
            Id = id;
            Source = source;
            Title = source.Title.Text;
            Contacts = source.Contacts;
            NonContacts = source.NonContacts;
            Groups = source.Groups;
            Channels = source.Broadcasts;
            Bots = source.Bots;
            HidesMuted = source.ExcludeMuted;
            HidesRead = source.ExcludeRead;
            HidesArchived = source.ExcludeArchived;
        }

        public int Id { get; }
        public string Title { get; set; }

        /// <summary>Папку завели по ссылке-приглашению. Менять в ней можно только название и чаты, а это умеют не все приложения.</summary>
        public bool IsShared { get; internal set; }

        public bool Contacts { get; set; }
        public bool NonContacts { get; set; }
        public bool Groups { get; set; }
        public bool Channels { get; set; }
        public bool Bots { get; set; }
        public bool HidesMuted { get; set; }
        public bool HidesRead { get; set; }
        public bool HidesArchived { get; set; }

        /// <summary>Чаты, которые в папке всегда.</summary>
        public HashSet<PeerId> Included { get; internal set; } = new HashSet<PeerId>();
        public HashSet<PeerId> Excluded { get; internal set; } = new HashSet<PeerId>();

        /// <summary>Из чего папка сделана: значок, цвет и закреплённые чаты остаются прежними.</summary>
        internal DialogFilter Source { get; }
    }

    /// <summary>Какие чаты попадают в папку.</summary>
    internal sealed class FolderRules
    {
        private readonly DialogFilter _rules;
        private readonly HashSet<PeerId> _included;
        private readonly HashSet<PeerId> _excluded;
        private readonly Dictionary<PeerId, InputPeerBase> _addresses = new Dictionary<PeerId, InputPeerBase>();

        /// <param name="rules">null — папка по ссылке-приглашению: в ней только перечисленные чаты.</param>
        public FolderRules(int id, string title, InputPeerBase[] pinned, InputPeerBase[] included, DialogFilter rules, long selfId)
        {
            Id = id;
            Title = title;
            _rules = rules ?? new DialogFilter { ExcludePeers = new InputPeerBase[0] };
            foreach (var peer in pinned.Concat(included))
                _addresses[PeerId.From(peer, selfId)] = peer;
            Pinned = pinned.Select(peer => PeerId.From(peer, selfId)).ToList();
            _included = new HashSet<PeerId>(_addresses.Keys);
            _excluded = new HashSet<PeerId>(_rules.ExcludePeers.Select(peer => PeerId.From(peer, selfId)));
        }

        public int Id { get; }
        public string Title { get; }

        /// <summary>Закреплённые в этой папке, по порядку. С закреплёнными в общем списке они не связаны.</summary>
        public List<PeerId> Pinned { get; }

        /// <summary>Чаты, которые добавлены по одному.</summary>
        public IEnumerable<PeerId> Included
        {
            get { return _included; }
        }

        /// <summary>В папку попадают и целые виды чатов, поэтому полный список виден, только когда загружены все чаты.</summary>
        public bool HasKinds
        {
            get { return _rules.Contacts || _rules.NonContacts || _rules.Groups || _rules.Broadcasts || _rules.Bots; }
        }

        public bool HasArchived
        {
            get { return !_rules.ExcludeArchived; }
        }

        public InputPeerBase AddressOf(PeerId chat)
        {
            return _addresses[chat];
        }

        /// <param name="now">Секунды с 1970 года: по ним видно, включился ли звук.</param>
        public bool Contains(ChatItem chat, User user, ChatBase group, long selfId, double now)
        {
            if (_included.Contains(chat.Id))
                return true;
            if (_excluded.Contains(chat.Id))
                return false;
            var hasMention = chat.UnreadMentionsCount > 0;
            if (_rules.ExcludeMuted && chat.MuteUntil > now && !hasMention)
                return false;
            if (_rules.ExcludeRead && chat.UnreadCount == 0 && !chat.IsMarkedUnread && !hasMention)
                return false;
            if (_rules.ExcludeArchived && chat.FolderId == Dialogs.ArchiveFolder)
                return false;
            if (!chat.Id.IsUser)
                return (group as Channel)?.Broadcast == true ? _rules.Broadcasts : _rules.Groups;
            if (user?.Bot == true)
                return _rules.Bots;
            return chat.Id.Id == selfId || user?.Contact == true ? _rules.Contacts : _rules.NonContacts;
        }
    }

    /// <summary>Папки аккаунта, по порядку. Вызывается под общей блокировкой.</summary>
    internal sealed class ChatFolders
    {
        // Ноль — «все чаты», единица — архив.
        private const int FirstId = 2;

        private static readonly DbKey Key = new DbKey(Table.Common, 2);

        private readonly Database _database;
        private readonly long _selfId;
        private DialogFilterBase[] _filters;

        public ChatFolders(Database database, long selfId)
        {
            _database = database;
            _selfId = selfId;
            var saved = database.Get(Key);
            Read(saved == null ? new DialogFilterBase[0] : MessagesDialogFilters.Read(new TLReader(saved)).Filters);
        }

        /// <summary>Вместе с папкой «все чаты»: у неё тоже есть место в порядке.</summary>
        public List<ChatFolder> All { get; private set; }

        public List<FolderRules> Rules { get; private set; }

        /// <returns>null, если такой папки нет.</returns>
        public FolderRules Find(int id)
        {
            return Rules.Find(rules => rules.Id == id);
        }

        /// <returns>false, если ничего не изменилось.</returns>
        public bool Set(MessagesDialogFilters answer)
        {
            var data = answer.ToBytes();
            if (_database.Get(Key)?.SequenceEqual(data) == true)
                return false;
            _database.Put(Key, data);
            Read(answer.Filters);
            return true;
        }

        /// <param name="id">0 — новая папка.</param>
        public FolderDraft Edit(int id)
        {
            var filter = _filters.OfType<DialogFilter>().FirstOrDefault(f => f.Id == id);
            var shared = _filters.OfType<DialogFilterChatlist>().FirstOrDefault(f => f.Id == id);
            if (filter == null)
            {
                filter = new DialogFilter
                {
                    Title = shared?.Title ?? new TextWithEntities { Text = "", Entities = new MessageEntityBase[0] },
                    PinnedPeers = shared?.PinnedPeers ?? new InputPeerBase[0], IncludePeers = shared?.IncludePeers ?? new InputPeerBase[0], ExcludePeers = new InputPeerBase[0],
                };
                if (shared == null)
                    id = Enumerable.Range(FirstId, 256 - FirstId).First(free => Rules.TrueForAll(rules => rules.Id != free));
            }
            return new FolderDraft(id, filter)
            {
                IsShared = shared != null,
                Included = new HashSet<PeerId>(filter.PinnedPeers.Concat(filter.IncludePeers).Select(peer => PeerId.From(peer, _selfId))),
                Excluded = new HashSet<PeerId>(filter.ExcludePeers.Select(peer => PeerId.From(peer, _selfId))),
            };
        }

        /// <param name="find">Как обратиться к чату; null — неизвестно.</param>
        public DialogFilter Build(FolderDraft draft, Func<PeerId, InputPeerBase> find)
        {
            var source = draft.Source;
            var known = source.PinnedPeers.Concat(source.IncludePeers).Concat(source.ExcludePeers).GroupBy(peer => PeerId.From(peer, _selfId)).ToDictionary(g => g.Key, g => g.First());
            Func<IEnumerable<PeerId>, InputPeerBase[]> address = chats => chats.Select(chat => find(chat) ?? (known.ContainsKey(chat) ? known[chat] : null)).Where(peer => peer != null).ToArray();
            var pinned = source.PinnedPeers.Select(peer => PeerId.From(peer, _selfId)).Where(draft.Included.Contains).ToList();
            return new DialogFilter
            {
                Id = draft.Id,
                Title = draft.Title == source.Title.Text ? source.Title : new TextWithEntities { Text = draft.Title, Entities = new MessageEntityBase[0] },
                TitleNoanimate = source.TitleNoanimate, Emoticon = source.Emoticon, Color = source.Color,
                Contacts = draft.Contacts, NonContacts = draft.NonContacts, Groups = draft.Groups, Broadcasts = draft.Channels, Bots = draft.Bots,
                ExcludeMuted = draft.HidesMuted, ExcludeRead = draft.HidesRead, ExcludeArchived = draft.HidesArchived,
                PinnedPeers = address(pinned), IncludePeers = address(draft.Included.Where(chat => !pinned.Contains(chat))),
                ExcludePeers = address(draft.Excluded.Where(chat => !draft.Included.Contains(chat))),
            };
        }

        private void Read(DialogFilterBase[] filters)
        {
            _filters = filters;
            All = new List<ChatFolder>();
            Rules = new List<FolderRules>();
            foreach (var filter in filters)
            {
                var own = filter as DialogFilter;
                var shared = filter as DialogFilterChatlist;
                if (own != null)
                    Add(new FolderRules(own.Id, own.Title.Text, own.PinnedPeers, own.IncludePeers, own, _selfId));
                else if (shared != null)
                    Add(new FolderRules(shared.Id, shared.Title.Text, shared.PinnedPeers, shared.IncludePeers, null, _selfId));
                else if (filter is DialogFilterDefault)
                    All.Add(new ChatFolder(0, null));
            }
            if (All.TrueForAll(folder => folder.Id != 0))
                All.Insert(0, new ChatFolder(0, null));
        }

        private void Add(FolderRules rules)
        {
            Rules.Add(rules);
            All.Add(new ChatFolder(rules.Id, rules.Title));
        }
    }
}
