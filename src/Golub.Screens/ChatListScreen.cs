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
    public sealed class ChatRow : Observable
    {
        private string _title;
        private string _preview;
        private string _time;
        private string _unread;

        internal ChatRow(PeerId id)
        {
            Id = id;
        }

        public PeerId Id { get; }

        public string Title
        {
            get { return _title; }
            internal set { Set(ref _title, value); }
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
    }

    /// <summary>Список чатов.</summary>
    public sealed class ChatListScreen : Screen
    {
        private readonly TelegramClient _client;
        private readonly TimeSpan _delay;
        private int _isRefreshing;
        private string _error;

        public ChatListScreen(TelegramClient client) : this(client, TimeSpan.FromMilliseconds(200))
        {
        }

        /// <param name="delay">Сколько копить изменения: после долгого отсутствия их приходят сотни подряд.</param>
        internal ChatListScreen(TelegramClient client, TimeSpan delay)
        {
            _client = client;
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
                await _client.LoadMoreChatsAsync(0, CancellationToken.None);
                Error = null;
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

        /// <summary>Выходит из аккаунта. Без связи ждёт её.</summary>
        public async Task LogOutAsync()
        {
            try
            {
                await _client.LogOutAsync();
            }
            catch (RpcException e)
            {
                Error = Texts.Explain(e);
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
            var chats = _client.GetChats();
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
            row.Title = Texts.Title(chat.Title);
            row.Preview = Preview(chat);
            row.Time = Texts.Moment(chat.Date, DateTime.Now);
            row.Unread = chat.UnreadCount > 0 ? chat.UnreadCount.ToString() : chat.IsMarkedUnread ? "•" : "";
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
