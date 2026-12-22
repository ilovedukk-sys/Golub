using System;
using System.ComponentModel;
using Golub.Screens;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Golub.App
{
    /// <summary>Список чатов. Пока только показывает: переписка появится на этапе 6.</summary>
    public sealed partial class ChatsPage : Page
    {
        // За сколько строк до конца загружать следующую часть списка.
        private const int LoadAhead = 10;

        private ChatListScreen _screen;
        private StatusLine _status;
        private bool _isLoading;

        public ChatsPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            _screen = new ChatListScreen(App.Client);
            _screen.PropertyChanged += OnScreenChanged;
            _screen.LoggedOut += App.ShowStart;
            _status = new StatusLine(App.Client);
            List.ItemsSource = _screen.Rows;
            ErrorText.Visibility = Visibility.Collapsed;
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _screen.Dispose();
            _status.Dispose();
        }

        private void OnScreenChanged(object sender, PropertyChangedEventArgs e)
        {
            ErrorText.Text = _screen.Error ?? "";
            ErrorText.Visibility = _screen.Error == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void OnRowShown(ListViewBase sender, ContainerContentChangingEventArgs e)
        {
            if (_isLoading || e.InRecycleQueue || e.ItemIndex < _screen.Rows.Count - LoadAhead)
                return;
            _isLoading = true;
            var count = _screen.Rows.Count;
            await _screen.LoadMoreAsync();
            // Если ничего не добавилось, список кончился, и спрашивать снова незачем.
            _isLoading = _screen.Error == null && _screen.Rows.Count == count;
        }

        private void OnSpeed(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(SpeedPage));
        }

        private async void OnLogOut(object sender, RoutedEventArgs e)
        {
            var leave = new UICommand("выйти");
            var question = new MessageDialog("Переписка и файлы сотрутся с телефона, но останутся в Telegram.", "Выйти из аккаунта?");
            question.Commands.Add(leave);
            question.Commands.Add(new UICommand("отмена"));
            if (await question.ShowAsync() == leave)
                await _screen.LogOutAsync();
        }
    }
}
