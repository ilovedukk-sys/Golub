using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Golub.Client;
using Golub.Screens;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace Golub.App
{
    /// <summary>Список чатов одной папки. Загружается, когда его впервые показали.</summary>
    public sealed partial class ChatList : UserControl
    {
        // За сколько строк до конца загружать следующую часть списка.
        private const int LoadAhead = 10;

        private readonly int _folder;
        private ChatListScreen _screen;
        private bool _isLoading;
        private bool _isEnd;

        internal ChatList(int folder)
        {
            InitializeComponent();
            _folder = folder;
        }

        internal event Action<PeerId> ChatChosen;

        /// <summary>Долгое нажатие открывает меню чата. Когда выбирают, кому переслать сообщение, оно ни к чему.</summary>
        internal bool HasMenu { get; set; }

        /// <summary>Папку открыли.</summary>
        internal async void Show()
        {
            if (_screen == null)
            {
                _screen = new ChatListScreen(App.Client, _folder);
                _screen.PropertyChanged += OnScreenChanged;
                List.ItemsSource = _screen.Rows;
                Refresh();
            }
            _screen.IsHidden = false;
            _isEnd = false; // правила папки могли измениться
            if (_screen.Rows.Count <= LoadAhead)
                await LoadMoreAsync();
        }

        /// <summary>Открыли другую папку. Строки и место прокрутки остаются.</summary>
        internal void Hide()
        {
            if (_screen != null)
                _screen.IsHidden = true;
        }

        internal void Close()
        {
            _screen?.Dispose();
            _screen = null;
        }

        private void OnScreenChanged(object sender, PropertyChangedEventArgs e)
        {
            if (sender == _screen) // последние изменения приходят и после закрытия
                Refresh();
        }

        private void Refresh()
        {
            NoteText.Text = _screen.Error ?? _screen.Note ?? "";
            NoteText.Visibility = NoteText.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void OnRowShown(ListViewBase sender, ContainerContentChangingEventArgs e)
        {
            if (_screen != null && !e.InRecycleQueue && e.ItemIndex >= _screen.Rows.Count - LoadAhead)
                await LoadMoreAsync();
        }

        private async Task LoadMoreAsync()
        {
            if (_isLoading || _isEnd)
                return;
            _isLoading = true;
            var screen = _screen;
            var count = screen.Rows.Count;
            await screen.LoadMoreAsync();
            // Если ничего не добавилось, список кончился, и спрашивать снова незачем.
            _isEnd = screen.Error == null && screen.Rows.Count == count;
            _isLoading = false;
        }

        private void OnHolding(object sender, HoldingRoutedEventArgs e)
        {
            var view = (FrameworkElement)sender;
            var row = view.DataContext as ChatRow;
            var screen = _screen;
            if (!HasMenu || e.HoldingState != Windows.UI.Input.HoldingState.Started || row == null || screen == null)
                return;
            var menu = new MenuFlyout();
            foreach (var action in screen.ActionsOf(SettingsHost.Current, row))
            {
                var item = new MenuFlyoutItem { Text = action.Title };
                item.Click += async (s, args) => await screen.RunAsync(action);
                menu.Items.Add(item);
            }
            if (menu.Items.Count > 0)
                menu.ShowAt(view);
        }

        private void OnChatClicked(object sender, ItemClickEventArgs e)
        {
            ChatChosen?.Invoke(((ChatRow)e.ClickedItem).Id);
        }
    }
}
