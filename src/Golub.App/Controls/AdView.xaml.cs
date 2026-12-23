using System;
using System.Linq;
using System.Threading;
using Golub.Screens;
using Windows.Foundation;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace Golub.App
{
    /// <summary>Официальная реклама Telegram в канале или боте.</summary>
    public sealed partial class AdView : UserControl
    {
        private AdRow _ad;

        public AdView()
        {
            InitializeComponent();
        }

        /// <summary>Нажали кнопку, картинку или ссылку.</summary>
        internal event Action<TextPart> Opened;

        /// <summary>На рекламу пожаловались, и её нужно убрать.</summary>
        internal event Action Hidden;

        /// <param name="ad">null — рекламы нет.</param>
        internal async void Show(AdRow ad)
        {
            if (ad == _ad)
                return;
            _ad = ad;
            Visibility = ad == null ? Visibility.Collapsed : Visibility.Visible;
            PictureImage.Source = null;
            PhotoCircle.Fill = null;
            if (ad == null)
                return;
            LabelText.Text = ad.Label;
            TitleText.Text = ad.Title;
            OpenButton.Content = ad.Button;
            MenuButton.Visibility = ad.Info == null && !ad.CanReport ? Visibility.Collapsed : Visibility.Visible;
            FormattedText.Fill(BodyText, ad.Text, LabelText.Foreground, link =>
            {
                ad.Clicked(false);
                Opened?.Invoke(link);
            });

            PhotoCircle.Visibility = ad.Photo == null ? Visibility.Collapsed : Visibility.Visible;
            var preview = ad.Preview;
            PictureImage.Visibility = preview.Picture == null ? Visibility.Collapsed : Visibility.Visible;
            if (preview.Picture != null)
            {
                PictureImage.Width = preview.PictureWidth;
                PictureImage.Height = preview.PictureHeight;
                var picture = await Pictures.LoadAsync(preview.Picture, preview.PictureWidth, CancellationToken.None);
                if (ad == _ad)
                    PictureImage.Source = picture;
            }
            if (ad.Photo == null)
                return;
            var photo = await Pictures.LoadAsync(ad.Photo, PhotoCircle.Width, CancellationToken.None);
            if (photo != null && ad == _ad)
                PhotoCircle.Fill = new ImageBrush { ImageSource = photo, Stretch = Stretch.UniformToFill };
        }

        /// <summary>Проверяет, поместился ли на экран весь текст: только такой показ засчитывается.</summary>
        /// <param name="screen">Видимая часть: список или страница.</param>
        internal void CheckSeen(FrameworkElement screen)
        {
            if (_ad == null || BodyText.ActualHeight == 0)
                return;
            var text = BodyText.TransformToVisual(screen).TransformBounds(new Rect(0, 0, BodyText.ActualWidth, BodyText.ActualHeight));
            // Текст выше экрана целиком не увидеть: тогда достаточно, чтобы его дочитали до конца.
            if (text.Bottom <= screen.ActualHeight && (text.Top >= 0 || text.Height > screen.ActualHeight))
                _ad.Seen();
        }

        private void OnOpen(object sender, RoutedEventArgs e)
        {
            Open(false);
        }

        private void OnPictureTapped(object sender, TappedRoutedEventArgs e)
        {
            Open(true);
        }

        private void Open(bool isMedia)
        {
            if (_ad.Target == null)
                return;
            _ad.Clicked(isMedia);
            Opened?.Invoke(_ad.Target);
        }

        private void OnMenu(object sender, RoutedEventArgs e)
        {
            var ad = _ad;
            var menu = new MenuFlyout();
            if (ad.Info != null)
            {
                var info = new MenuFlyoutItem { Text = Texts.AdInfo };
                info.Click += async (s, args) => await new MessageDialog(ad.Info, Texts.AdInfo).ShowAsync();
                menu.Items.Add(info);
            }
            if (ad.CanReport)
            {
                var report = new MenuFlyoutItem { Text = Texts.AdReport };
                report.Click += (s, args) => Report(ad);
                menu.Items.Add(report);
            }
            menu.ShowAt(MenuButton);
        }

        // Telegram сам задаёт вопросы, один за другим.
        private async void Report(AdRow ad)
        {
            AdComplaint complaint = null;
            while (true)
            {
                var answer = await ad.ReportAsync(complaint);
                if (answer.Options.Length == 0)
                {
                    if (answer.IsAccepted)
                        Hidden?.Invoke();
                    await new MessageDialog(answer.Title).ShowAsync();
                    return;
                }
                var picker = new ListPickerFlyout { ItemsSource = answer.Options };
                PickerFlyoutBase.SetTitle(picker, answer.Title);
                complaint = (await picker.ShowAtAsync(this)).OfType<AdComplaint>().FirstOrDefault();
                if (complaint == null)
                    return; // передумали
            }
        }
    }
}
