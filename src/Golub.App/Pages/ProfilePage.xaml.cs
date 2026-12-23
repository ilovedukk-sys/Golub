using System.ComponentModel;
using Golub.Client;
using Golub.Screens;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

namespace Golub.App
{
    /// <summary>Сведения о человеке, группе или канале.</summary>
    public sealed partial class ProfilePage : Page
    {
        private ProfileScreen _screen;

        public ProfilePage()
        {
            InitializeComponent();
            WriteButton.Label = Texts.WriteAction;
            CallButton.Label = Texts.CallAction;
            NotifySwitch.Header = Texts.Notifications;
            NotifySwitch.OnContent = Texts.On;
            NotifySwitch.OffContent = Texts.Off;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            _screen = new ProfileScreen(App.Client, (PeerId)e.Parameter);
            _screen.PropertyChanged += OnScreenChanged;
            Photo.Peer = _screen.Header;
            SetText(PhoneText, _screen.Phone);
            SetText(UsernameText, _screen.Username);
            Refresh();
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
            TitleText.Text = _screen.Header.Title;
            SetText(StatusText, _screen.Status);
            SetText(AboutText, _screen.About);
            SetText(ErrorText, _screen.Error);
            NotifySwitch.IsOn = !_screen.IsMuted;
            CallButton.Visibility = _screen.CanCall ? Visibility.Visible : Visibility.Collapsed;
            BlockButton.Visibility = _screen.CanBlock ? Visibility.Visible : Visibility.Collapsed;
            BlockButton.Content = _screen.IsBlocked ? Texts.Unblock : Texts.Block;
        }

        private async void OnNotifyToggled(object sender, RoutedEventArgs e)
        {
            if (_screen == null)
                return;
            await _screen.SetMutedAsync(!NotifySwitch.IsOn);
            Refresh(); // если сервер отказал, переключатель вернётся на место
        }

        private async void OnBlock(object sender, RoutedEventArgs e)
        {
            var isBlocked = _screen.IsBlocked;
            if (await SettingsHost.Current.ConfirmAsync(_screen.Header.Title, isBlocked ? Texts.UnblockQuestion : Texts.BlockQuestion, isBlocked ? Texts.Unblock : Texts.Block))
                await _screen.SetBlockedAsync(!isBlocked);
        }

        private void OnPhotoTapped(object sender, TappedRoutedEventArgs e)
        {
            if (_screen.Photo != null)
                Frame.Navigate(typeof(PhotoPage), _screen.Photo);
        }

        private void OnCall(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(CallPage), new CallAddress(_screen.Id));
        }

        private void OnWrite(object sender, RoutedEventArgs e)
        {
            // Из переписки сюда и пришли — просто возвращаемся. Иначе открываем новую.
            var stack = Frame.BackStack;
            var previous = stack.Count == 0 ? null : stack[stack.Count - 1].Parameter as ChatAddress;
            if (previous?.Chat == _screen.Id)
                Frame.GoBack();
            else
                Frame.Navigate(typeof(ChatPage), new ChatAddress(_screen.Id));
        }

        private static void SetText(TextBlock block, string text)
        {
            block.Text = text ?? "";
            block.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
