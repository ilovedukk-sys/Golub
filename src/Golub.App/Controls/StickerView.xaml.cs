using System.Threading;
using Golub.Client;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Golub.App
{
    /// <summary>Стикер в наборе; пока картинка загружается — его эмодзи.</summary>
    public sealed partial class StickerView : UserControl
    {
        /// <summary>Что показывать: <see cref="Client.Sticker"/>.</summary>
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
            ((StickerView)sender).Show(e.NewValue as Sticker);
        }

        // При прокрутке тот же элемент получает другой стикер: прежняя загрузка больше не нужна.
        private async void Show(Sticker sticker)
        {
            _loading.Cancel();
            _loading = new CancellationTokenSource();
            var stop = _loading.Token;
            PictureImage.Source = null;
            EmojiText.Text = sticker?.Emoji ?? "";
            if (sticker == null)
                return;
            var picture = await Pictures.LoadAsync(sticker.Picture, Width, stop);
            if (picture == null || stop.IsCancellationRequested)
                return;
            PictureImage.Source = picture;
            EmojiText.Text = "";
        }
    }
}
