using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Strizh.Google;
using Strizh.Media;
using Strizh.YouTube;
using Windows.Graphics.Display;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

namespace Strizh.App
{
    /// <summary>Лента, поиск и подписки. Пробная версия: здесь проверяется, что всё это вообще работает на телефоне.</summary>
    public sealed partial class MainPage : Page
    {
        private const int SearchTab = 1;
        private const int AccountTab = 2;

        private CancellationTokenSource _signIn;
        private bool _isStarted;

        public MainPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Required; // вернувшись из видео, список не должен прыгать наверх
            Tabs.SelectionChanged += OnTabChanged;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            DisplayInformation.AutoRotationPreferences = DisplayOrientations.Portrait;
            await Services.SaveAsync();
            // Пока лента пустая, каждый просмотр может её наполнить.
            if (!_isStarted || HomeList.Items.Count == 0)
                await LoadHomeAsync();
            _isStarted = true;
        }

        private void OnVideoClicked(object sender, ItemClickEventArgs e)
        {
            Frame.Navigate(typeof(PlayerPage), ((VideoItem)e.ClickedItem).Id);
        }

        private async void OnRefresh(object sender, RoutedEventArgs e)
        {
            if (Tabs.SelectedIndex == SearchTab)
                await SearchAsync();
            else if (Tabs.SelectedIndex == AccountTab)
                await ShowAccountAsync();
            else
                await LoadHomeAsync();
        }

        private async void OnTabChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Tabs.SelectedIndex == AccountTab && _signIn == null && ChannelList.Items.Count == 0)
                await ShowAccountAsync();
        }

        #region Лента и поиск

        private async Task LoadHomeAsync()
        {
            await LoadAsync(HomeList, HomeNote, HomeProgress, next => Services.YouTube.GetHomeAsync(next, CancellationToken.None),
                "Лента пока пустая. Найдите что-нибудь через поиск и посмотрите хотя бы минуту: после двух-трёх видео YouTube начнёт её подбирать.");
        }

        private async void OnQueryKey(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Enter)
                return;
            e.Handled = true;
            Focus(FocusState.Programmatic); // убирает клавиатуру
            await SearchAsync();
        }

        private async Task SearchAsync()
        {
            var query = Query.Text.Trim();
            if (query.Length > 0)
                await LoadAsync(SearchList, SearchNote, SearchProgress, next => Services.YouTube.SearchAsync(query, next, CancellationToken.None), "Ничего не нашлось.");
        }

        private static async Task LoadAsync(ListView list, TextBlock note, ProgressBar progress, Func<string, Task<Feed>> load, string empty)
        {
            if (progress.Visibility == Visibility.Visible)
                return; // уже загружается
            progress.Visibility = Visibility.Visible;
            note.Text = "";
            try
            {
                var feed = await load(null);
                list.ItemsSource = new VideoList(feed, load);
                note.Text = feed.Items.Count == 0 ? empty : "";
            }
            catch (Exception e)
            {
                note.Text = Explain(e);
            }
            progress.Visibility = Visibility.Collapsed;
        }

        internal static string Explain(Exception e)
        {
            if (e is HttpRequestException || e is OperationCanceledException)
                return "Нет связи с сервером. " + e.Message;
            return e is YouTubeException || e is LinkRefusedException || e is GoogleException ? e.Message : e.GetType().Name + ": " + e.Message;
        }

        #endregion

        #region Аккаунт

        private async Task ShowAccountAsync()
        {
            var google = Services.Google;
            if (google == null)
            {
                AccountNote.Text = "Эта сборка сделана без ключа Google, поэтому войти в аккаунт пока нельзя. Лента, поиск и видео работают и без него.";
                AccountButton.Visibility = Visibility.Collapsed;
                return;
            }
            AccountButton.Visibility = Visibility.Visible;
            CodeText.Visibility = Visibility.Collapsed;
            if (!google.IsSignedIn)
            {
                ChannelList.ItemsSource = null;
                AccountNote.Text = "Войдите в аккаунт Google, чтобы увидеть свои подписки. Пароль здесь вводить не придётся.";
                AccountButton.Content = "войти";
                return;
            }
            AccountButton.Content = "выйти";
            AccountNote.Text = "";
            AccountProgress.Visibility = Visibility.Visible;
            try
            {
                var channels = await google.GetSubscriptionsAsync(CancellationToken.None);
                ChannelList.ItemsSource = channels;
                AccountNote.Text = channels.Count == 0 ? "Вы вошли, но подписок в аккаунте нет." : "Вы вошли. Подписок: " + channels.Count;
            }
            catch (Exception e)
            {
                AccountNote.Text = Explain(e);
                if (!google.IsSignedIn)
                {
                    await Services.SaveAccountAsync();
                    AccountButton.Content = "войти";
                }
            }
            AccountProgress.Visibility = Visibility.Collapsed;
        }

        private async void OnAccountClicked(object sender, RoutedEventArgs e)
        {
            var google = Services.Google;
            if (_signIn != null)
            {
                _signIn.Cancel();
                return;
            }
            if (google.IsSignedIn)
            {
                AccountButton.IsEnabled = false;
                await google.SignOutAsync(CancellationToken.None);
                await Services.SaveAccountAsync();
                AccountButton.IsEnabled = true;
                await ShowAccountAsync();
                return;
            }

            _signIn = new CancellationTokenSource();
            AccountButton.Content = "отмена";
            AccountProgress.Visibility = Visibility.Visible;
            string error = null;
            try
            {
                var code = await google.StartAsync(_signIn.Token);
                AccountNote.Text = "На компьютере или другом телефоне откройте " + code.Address.Replace("https://www.", "") + " и введите код. Это окно не закрывайте.";
                CodeText.Text = code.UserCode;
                CodeText.Visibility = Visibility.Visible;
                await google.FinishAsync(code, _signIn.Token);
                await Services.SaveAccountAsync();
            }
            catch (OperationCanceledException) when (_signIn.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                error = Explain(exception);
            }
            _signIn = null;
            AccountProgress.Visibility = Visibility.Collapsed;
            await ShowAccountAsync();
            if (error != null)
                AccountNote.Text = error;
        }

        #endregion
    }
}
