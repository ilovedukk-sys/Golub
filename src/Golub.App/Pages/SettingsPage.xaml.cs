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
            CheckSwitch.Header = Texts.CheckSwitch;
            CheckSwitch.OnContent = Texts.On;
            CheckSwitch.OffContent = Texts.Off;
            CheckSwitch.IsOn = BackgroundCheck.IsEnabled;
            SpeedButton.Content = Texts.PhoneSpeed;
            LogOutButton.Content = Texts.LogOut;
            var version = Package.Current.Id.Version;
            AboutText.Text = Texts.AppName + " " + version.Major + "." + version.Minor + "." + version.Revision + "\n" + Texts.Unofficial;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            _screen = new SettingsScreen(App.Client);
            _screen.PropertyChanged += OnScreenChanged;
            NameText.Text = _screen.Name;
            PhoneText.Text = _screen.Phone + (_screen.Username == null ? "" : "\n" + _screen.Username);
            Refresh();
            ShowCheck(true);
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

        private async void OnCheckToggled(object sender, RoutedEventArgs e)
        {
            if (CheckSwitch.IsOn == BackgroundCheck.IsEnabled)
                return; // так выглядит и первая установка переключателя
            BackgroundCheck.IsEnabled = CheckSwitch.IsOn;
            ShowCheck(await BackgroundCheck.UpdateAsync());
        }

        private void ShowCheck(bool isAllowed)
        {
            var report = CheckReport.Read();
            CheckText.Text = !isAllowed ? Texts.CheckDenied
                : BackgroundCheck.IsEnabled ? Texts.CheckNote + "\n" + Texts.LastCheck(report.Time, report.Error, DateTime.Now) : Texts.CheckNote;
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
