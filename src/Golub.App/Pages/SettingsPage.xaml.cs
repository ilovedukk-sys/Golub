using System.ComponentModel;
using Golub.Screens;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Golub.App
{
    /// <summary>
    /// Любой раздел настроек. Какие в нём строки и что они делают, решает сам раздел; вопросы пользователю задаёт
    /// <see cref="SettingsHost"/>.
    /// </summary>
    public sealed partial class SettingsPage : Page
    {
        private SettingsSection _section;

        public SettingsPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Disabled;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            // Первая страница настроек создаёт свой раздел, остальные получают уже выбранный.
            _section = SettingsHost.Current.Enter(e.NavigationMode == NavigationMode.New && e.Parameter == null);
            _section.PropertyChanged += OnSectionChanged;
            TitleText.Text = _section.Title;
            List.ItemsSource = _section.Items;
            ShowState();
            await _section.OpenAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _section.PropertyChanged -= OnSectionChanged;
            List.ItemsSource = null;
            if (e.NavigationMode == NavigationMode.Back)
                SettingsHost.Current.Leave(_section);
        }

        /// <summary>Что-то изменилось помимо самого раздела: например, загрузилось новое фото.</summary>
        internal async void Reload()
        {
            await _section.OpenAsync();
        }

        private void OnSectionChanged(object sender, PropertyChangedEventArgs e)
        {
            ShowState();
        }

        private void ShowState()
        {
            Progress.Visibility = _section.IsBusy ? Visibility.Visible : Visibility.Collapsed;
            ErrorText.Text = _section.Error ?? "";
            ErrorText.Visibility = _section.Error == null ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>На строку нажали.</summary>
        internal async void Activate(SettingItem item)
        {
            await _section.ActivateAsync(item);
        }
    }
}
