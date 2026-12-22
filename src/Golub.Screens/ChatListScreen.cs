using System;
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
        private bool _isMuted;
        private bool _isPinned;

        internal ChatRow(PeerId id) : base(id)
        {
        }

        public string Preview
        {
            get { return _preview; }
            internal set { Set(ref _preview, value); }
        }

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

        public bool IsMuted
        {
            get { return _isMuted; }
            internal set { Set(ref _isMuted, value); }
        }

        public bool IsPinned
        {
            get { return _isPinned; }
            internal set { Set(ref _isPinned, value); }
        }
    }

    /// <summary>Список чатов.</summary>
    public sealed class ChatListScreen : Screen
    {
        private readonly TelegramClient _client;
        private readonly TimeSpan _delay;
        private readonly int _folder;
        private int _isRefreshing;
        private string _note;
        private string _error;

        public ChatListScreen(TelegramClient client, bool isArchive) : this(client, isArchive, TimeSpan.FromMilliseconds(200))
        {
        }

        /// <param name="delay">Сколько копить изменения: после долгого отсутствия их приходят сотни подряд.</param>
        internal ChatListScreen(TelegramClient client, bool isArchive, TimeSpan delay)
        {
            _client = client;
            _folder = isArchive ? 1 : 0;
            _delay = delay;
            Rows = new ObservableCollection<ChatRow>();
            _client.Events.ChatChanged += OnChatChanged;
            _client.Events.PeerChanged += OnChatChanged;
            _client.Events.LoggedOut += OnLoggedOut;
            Refresh();
        }

        /// <summary>Входа больше нет: нужно показать экран входа.</summary>
        public event Action LoggedOut;

        public ObservableCollection<ChatRow> Rows { get; }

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

        protected override void OnClosed()
        {
            _client.Events.ChatChanged -= OnChatChanged;
            _client.Events.PeerChanged -= OnChatChanged;
            _client.Events.LoggedOut -= OnLoggedOut;
        }

        private void OnLoggedOut(string reason)
        {
            OnUi(() => LoggedOut?.Invoke());
        }

        private async void OnChatChanged(PeerId chat)
        {
            if (Interlocked.Exchange(ref _isRefreshing, 1) == 1)
                return;
            await Task.Delay(_delay).ConfigureAwait(false);
            Interlocked.Exchange(ref _isRefreshing, 0);
            OnUi(Refresh);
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
            row.Preview = Preview(chat);
            row.Time = Texts.Moment(chat.Date, DateTime.Now);
            row.Unread = chat.UnreadCount > 0 ? chat.UnreadCount.ToString() : chat.IsMarkedUnread ? "•" : "";
            row.IsPinned = chat.IsPinned;
            row.IsMuted = chat.MuteUntil > (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private string Preview(ChatItem chat)
        {
            var message = chat.LastMessage;
            if (message == null)
                return "";
            var text = Texts.Describe(_client, message);
            if (message.IsOutgoing())
                return Texts.You + ": " + text;
            // В личном чате и так ясно, кто пишет, а в канале пишет сам канал.
            var author = message.Author(_client.Self.Id);
            return chat.Id.IsUser || author == chat.Id ? text : Texts.Title(_client.GetTitle(author)) + ": " + text;
        }
    }
}
