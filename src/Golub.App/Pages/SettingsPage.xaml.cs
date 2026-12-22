using System;
using System.ComponentModel;
using Golub.Screens;
using Windows.ApplicationModel;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Golub.App
{
    /// <summary>Настройки и выход из аккаунта.</summary>
    public sealed partial class SettingsPage : Page
    {
        private SettingsScreen _screen;

        public SettingsPage()
        {
            InitializeComponent();
            TitleText.Text = Texts.Settings;
            FilesTitleText.Text = Texts.DownloadedFiles;
            ClearButton.Content = Texts.Clear;
            SpeedButton.Content = Texts.PhoneSpeed;
            LogOutButton.Content = Texts.LogOut;
            var version = Package.Current.Id.Version;
            AboutText.Text = Texts.AppName + " " + version.Major + "." + version.Minor + "." + version.Revision + "\n" + Texts.Unofficial;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            _screen = new SettingsScreen(App.Client);
            _screen.PropertyChanged += OnScreenChanged;
            _screen.LoggedOut += App.ShowStart;
            NameText.Text = _screen.Name;
            PhoneText.Text = _screen.Phone + (_screen.Username == null ? "" : "\n" + _screen.Username);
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
            FilesText.Text = _screen.FilesSize;
            ErrorText.Text = _screen.Error ?? "";
            Progress.Visibility = _screen.IsBusy ? Visibility.Visible : Visibility.Collapsed;
            ClearButton.IsEnabled = LogOutButton.IsEnabled = !_screen.IsBusy;
        }

        private async void OnClear(object sender, RoutedEventArgs e)
        {
            await _screen.ClearFilesAsync();
        }

        private void OnSpeed(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(SpeedPage));
        }

        private async void OnLogOut(object sender, RoutedEventArgs e)
        {
            var leave = new UICommand(Texts.LogOut);
            var question = new MessageDialog(Texts.LogOutExplanation, Texts.LogOutTitle);
            question.Commands.Add(leave);
            question.Commands.Add(new UICommand(Texts.Cancel));
            if (await question.ShowAsync() == leave)
                await _screen.LogOutAsync();
        }
    }
}
