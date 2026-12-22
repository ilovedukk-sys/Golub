using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using Golub.Client;

namespace Golub.Screens
{
    /// <summary>Контакты по алфавиту.</summary>
    public sealed class ContactsScreen : Screen
    {
        private readonly TelegramClient _client;
        private readonly CancellationTokenSource _closing = new CancellationTokenSource();
        private bool _isLoading;
        private string _note;

        public ContactsScreen(TelegramClient client)
        {
            _client = client;
            Rows = new ObservableCollection<PeerRow>();
        }

        public ObservableCollection<PeerRow> Rows { get; }

        public bool IsLoading
        {
            get { return _isLoading; }
            private set { Set(ref _isLoading, value); }
        }

        /// <summary>Ошибка или «контактов нет»; null — список говорит сам за себя.</summary>
        public string Note
        {
            get { return _note; }
            private set { Set(ref _note, value); }
        }

        public async Task LoadAsync()
        {
            IsLoading = true;
            try
            {
                var contacts = await _client.GetContactsAsync(_closing.Token);
                Rows.Clear();
                foreach (var id in contacts)
                    Rows.Add(PeerRow.Of(_client, id));
                Note = Rows.Count == 0 ? Texts.NoContacts : null;
            }
            catch (OperationCanceledException)
            {
                // Экран закрыли.
            }
            catch (Exception e)
            {
                Note = Texts.Explain(e);
            }
            finally
            {
                IsLoading = false;
            }
        }

        protected override void OnClosed()
        {
            _closing.Cancel();
        }
    }
}
