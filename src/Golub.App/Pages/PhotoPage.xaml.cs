using System;
using System.Threading;
using Golub.Client;
using Golub.Screens;
using Windows.UI.Core;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

namespace Golub.App
{
    /// <summary>Фото во весь экран: масштаб щипком, сохранение в альбом.</summary>
    public sealed partial class PhotoPage : Page
    {
        // Картинку крупнее телефон с 512 МБ памяти может не осилить.
        private const int MaxSide = 2048;

        private readonly CancellationTokenSource _closing = new CancellationTokenSource();
        private RemoteFile _file;

        public PhotoPage()
        {
            InitializeComponent();
            SaveButton.Label = Texts.Save;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            _file = (RemoteFile)e.Parameter;
            // Картинка вписывается в экран, а дальше её увеличивает прокрутка.
            Picture.Width = Window.Current.Bounds.Width;
            Picture.Height = Window.Current.Bounds.Height;
            Progress.IsIndeterminate = _file.Size == 0;
            try
            {
                using (var stream = await App.Client.OpenFileAsync(_file, new UiProgress(this), _closing.Token))
                    Picture.Source = await Pictures.DecodeAsync(stream, WidthFor(_file));
                SaveButton.IsEnabled = true;
                ErrorText.Text = "";
            }
            catch (OperationCanceledException)
            {
                // Пользователь ушёл, не дождавшись.
            }
            catch (Exception error)
            {
                ErrorText.Text = Texts.Explain(error);
            }
            Progress.Visibility = Visibility.Collapsed;
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _closing.Cancel();
        }

        private static int WidthFor(RemoteFile file)
        {
            var side = Math.Max(file.Width, file.Height);
            return side <= MaxSide ? 0 : (int)((long)file.Width * MaxSide / side);
        }

        private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            var factor = Zoom.ZoomFactor > 1 ? 1f : 2.5f;
            var point = e.GetPosition(Picture);
            Zoom.ChangeView(point.X * factor - Zoom.ViewportWidth / 2, point.Y * factor - Zoom.ViewportHeight / 2, factor);
        }

        private async void OnSave(object sender, RoutedEventArgs e)
        {
            string result;
            try
            {
                using (var stream = await App.Client.OpenFileAsync(_file, null, _closing.Token))
                    await PhoneFiles.SavePhotoAsync(stream, FileNames.Safe(_file, Environment.TickCount & int.MaxValue));
                result = Texts.PhotoSaved;
            }
            catch (Exception error)
            {
                result = Texts.Explain(error);
            }
            await new MessageDialog(result).ShowAsync();
        }

        /// <summary>Ход загрузки приходит из фонового потока.</summary>
        private sealed class UiProgress : IProgress<long>
        {
            private readonly PhotoPage _page;

            public UiProgress(PhotoPage page)
            {
                _page = page;
            }

            public async void Report(long loaded)
            {
                await _page.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_page._file.Size > 0)
                        _page.Progress.Value = (double)loaded / _page._file.Size;
                });
            }
        }
    }
}
