using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.Client;
using Golub.MTProto;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>Строка списка чатов.</summary>
    public sealed class ChatRow : PeerRow
    {
        private string _preview;
        private string _time;
        private string _unread;

        internal ChatRow(PeerId id) : base(id)
        {
        }

        public string Preview
        {
            get { return _preview; }
            internal set { Set(ref _preview, value); }
        }

        /// <summary>Когда пришло последнее сообщение, а перед этим — значки «без звука» и «закреплён».</summary>
        public string Time
        {
            get { return _time; }
            internal set { Set(ref _time, value); }
        }

        /// <summary>Число непрочитанных или пустая строка.</summary>
        public string Unread
        {
            get { return _unread; }
            internal set { Set(ref _unread, value); }
        }
    }

    /// <summary>Список чатов.</summary>
    public sealed class ChatListScreen : Screen
    {
        private readonly TelegramClient _client;
        public const int All = 0;
        public const int Archive = 1;

        private readonly TimeSpan _delay;
        private readonly int _folder;
        private bool _isHidden;
        private int _isRefreshing;
        private string _note;
        private string _error;

        /// <param name="folder">Папка или <see cref="All"/>, <see cref="Archive"/>.</param>
        public ChatListScreen(TelegramClient client, int folder) : this(client, folder, TimeSpan.FromMilliseconds(200))
        {
        }

        /// <param name="delay">Сколько копить изменения: после долгого отсутствия их приходят сотни подряд.</param>
        internal ChatListScreen(TelegramClient client, int folder, TimeSpan delay)
        {
            _client = client;
            _folder = folder;
            _delay = delay;
            Rows = new ObservableCollection<ChatRow>();
            _client.Events.ChatChanged += OnChatChanged;
            _client.Events.PeerChanged += OnChatChanged;
            _client.Events.FoldersChanged += OnFoldersChanged;
            Refresh();
        }

        public ObservableCollection<ChatRow> Rows { get; }

        /// <summary>Список не на экране: открыта другая папка. Тогда он не тратит время на обновления.</summary>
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

        /// <summary>«Чатов пока нет»; null — список говорит сам за себя.</summary>
        public string Note
        {
            get { return _note; }
            private set { Set(ref _note, value); }
        }

        public string Error
        {
            get { return _error; }
            private set { Set(ref _error, value); }
        }

        /// <summary>Список прокрутили до конца.</summary>
        public async Task LoadMoreAsync()
        {
            try
            {
                var hasMore = await _client.LoadMoreChatsAsync(_folder, CancellationToken.None);
                Error = null;
                Refresh();
                Note = Rows.Count == 0 && !hasMore ? Texts.NoChats : null;
            }
            catch (RpcException e)
            {
                Error = Texts.Explain(e);
            }
            catch (OperationCanceledException)
            {
                // Вышли из аккаунта.
            }
        }

        /// <summary>Меню чата, которое открывается долгим нажатием.</summary>
        public IReadOnlyList<ChatAction> ActionsOf(ISettingsHost host, ChatRow row)
        {
            return ChatMenu.Of(_client, host, row.Id, _folder);
        }

        /// <summary>Выбрана строка меню.</summary>
        public async Task RunAsync(ChatAction action)
        {
            Error = null;
            try
            {
                await action.Run();
            }
            catch (OperationCanceledException)
            {
                // Вышли из аккаунта.
            }
            catch (Exception e)
            {
                Error = Texts.Explain(e);
            }
        }

        protected override void OnClosed()
        {
            _client.Events.ChatChanged -= OnChatChanged;
            _client.Events.PeerChanged -= OnChatChanged;
            _client.Events.FoldersChanged -= OnFoldersChanged;
        }

        // В папку могли добавить чаты, которых в загруженной части нет.
        private void OnFoldersChanged()
        {
            OnUi(async () =>
            {
                if (_isHidden || _folder <= Archive)
                    return;
                Refresh();
                await LoadMoreAsync();
            });
        }

        private async void OnChatChanged(PeerId chat)
        {
            if (Interlocked.Exchange(ref _isRefreshing, 1) == 1)
                return;
            await Task.Delay(_delay).ConfigureAwait(false);
            Interlocked.Exchange(ref _isRefreshing, 0);
            OnUi(() =>
            {
                if (!_isHidden)
                    Refresh();
            });
        }

        // Строки переставляются, а не создаются заново: список не мигает и не теряет место прокрутки.
        private void Refresh()
        {
            var chats = _client.GetChats(_folder);
            var known = Rows.ToDictionary(row => row.Id);
            var wanted = chats.ToDictionary(chat => chat.Id);
            foreach (var row in Rows.Where(row => !wanted.ContainsKey(row.Id)).ToList())
                Rows.Remove(row);
            for (var i = 0; i < chats.Count; i++)
            {
                ChatRow row;
                if (!known.TryGetValue(chats[i].Id, out row))
                {
                    row = new ChatRow(chats[i].Id);
                    Fill(row, chats[i]);
                    Rows.Insert(i, row);
                    continue;
                }
                Fill(row, chats[i]);
                if (Rows[i] != row)
                    Rows.Move(Rows.IndexOf(row), i);
            }
        }

        private void Fill(ChatRow row, ChatItem chat)
        {
            row.Show(_client);
            row.Preview = Texts.Preview(_client, chat);
            row.Time = (PeerRow.IsMuted(chat) ? "🔇 " : "") + (chat.IsPinned ? "📌 " : "") + Texts.Moment(chat.Date, DateTime.Now);
            row.Unread = chat.UnreadCount > 0 ? chat.UnreadCount.ToString() : chat.IsMarkedUnread ? "•" : "";
        }
    }
}
