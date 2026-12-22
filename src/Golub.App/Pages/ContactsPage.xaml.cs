using System.ComponentModel;
using Golub.Screens;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Golub.App
{
    /// <summary>Контакты: нажатие открывает переписку.</summary>
    public sealed partial class ContactsPage : Page
    {
        private ContactsScreen _screen;

        public ContactsPage()
        {
            InitializeComponent();
            TitleText.Text = Texts.Contacts;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            _screen = new ContactsScreen(App.Client);
            _screen.PropertyChanged += OnScreenChanged;
            List.ItemsSource = _screen.Rows;
            Refresh();
            await _screen.LoadAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _screen.Dispose();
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

        private void OnPersonClicked(object sender, ItemClickEventArgs e)
        {
            Frame.Navigate(typeof(ChatPage), new ChatAddress(((PeerRow)e.ClickedItem).Id));
        }
    }
}
