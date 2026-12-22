using System.ComponentModel;
using Golub.Client;
using Golub.Screens;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

namespace Golub.App
{
    /// <summary>Поиск людей, чатов и сообщений; из переписки — только по ней.</summary>
    public sealed partial class SearchPage : Page
    {
        private const int LoadAhead = 5;

        private SearchScreen _screen;

        public SearchPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Required; // найденное не пропадёт, если открыть одно из сообщений
            Query.PlaceholderText = Texts.SearchHint;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            if (e.NavigationMode == NavigationMode.Back && _screen != null)
                return;
            _screen?.Dispose();
            _screen = new SearchScreen(App.Client, e.Parameter is PeerId ? (PeerId)e.Parameter : default(PeerId));
            _screen.PropertyChanged += OnScreenChanged;
            Peers.ItemsSource = _screen.Peers;
            Messages.ItemsSource = _screen.Messages;
            Query.Text = "";
            Refresh();
            Loaded += OnLoaded;
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            if (e.NavigationMode != NavigationMode.Back)
                return;
            _screen.Dispose();
            NavigationCacheMode = NavigationCacheMode.Disabled;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnLoaded;
            Query.Focus(FocusState.Programmatic);
        }

        private void OnScreenChanged(object sender, PropertyChangedEventArgs e)
        {
            Refresh();
        }

        private void Refresh()
        {
            Progress.Visibility = _screen.IsLoading ? Visibility.Visible : Visibility.Collapsed;
            NoteText.Text = _screen.Note ?? "";
            NoteText.Visibility = _screen.Note == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void OnQueryChanged(object sender, TextChangedEventArgs e)
        {
            await _screen.TypedAsync(Query.Text);
        }

        private async void OnRowShown(ListViewBase sender, ContainerContentChangingEventArgs e)
        {
            if (!e.InRecycleQueue && e.ItemIndex >= _screen.Messages.Count - LoadAhead)
                await _screen.LoadMoreAsync();
        }

        private void OnPeerTapped(object sender, TappedRoutedEventArgs e)
        {
            Frame.Navigate(typeof(ChatPage), new ChatAddress(((PeerRow)((FrameworkElement)sender).DataContext).Id));
        }

        private void OnMessageClicked(object sender, ItemClickEventArgs e)
        {
            var found = (FoundRow)e.ClickedItem;
            Frame.Navigate(typeof(ChatPage), new ChatAddress(found.Id, found.MessageId));
        }
    }
}
