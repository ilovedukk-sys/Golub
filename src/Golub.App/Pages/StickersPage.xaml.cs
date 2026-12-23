using System;
using System.ComponentModel;
using Golub.Client;
using Golub.Screens;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Golub.App
{
    /// <summary>Откуда открыли выбор стикера и что с ним сделать.</summary>
    internal sealed class StickerRequest
    {
        public StickerRequest(Action<Sticker> send)
        {
            Send = send;
        }

        public Action<Sticker> Send { get; }
    }

    /// <summary>Выбор стикера: нажатие отправляет его и возвращает в переписку.</summary>
    public sealed partial class StickersPage : Page
    {
        private StickersScreen _screen;
        private StickerRequest _request;

        public StickersPage()
        {
            InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            _request = (StickerRequest)e.Parameter;
            _screen = new StickersScreen(App.Client);
            _screen.PropertyChanged += OnScreenChanged;
            Sets.ItemsSource = _screen.Tabs;
            Stickers.ItemsSource = _screen.Stickers;
            Sets.SelectedIndex = 0;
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

        private async void OnSetChanged(object sender, SelectionChangedEventArgs e)
        {
            var tab = Sets.SelectedItem as StickerTab;
            if (tab != null)
                await _screen.SelectAsync(tab);
        }

        private void OnStickerClicked(object sender, ItemClickEventArgs e)
        {
            var request = _request;
            _request = null; // второе нажатие не должно отправить ещё один
            if (request == null)
                return;
            Frame.GoBack();
            request.Send((Sticker)e.ClickedItem);
        }
    }
}
