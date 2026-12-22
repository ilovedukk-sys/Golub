using System.ComponentModel;
using System.Threading.Tasks;
using Golub.Screens;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Golub.App
{
    /// <summary>Сообщение, которое нужно переслать: список чатов открывается, чтобы выбрать, кому.</summary>
    internal sealed class ForwardRequest
    {
        private readonly ChatScreen _from;
        private readonly MessageRow _row;

        public ForwardRequest(ChatScreen from, MessageRow row)
        {
            _from = from;
            _row = row;
        }

        public Task<bool> SendAsync(Client.PeerId to)
        {
            return _from.ForwardAsync(_row, to);
        }
    }

    /// <summary>Список чатов. Он же показывает архив и помогает выбрать, кому переслать сообщение.</summary>
    public sealed partial class ChatsPage : Page
    {
        /// <summary>Параметр перехода: открыть архив.</summary>
        internal const string Archive = "archive";

        // За сколько строк до конца загружать следующую часть списка.
        private const int LoadAhead = 10;

        private ChatListScreen _screen;
        private StatusLine _status;
        private ForwardRequest _forward;
        private object _parameter;
        private bool _isLoading;

        public ChatsPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled; // при возвращении из чата список остаётся на том же месте
            SearchButton.Label = Texts.Search;
            ContactsButton.Label = Texts.Contacts;
            ArchiveButton.Label = Texts.Archive;
            SettingsButton.Label = Texts.Settings;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            _status = new StatusLine(App.Client);
            if (e.NavigationMode == NavigationMode.Back && _screen != null && Equals(_parameter, e.Parameter))
                return;
            _screen?.Dispose();
            _parameter = e.Parameter;
            _isLoading = false;
            var isArchive = e.Parameter as string == Archive;
            _forward = e.Parameter as ForwardRequest;
            TitleText.Text = _forward != null ? Texts.ForwardTo : isArchive ? Texts.Archive : Texts.Chats;
            Commands.Visibility = isArchive || _forward != null ? Visibility.Collapsed : Visibility.Visible;
            _screen = new ChatListScreen(App.Client, isArchive);
            _screen.PropertyChanged += OnScreenChanged;
            List.ItemsSource = _screen.Rows;
            Refresh();
            if (_screen.Rows.Count == 0)
                await LoadMoreAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _status.Dispose();
            if (e.NavigationMode != NavigationMode.Back)
                return;
            _screen.Dispose();
            _screen = null;
        }

        private void OnScreenChanged(object sender, PropertyChangedEventArgs e)
        {
            if (sender == _screen) // последние изменения приходят и после закрытия
                Refresh();
        }

        private void Refresh()
        {
            NoteText.Text = _screen.Error ?? _screen.Note ?? "";
            NoteText.Visibility = NoteText.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void OnRowShown(ListViewBase sender, ContainerContentChangingEventArgs e)
        {
            if (_screen != null && !e.InRecycleQueue && e.ItemIndex >= _screen.Rows.Count - LoadAhead)
                await LoadMoreAsync();
        }

        private async Task LoadMoreAsync()
        {
            if (_isLoading)
                return;
            _isLoading = true;
            var screen = _screen;
            var count = screen.Rows.Count;
            await screen.LoadMoreAsync();
            // Если ничего не добавилось, список кончился, и спрашивать снова незачем.
            _isLoading = screen == _screen && screen.Error == null && screen.Rows.Count == count;
        }

        private async void OnChatClicked(object sender, ItemClickEventArgs e)
        {
            var chat = ((ChatRow)e.ClickedItem).Id;
            if (_forward == null)
            {
                Frame.Navigate(typeof(ChatPage), new ChatAddress(chat));
                return;
            }
            var forward = _forward;
            _forward = null; // второе нажатие не должно переслать дважды
            Frame.GoBack();
            await forward.SendAsync(chat);
        }

        private void OnSearch(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(SearchPage));
        }

        private void OnContacts(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(ContactsPage));
        }

        private void OnArchive(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(ChatsPage), Archive);
        }

        private void OnSettings(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(SettingsPage));
        }
    }
}
