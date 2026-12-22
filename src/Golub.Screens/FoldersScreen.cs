using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.Client;

namespace Golub.Screens
{
    /// <summary>Вкладка с папкой чатов.</summary>
    public sealed class FolderTab : Observable
    {
        private string _title;

        internal FolderTab(int id)
        {
            Id = id;
        }

        /// <summary>Вкладка для архива: среди папок его нет.</summary>
        public static FolderTab Archive
        {
            get { return new FolderTab(ChatListScreen.Archive) { Title = Texts.Archive }; }
        }

        public int Id { get; }

        /// <summary>Название и, если есть непрочитанное, число таких чатов.</summary>
        public string Title
        {
            get { return _title; }
            internal set { Set(ref _title, value); }
        }
    }

    /// <summary>Папки чатов: вкладки над списком.</summary>
    public sealed class FoldersScreen : Screen
    {
        private readonly TelegramClient _client;
        private readonly TimeSpan _delay;
        private int _isCounting;
        private bool _isHidden;

        public FoldersScreen(TelegramClient client) : this(client, TimeSpan.FromSeconds(1))
        {
        }

        /// <param name="delay">Как часто пересчитывать непрочитанное: для этого нужно перебрать все чаты.</param>
        internal FoldersScreen(TelegramClient client, TimeSpan delay)
        {
            _client = client;
            _delay = delay;
            Tabs = new ObservableCollection<FolderTab>();
            _client.Events.FoldersChanged += OnFoldersChanged;
            _client.Events.ChatChanged += OnChatChanged;
            Refresh();
        }

        /// <summary>Если папок нет, вкладка одна — со всеми чатами.</summary>
        public ObservableCollection<FolderTab> Tabs { get; }

        /// <summary>Поверх открыт чат. Тогда непрочитанное не пересчитывается: в бурных группах это бывало бы каждую секунду.</summary>
        public bool IsHidden
        {
            get { return _isHidden; }
            set
            {
                if (_isHidden == value)
                    return;
                _isHidden = value;
                if (!value)
                    Refresh();
            }
        }

        protected override void OnClosed()
        {
            _client.Events.FoldersChanged -= OnFoldersChanged;
            _client.Events.ChatChanged -= OnChatChanged;
        }

        private void OnFoldersChanged()
        {
            OnUi(Refresh);
        }

        private async void OnChatChanged(PeerId chat)
        {
            if (Interlocked.Exchange(ref _isCounting, 1) == 1)
                return;
            await Task.Delay(_delay).ConfigureAwait(false);
            Interlocked.Exchange(ref _isCounting, 0);
            OnUi(() =>
            {
                if (!_isHidden)
                    Refresh();
            });
        }

        private void Refresh()
        {
            var folders = _client.GetFolders();
            foreach (var tab in Tabs.Where(tab => folders.All(folder => folder.Id != tab.Id)).ToList())
                Tabs.Remove(tab);
            for (var i = 0; i < folders.Count; i++)
            {
                var folder = folders[i];
                var tab = Tabs.FirstOrDefault(t => t.Id == folder.Id) ?? new FolderTab(folder.Id);
                tab.Title = TitleOf(folder, folders.Count == 1);
                var place = Tabs.IndexOf(tab);
                if (place < 0)
                    Tabs.Insert(i, tab);
                else if (place != i)
                    Tabs.Move(place, i);
            }
        }

        private string TitleOf(ChatFolder folder, bool isOnly)
        {
            if (isOnly)
                return Texts.Chats;
            var unread = _client.GetUnread(folder.Id).Chats.Count;
            return (folder.Title ?? Texts.AllChats) + (unread == 0 ? "" : " " + unread);
        }
    }
}
