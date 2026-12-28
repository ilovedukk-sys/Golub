using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using Golub.Client;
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

        public Task<bool> SendAsync(PeerId to)
        {
            return _from.ForwardAsync(_row, to);
        }
    }

    /// <summary>Чаты по папкам. Эта же страница показывает архив и помогает выбрать, кому переслать сообщение.</summary>
    public sealed partial class ChatsPage : Page
    {
        /// <summary>Параметр перехода: открыть архив.</summary>
        internal const string Archive = "archive";

        private FoldersScreen _screen;
        private StatusLine _status;
        private ForwardRequest _forward;
        private object _parameter;
        private bool _isRebuilding;

        public ChatsPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled; // при возвращении из чата список остаётся на том же месте
            SearchButton.Label = Texts.Search;
            ContactsButton.Label = Texts.Contacts;
            ArchiveButton.Label = Texts.Archive;
            SettingsButton.Label = Texts.Settings;
        }

        private ChatList Current
        {
            get { return (Folders.SelectedItem as PivotItem)?.Content as ChatList; }
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            _status = new StatusLine(App.Client);
            if (e.NavigationMode == NavigationMode.Back && Folders.Items.Count > 0 && Equals(_parameter, e.Parameter))
            {
                if (_screen != null)
                    _screen.IsHidden = false;
                Current?.Show();
                return;
            }
            Close();
            _parameter = e.Parameter;
            _forward = e.Parameter as ForwardRequest;
            var isArchive = e.Parameter as string == Archive;
            TitleText.Text = _forward == null ? "" : Texts.ForwardTo;
            TitleText.Visibility = _forward == null ? Visibility.Collapsed : Visibility.Visible;
            Commands.Visibility = isArchive || _forward != null ? Visibility.Collapsed : Visibility.Visible;
            if (isArchive)
            {
                Folders.Items.Add(NewItem(FolderTab.Archive));
                Current?.Show();
                return;
            }
            _screen = new FoldersScreen(App.Client);
            _screen.Tabs.CollectionChanged += OnTabsChanged;
            Rebuild();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _status.Dispose();
            if (e.NavigationMode == NavigationMode.Back)
            {
                Close();
                return;
            }
            // Пока открыт чат, список не тратит время на обновления.
            Current?.Hide();
            if (_screen != null)
                _screen.IsHidden = true;
        }

        private void Close()
        {
            _screen?.Dispose();
            _screen = null;
            foreach (PivotItem item in Folders.Items)
                ((ChatList)item.Content).Close();
            _isRebuilding = true;
            Folders.Items.Clear();
            _isRebuilding = false;
        }

        private void OnTabsChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            Rebuild();
        }

        // Папки меняются редко, поэтому вкладки проще расставить заново. Открытые списки при этом остаются.
        private void Rebuild()
        {
            if (_screen == null)
                return;
            var known = Folders.Items.Cast<PivotItem>().ToDictionary(item => ((FolderTab)item.Header).Id);
            var selected = Folders.SelectedItem;
            var wanted = _screen.Tabs.Select(tab => known.ContainsKey(tab.Id) ? known[tab.Id] : NewItem(tab)).ToList();
            _isRebuilding = true;
            foreach (var item in known.Values.Where(item => !wanted.Contains(item)))
                ((ChatList)item.Content).Close();
            Folders.Items.Clear();
            foreach (var item in wanted)
                Folders.Items.Add(item);
            var current = wanted.Contains(selected) ? selected : wanted.First(item => ((FolderTab)item.Header).Id == ChatListScreen.All);
            if (Folders.SelectedItem != current)
                Folders.SelectedItem = current;
            _isRebuilding = false;
            Current?.Show();
        }

        private PivotItem NewItem(FolderTab tab)
        {
            var list = new ChatList(tab.Id) { HasMenu = _forward == null };
            list.ChatChosen += OnChatChosen;
            return new PivotItem { Header = tab, Content = list, Margin = new Thickness(0) };
        }

        private void OnFolderChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isRebuilding)
                return;
            foreach (PivotItem item in e.RemovedItems)
                ((ChatList)item.Content).Hide();
            Current?.Show();
        }

        private async void OnChatChosen(PeerId chat)
        {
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
