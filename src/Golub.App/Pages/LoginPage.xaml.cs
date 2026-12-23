using System.ComponentModel;
using Golub.Screens;
using Windows.Phone.UI.Input;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

namespace Golub.App
{
    /// <summary>Вход в аккаунт. Все решения принимает <see cref="LoginScreen"/>, здесь только показ.</summary>
    public sealed partial class LoginPage : Page
    {
        private LoginScreen _screen;
        private StatusLine _status;

        public LoginPage()
        {
            InitializeComponent();
            AppText.Text = Texts.AppName.ToUpper();
            NextButton.Content = Texts.Next;
            SpeedButton.Content = Texts.PhoneSpeed;
            UnofficialText.Text = Texts.UsesTelegramApi;
            NavigationCacheMode = NavigationCacheMode.Required; // введённое не пропадёт, если заглянуть на другой экран
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            if (_screen == null)
            {
                _screen = new LoginScreen(App.Client);
                _screen.PropertyChanged += OnScreenChanged;
                _screen.StepChanged += OnStepChanged;
                _screen.LoggedIn += OnLoggedIn;
                Refresh();
                OnStepChanged();
            }
            _status = new StatusLine(App.Client);
            ProxyButton.Content = Texts.ProxyTitle + ": " + (App.Client.Proxies.Active?.ToString() ?? Texts.ProxyOff);
            HardwareButtons.BackPressed += OnBackPressed;
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            HardwareButtons.BackPressed -= OnBackPressed;
            _status.Dispose();
        }

        private void OnLoggedIn()
        {
            NavigationCacheMode = NavigationCacheMode.Disabled;
            _screen.Dispose();
            App.ShowStart();
        }

        private void OnScreenChanged(object sender, PropertyChangedEventArgs e)
        {
            Refresh();
        }

        private void Refresh()
        {
            TitleText.Text = _screen.Title;
            ExplanationText.Text = _screen.Explanation;
            ErrorText.Text = _screen.Error ?? "";
            ErrorText.Visibility = VisibleIf(_screen.Error != null);
            AlternativeButton.Content = _screen.Alternative;
            AlternativeButton.Visibility = VisibleIf(_screen.Alternative != null);
            Progress.Visibility = VisibleIf(_screen.IsBusy);
            NextButton.IsEnabled = !_screen.IsBusy;
            NextButton.Visibility = VisibleIf(_screen.Input != LoginInput.None);
            AnswerBox.Visibility = VisibleIf(_screen.Input != LoginInput.None && _screen.Input != LoginInput.Password);
            SecretBox.Visibility = VisibleIf(_screen.Input == LoginInput.Password);
            QrBorder.Visibility = VisibleIf(_screen.QrLink != null);
            if (_screen.QrLink != null)
                QrImage.Source = QrPicture.Draw(_screen.QrLink, (int)QrImage.Width);
        }

        private void OnStepChanged()
        {
            AnswerBox.InputScope = new InputScope { Names = { new InputScopeName(KeyboardFor(_screen.Input)) } };
            AnswerBox.Text = _screen.InitialAnswer;
            AnswerBox.SelectionStart = AnswerBox.Text.Length;
            SecretBox.Password = "";
            // Клавиатура открывается сама, кроме первого экрана: на нём сначала нужно дать себя прочитать.
            if (_screen.Input == LoginInput.Password)
                SecretBox.Focus(FocusState.Programmatic);
            else if (_screen.Input != LoginInput.Phone && _screen.Input != LoginInput.None)
                AnswerBox.Focus(FocusState.Programmatic);
        }

        private static InputScopeNameValue KeyboardFor(LoginInput input)
        {
            switch (input)
            {
                case LoginInput.Phone:
                    return InputScopeNameValue.TelephoneNumber;
                case LoginInput.Digits:
                    return InputScopeNameValue.Number;
                case LoginInput.Email:
                    return InputScopeNameValue.EmailSmtpAddress;
                default:
                    return InputScopeNameValue.Default;
            }
        }

        private async void OnAnswerChanged(object sender, TextChangedEventArgs e)
        {
            await _screen.TypedAsync(AnswerBox.Text);
        }

        private void OnKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Enter)
                return;
            e.Handled = true;
            Submit();
        }

        private void OnNext(object sender, RoutedEventArgs e)
        {
            Submit();
        }

        private async void Submit()
        {
            await _screen.SubmitAsync(_screen.Input == LoginInput.Password ? SecretBox.Password : AnswerBox.Text);
        }

        private async void OnAlternative(object sender, RoutedEventArgs e)
        {
            await _screen.TakeAlternativeAsync();
        }

        private void OnProxy(object sender, RoutedEventArgs e)
        {
            SettingsHost.Current.OpenAlone(new ProxySettings(App.Client, SettingsHost.Current));
        }

        private void OnSpeed(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(SpeedPage));
        }

        private void OnBackPressed(object sender, BackPressedEventArgs e)
        {
            if (!e.Handled)
                e.Handled = _screen.GoBack();
        }

        private static Visibility VisibleIf(bool condition)
        {
            return condition ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
