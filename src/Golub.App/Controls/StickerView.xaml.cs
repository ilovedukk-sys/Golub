using System.Threading;
using Golub.Client;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Golub.App
{
    /// <summary>Стикер в наборе или реакция на выбор; пока картинка загружается — эмодзи.</summary>
    public sealed partial class StickerView : UserControl
    {
        /// <summary>Что показывать: <see cref="Client.Sticker"/> или <see cref="ReactionIcon"/>.</summary>
        public static readonly DependencyProperty StickerProperty =
            DependencyProperty.Register("Sticker", typeof(object), typeof(StickerView), new PropertyMetadata(null, OnStickerChanged));

        private CancellationTokenSource _loading = new CancellationTokenSource();

        public StickerView()
        {
            InitializeComponent();
        }

        public object Sticker
        {
            get { return GetValue(StickerProperty); }
            set { SetValue(StickerProperty, value); }
        }

        private static void OnStickerChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var sticker = e.NewValue as Sticker;
            var reaction = e.NewValue as ReactionIcon;
            ((StickerView)sender).Show(sticker?.Picture ?? reaction?.Picture, sticker?.Emoji ?? reaction?.Emoji ?? "");
        }

        // При прокрутке тот же элемент получает другой стикер: прежняя загрузка больше не нужна.
        private async void Show(RemoteFile file, string emoji)
        {
            _loading.Cancel();
            _loading = new CancellationTokenSource();
            var stop = _loading.Token;
            PictureImage.Source = null;
            EmojiText.Text = emoji;
            if (file == null)
                return;
            var picture = await Pictures.LoadAsync(file, Width, stop);
            if (picture == null || stop.IsCancellationRequested)
                return;
            PictureImage.Source = picture;
            EmojiText.Text = "";
        }
    }
}
