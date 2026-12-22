using System.ComponentModel;
using System.Threading;
using Golub.Screens;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Golub.App
{
    /// <summary>Круг с фото собеседника, а пока его нет — с первыми буквами имени.</summary>
    public sealed partial class Avatar : UserControl
    {
        /// <summary>Чьё это фото: <see cref="PeerRow"/>.</summary>
        public static readonly DependencyProperty PeerProperty =
            DependencyProperty.Register("Peer", typeof(object), typeof(Avatar), new PropertyMetadata(null, OnPeerChanged));

        private static readonly Color[] Colors =
        {
            Color.FromArgb(255, 0xC8, 0x4B, 0x4B), Color.FromArgb(255, 0xC7, 0x7A, 0x2E), Color.FromArgb(255, 0x7B, 0x5B, 0xB5), Color.FromArgb(255, 0x4B, 0x96, 0x4B),
            Color.FromArgb(255, 0x2F, 0x8F, 0x9D), Color.FromArgb(255, 0x3F, 0x7C, 0xB8), Color.FromArgb(255, 0xB8, 0x54, 0x86),
        };

        private CancellationTokenSource _loading;

        public Avatar()
        {
            InitializeComponent();
        }

        public object Peer
        {
            get { return GetValue(PeerProperty); }
            set { SetValue(PeerProperty, value); }
        }

        private static void OnPeerChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var avatar = (Avatar)sender;
            var old = e.OldValue as PeerRow;
            if (old != null)
                old.PropertyChanged -= avatar.OnRowChanged;
            var row = e.NewValue as PeerRow;
            if (row == null)
                return;
            row.PropertyChanged += avatar.OnRowChanged;
            avatar.Show(row);
        }

        private void OnRowChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "Photo" || e.PropertyName == "Title")
                Show((PeerRow)sender);
        }

        private async void Show(PeerRow row)
        {
            _loading?.Cancel();
            _loading = new CancellationTokenSource();
            var stop = _loading.Token;
            Circle.Fill = new SolidColorBrush(Colors[row.Color]);
            InitialsText.Text = row.Initials;
            InitialsText.FontSize = Width * 0.4;
            PhotoCircle.Fill = null;
            if (row.Photo == null)
                return;
            var image = await Pictures.LoadAsync(row.Photo, Width, stop);
            if (image != null && !stop.IsCancellationRequested)
                PhotoCircle.Fill = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill };
        }
    }
}
