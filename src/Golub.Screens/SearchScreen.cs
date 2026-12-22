using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.Client;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>Найденное сообщение.</summary>
    public sealed class FoundRow : PeerRow
    {
        internal FoundRow(PeerId chat, int messageId) : base(chat)
        {
            MessageId = messageId;
        }

        public int MessageId { get; }
        public string Text { get; internal set; }
        public string Time { get; internal set; }
    }

    /// <summary>Поиск людей, чатов и сообщений. Внутри одного чата — только сообщений.</summary>
    public sealed class SearchScreen : Screen
    {
        private const int MinLength = 2;

        private readonly TelegramClient _client;
        private readonly PeerId _chat;
        private readonly TimeSpan _delay;
        private CancellationTokenSource _search = new CancellationTokenSource();
        private FoundMessages _page;
        private string _query = "";
        private string _note;
        private bool _isLoading;

        /// <param name="chat">Где искать; пустой — везде.</param>
        public SearchScreen(TelegramClient client, PeerId chat) : this(client, chat, TimeSpan.FromMilliseconds(400))
        {
        }

        /// <param name="delay">Сколько ждать, пока человек допечатает.</param>
        internal SearchScreen(TelegramClient client, PeerId chat, TimeSpan delay)
        {
            _client = client;
            _chat = chat;
            _delay = delay;
            Peers = new ObservableCollection<PeerRow>();
            Messages = new ObservableCollection<FoundRow>();
        }

        /// <summary>Люди, группы и каналы: сначала знакомые.</summary>
        public ObservableCollection<PeerRow> Peers { get; }

        /// <summary>Сообщения от новых к старым.</summary>
        public ObservableCollection<FoundRow> Messages { get; }

        public bool IsLoading
        {
            get { return _isLoading; }
            private set { Set(ref _isLoading, value); }
        }

        /// <summary>Ошибка или «ничего не найдено».</summary>
        public string Note
        {
            get { return _note; }
            private set { Set(ref _note, value); }
        }

        /// <summary>Пользователь изменил запрос.</summary>
        public async Task TypedAsync(string query)
        {
            query = query.Trim();
            if (query == _query)
                return;
            _query = query;
            _search.Cancel();
            _search = new CancellationTokenSource();
            var stop = _search.Token;
            _page = null;
            Note = null;
            if (query.Length < MinLength)
            {
                Peers.Clear();
                Messages.Clear();
                IsLoading = false;
                return;
            }
            IsLoading = true;
            try
            {
                await Task.Delay(_delay, stop);
                var peers = _chat.IsEmpty ? _client.FindPeersAsync(query, stop) : null;
                var messages = _client.FindMessagesAsync(_chat, query, null, stop);
                var found = peers == null ? null : await peers;
                _page = await messages;
                stop.ThrowIfCancellationRequested();
                // Прошлые находки остаются на экране, пока не придут новые: так он не мигает на каждую букву.
                Peers.Clear();
                if (found != null)
                    foreach (var id in found.Known.Concat(found.Others))
                        Peers.Add(PeerRow.Of(_client, id));
                Messages.Clear();
                Add(_page);
                Note = Peers.Count + Messages.Count == 0 ? Texts.NothingFound : null;
                IsLoading = false;
            }
            catch (Exception e)
            {
                Fail(e, stop);
            }
        }

        /// <summary>Список сообщений прокрутили до конца.</summary>
        public async Task LoadMoreAsync()
        {
            if (IsLoading || _page == null || !_page.HasMore)
                return;
            var stop = _search.Token;
            IsLoading = true;
            try
            {
                var page = await _client.FindMessagesAsync(_chat, _query, _page, stop);
                stop.ThrowIfCancellationRequested();
                _page = page;
                Add(page);
                IsLoading = false;
            }
            catch (Exception e)
            {
                Fail(e, stop);
            }
        }

        protected override void OnClosed()
        {
            _search.Cancel();
        }

        private void Fail(Exception e, CancellationToken stop)
        {
            if (stop.IsCancellationRequested)
                return; // уже ищется другое, и состояние экрана относится к нему
            IsLoading = false;
            Note = Texts.Explain(e);
        }

        private void Add(FoundMessages page)
        {
            foreach (var message in page.Messages)
            {
                var chat = PeerId.Of(message);
                var row = new FoundRow(chat, message.Id()) { Text = Texts.Describe(_client, message), Time = Texts.Moment(message.Date(), DateTime.Now) };
                row.Show(_client);
                Messages.Add(row);
            }
        }
    }
}
