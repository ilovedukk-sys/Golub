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
    /// <summary>Фото, которые можно листать.</summary>
    internal sealed class PhotoSet
    {
        public PhotoSet(RemoteFile[] files, int index)
        {
            Files = files;
            Index = Math.Max(0, index);
        }

        public RemoteFile[] Files { get; }
        public int Index { get; }
    }

    /// <summary>Фото во весь экран: масштаб щипком, сохранение в альбом, а у альбома — и листание.</summary>
    public sealed partial class PhotoPage : Page
    {
        // Картинку крупнее телефон с 512 МБ памяти может не осилить.
        private const int MaxSide = 2048;

        private CancellationTokenSource _closing = new CancellationTokenSource();
        private RemoteFile _file;
        private RemoteFile[] _files;

        public PhotoPage()
        {
            InitializeComponent();
            SaveButton.Label = Texts.Save;
            PreviousButton.Label = Texts.PreviousPhoto;
            NextButton.Label = Texts.NextPhoto;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            var set = e.Parameter as PhotoSet ?? new PhotoSet(new[] { (RemoteFile)e.Parameter }, 0);
            _files = set.Files;
            PreviousButton.Visibility = NextButton.Visibility = _files.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            Show(set.Index);
        }

        private void OnPrevious(object sender, RoutedEventArgs e)
        {
            Show(Array.IndexOf(_files, _file) - 1);
        }

        private void OnNext(object sender, RoutedEventArgs e)
        {
            Show(Array.IndexOf(_files, _file) + 1);
        }

        private async void Show(int index)
        {
            _closing.Cancel(); // прошлое фото могло ещё загружаться
            var closing = _closing = new CancellationTokenSource();
            var file = _file = _files[index];
            PreviousButton.IsEnabled = index > 0;
            NextButton.IsEnabled = index < _files.Length - 1;
            SaveButton.IsEnabled = false;
            Picture.Source = null;
            Progress.Value = 0;
            Progress.Visibility = Visibility.Visible;
            Zoom.ChangeView(0, 0, 1, true);
            // Картинка вписывается в экран, а дальше её увеличивает прокрутка.
            Picture.Width = Window.Current.Bounds.Width;
            Picture.Height = Window.Current.Bounds.Height;
            Progress.IsIndeterminate = _file.Size == 0;
            try
            {
                using (var stream = await App.Client.OpenFileAsync(file, new UiProgress(this), closing.Token))
                {
                    var picture = await Pictures.DecodeAsync(stream, WidthFor(file));
                    if (closing != _closing || closing.IsCancellationRequested)
                        return; // уже листнули дальше
                    Picture.Source = picture;
                }
                SaveButton.IsEnabled = true;
                ErrorText.Text = "";
            }
            catch (OperationCanceledException)
            {
                // Пользователь ушёл или листнул, не дождавшись.
            }
            catch (Exception error)
            {
                if (closing == _closing)
                    ErrorText.Text = Texts.Explain(error);
            }
            if (closing == _closing)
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
