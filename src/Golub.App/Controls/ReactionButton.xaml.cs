using System.Threading;
using Golub.Screens;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Golub.App
{
    /// <summary>Реакция под сообщением. Своя закрашена.</summary>
    public sealed partial class ReactionButton : UserControl
    {
        private readonly CancellationTokenSource _loading = new CancellationTokenSource();

        /// <param name="ink">Цвет текста сообщения.</param>
        /// <param name="filled">Чем закрасить свою реакцию.</param>
        internal ReactionButton(ReactionRow reaction, Brush ink, Brush filled)
        {
            InitializeComponent();
            Reaction = reaction;
            EmojiText.Text = reaction.Emoji;
            CountText.Text = reaction.Count;
            EmojiText.Foreground = CountText.Foreground = Frame.BorderBrush = ink;
            Frame.Background = reaction.IsChosen ? filled : new SolidColorBrush(Windows.UI.Colors.Transparent); // без фона нажатия не ловятся
            Unloaded += (sender, e) => _loading.Cancel();
            Load();
        }

        internal ReactionRow Reaction { get; }

        private async void Load()
        {
            if (Reaction.Picture == null)
                return;
            var picture = await Pictures.LoadAsync(Reaction.Picture, 24, _loading.Token);
            if (picture == null || _loading.IsCancellationRequested)
                return;
            PictureImage.Source = picture;
            EmojiText.Text = "";
        }
    }
}
