using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using Golub.Client;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>Набор стикеров в списке.</summary>
    public sealed class StickerTab
    {
        internal StickerTab(string title, StickerSet set)
        {
            Title = title;
            Set = set;
        }

        public string Title { get; }

        /// <summary>null — недавние.</summary>
        internal StickerSet Set { get; }
    }

    /// <summary>Выбор стикера: сначала недавние, потом установленные наборы.</summary>
    public sealed class StickersScreen : Screen
    {
        private readonly TelegramClient _client;
        private readonly CancellationTokenSource _closing = new CancellationTokenSource();
        private StickerTab _selected;
        private string _note;
        private bool _isLoading;

        public StickersScreen(TelegramClient client)
        {
            _client = client;
            Tabs = new ObservableCollection<StickerTab> { new StickerTab(Texts.RecentStickers, null) };
            Stickers = new ObservableCollection<Sticker>();
        }

        public ObservableCollection<StickerTab> Tabs { get; }

        /// <summary>Стикеры открытого набора.</summary>
        public ObservableCollection<Sticker> Stickers { get; }

        public bool IsLoading
        {
            get { return _isLoading; }
            private set { Set(ref _isLoading, value); }
        }

        /// <summary>Ошибка или «пока пусто»; null — стикеры говорят сами за себя.</summary>
        public string Note
        {
            get { return _note; }
            private set { Set(ref _note, value); }
        }

        public async Task LoadAsync()
        {
            await SelectAsync(Tabs[0]);
            try
            {
                foreach (var set in await _client.GetStickerSetsAsync(_closing.Token))
                    Tabs.Add(new StickerTab(set.Title, set));
            }
            catch (OperationCanceledException)
            {
                // Экран закрыли.
            }
            catch (Exception e)
            {
                Note = Texts.Explain(e);
            }
        }

        public async Task SelectAsync(StickerTab tab)
        {
            if (tab == _selected)
                return;
            _selected = tab;
            Stickers.Clear();
            Note = null;
            IsLoading = true;
            try
            {
                var stickers = await (tab.Set == null ? _client.GetRecentStickersAsync(_closing.Token) : _client.GetStickersAsync(tab.Set, _closing.Token));
                if (tab != _selected)
                    return; // пока грузилось, открыли другой набор
                foreach (var sticker in stickers)
                    if (sticker.Picture != null)
                        Stickers.Add(sticker);
                Note = Stickers.Count == 0 ? Texts.NoStickers : null;
                IsLoading = false;
            }
            catch (OperationCanceledException)
            {
                // Экран закрыли.
            }
            catch (Exception e)
            {
                if (tab != _selected)
                    return;
                _selected = null; // можно нажать ещё раз
                Note = Texts.Explain(e);
                IsLoading = false;
            }
        }

        protected override void OnClosed()
        {
            _closing.Cancel();
        }
    }
}
