using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Strizh.YouTube;
using Windows.Graphics.Display;
using Windows.System;
using Windows.System.Display;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace Strizh.App
{
    /// <summary>Показывает видео и меряет, как телефон с ним справляется.</summary>
    public sealed partial class PlayerPage : Page
    {
        private static readonly TimeSpan ControlsShown = TimeSpan.FromSeconds(4);

        // Пока палец ведёт ползунок, место меняется десятки раз в секунду. Перематывать стоит, когда он остановился.
        private static readonly TimeSpan SeekDelay = TimeSpan.FromMilliseconds(400);

        // Качество и вид потока, которые подошли, остаются и для следующих видео.
        private static int _height = 480;
        private static PlayerMode _mode;

        private readonly DisplayRequest _display = new DisplayRequest();
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer _seeking = new DispatcherTimer { Interval = SeekDelay };
        private readonly CancellationTokenSource _closed = new CancellationTokenSource();
        private readonly Measurements _measurements = new Measurements();
        private string _id;
        private Video _video;
        private VideoStreams _streams;
        private PlayerSource _source;
        private WatchReporter _reporter;
        private Exception _error;
        private TimeSpan _position; // последнее известное место: после ошибки проигрыватель его забывает
        private TimeSpan _start; // откуда начать, когда видео откроется
        private DateTime _touched;
        private bool _isMovingLine;
        private static string _refusals = ""; // какие виды потока телефон не принял и почему
        private int _opening;

        public PlayerPage()
        {
            InitializeComponent();
            _timer.Tick += OnTick;
            _seeking.Tick += OnSeek;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            _id = (string)e.Parameter;
            DisplayInformation.AutoRotationPreferences = DisplayOrientations.Portrait | DisplayOrientations.Landscape | DisplayOrientations.LandscapeFlipped;
            _display.RequestActive(); // иначе экран погаснет посреди видео
            _touched = DateTime.UtcNow;
            _timer.Start();
            await OpenAsync(TimeSpan.Zero);
        }

        protected override async void OnNavigatedFrom(NavigationEventArgs e)
        {
            _closed.Cancel();
            _timer.Stop();
            _seeking.Stop();
            Close();
            _display.RequestRelease();
            await StatusBar.GetForCurrentView().ShowAsync();
            if (_reporter != null)
                await _reporter.FinishAsync();
        }

        #region Открытие

        /// <summary>Открывает видео заново: в первый раз, в другом качестве или после ошибки.</summary>
        private async Task OpenAsync(TimeSpan start)
        {
            var opening = ++_opening;
            Close();
            _error = null;
            _position = _start = start;
            ErrorText.Visibility = Visibility.Collapsed;
            Ring.IsActive = true;
            _measurements.Open();
            VideoStreams streams = null;
            try
            {
                if (_video == null)
                {
                    _video = await Services.YouTube.OpenAsync(_id, null, _closed.Token);
                    _measurements.Answered();
                    _reporter = new WatchReporter(Services.YouTube, _video);
                    TitleText.Text = _video.Title;
                    AuthorText.Text = _video.Author;
                }
                streams = new VideoStreams(Services.Http, Services.YouTube, _video, _height);
                await streams.OpenAsync(_closed.Token);
                if (opening != _opening || _closed.IsCancellationRequested)
                {
                    streams.Dispose(); // пока открывалось, выбрали другое качество или ушли
                    return;
                }
                _streams = streams;
                _source = new PlayerSource(streams, _mode);
                _source.Failed += OnSourceFailed;
                _isMovingLine = true; // новая длина может подвинуть ползунок, но это не перемотка
                Line.Maximum = Math.Max(1, streams.Length.TotalSeconds);
                _isMovingLine = false;
                Player.SetMediaStreamSource(_source.Source);
            }
            catch (Exception e)
            {
                streams?.Dispose();
                if (opening == _opening && !_closed.IsCancellationRequested)
                    ShowError(e);
            }
        }

        private void Close()
        {
            Player.Stop();
            Player.ClearValue(MediaElement.SourceProperty);
            _source?.Dispose();
            _source = null;
            _streams = null;
        }

        private void OnOpened(object sender, RoutedEventArgs e)
        {
            _measurements.Opened();
            if (_start > TimeSpan.Zero)
                Player.Position = _start;
            _start = TimeSpan.Zero;
        }

        // Приходит из фонового потока.
        private async void OnSourceFailed(Exception error)
        {
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => _error = _error ?? error);
        }

        private async void OnFailed(object sender, ExceptionRoutedEventArgs e)
        {
            if (_streams == null)
                return;
            await Task.Delay(100); // причина от загрузчика идёт сюда через очередь и может прийти чуть позже
            // Проигрыватель не открыл видео, хотя загрузка шла нормально: значит, ему не подошёл вид потока.
            if (_error == null && !_measurements.IsOpened)
            {
                _refusals += "\n" + _mode + ": " + e.ErrorMessage;
                if (_mode != PlayerMode.SoundOnly)
                {
                    _mode++;
                    await OpenAsync(_position);
                    return;
                }
                _mode = PlayerMode.Normal;
            }
            ShowError(_error ?? new Exception("Проигрыватель телефона: " + e.ErrorMessage));
        }

        private void ShowError(Exception e)
        {
            Ring.IsActive = false;
            ErrorText.Text = MainPage.Explain(e) + "\nНажмите на кадр, чтобы повторить с того же места.";
            ErrorText.Visibility = Visibility.Visible;
            _error = e;
        }

        #endregion

        #region Управление

        private async void OnPictureTapped(object sender, TappedRoutedEventArgs e)
        {
            if (ErrorText.Visibility == Visibility.Visible)
            {
                _video = _error is YouTubeException ? null : _video;
                await OpenAsync(_position);
                return;
            }
            var isShown = Controls.Visibility == Visibility.Visible;
            Controls.Visibility = isShown ? Visibility.Collapsed : Visibility.Visible;
            _touched = DateTime.UtcNow;
        }

        private void OnControlsTapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            _touched = DateTime.UtcNow;
        }

        private void OnPlayClicked(object sender, RoutedEventArgs e)
        {
            _touched = DateTime.UtcNow;
            if (Player.CurrentState == MediaElementState.Playing || Player.CurrentState == MediaElementState.Buffering)
                Player.Pause();
            else
                Player.Play();
        }

        private async void OnQualityClicked(object sender, RoutedEventArgs e)
        {
            _height = int.Parse((string)((Button)sender).Tag);
            if (_video != null)
                await OpenAsync(_position);
        }

        private void OnLineMoved(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (_isMovingLine)
                return; // это не палец, а само видео
            _touched = DateTime.UtcNow;
            _seeking.Stop();
            _seeking.Start();
        }

        private void OnSeek(object sender, object e)
        {
            _seeking.Stop();
            if (_streams == null)
                return;
            _measurements.Seek();
            Player.Position = _position = TimeSpan.FromSeconds(Line.Value);
        }

        private void OnEnded(object sender, RoutedEventArgs e)
        {
            _measurements.Stop();
            Controls.Visibility = Visibility.Visible;
        }

        private void OnStateChanged(object sender, RoutedEventArgs e)
        {
            var state = Player.CurrentState;
            _measurements.Change(state);
            Ring.IsActive = _error == null && (state == MediaElementState.Buffering || state == MediaElementState.Opening);
            PlayIcon.Symbol = state == MediaElementState.Playing || state == MediaElementState.Buffering ? Symbol.Pause : Symbol.Play;
        }

        // Лёжа — видео во весь экран, стоя — видео сверху, под ним сведения.
        private async void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            var isWide = e.NewSize.Width > e.NewSize.Height;
            Panel.Visibility = isWide ? Visibility.Collapsed : Visibility.Visible;
            PictureRow.Height = isWide ? new GridLength(1, GridUnitType.Star) : new GridLength(e.NewSize.Width * 9 / 16);
            PanelRow.Height = isWide ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            if (isWide)
                await StatusBar.GetForCurrentView().HideAsync();
            else
                await StatusBar.GetForCurrentView().ShowAsync();
        }

        #endregion

        private void OnTick(object sender, object e)
        {
            var streams = _streams;
            if (streams == null)
                return;
            var isPlaying = Player.CurrentState == MediaElementState.Playing;
            if (isPlaying && !_seeking.IsEnabled && _start == TimeSpan.Zero)
            {
                _position = Player.Position;
                _measurements.Play(_position);
                _reporter.Show(_position);
                _isMovingLine = true;
                Line.Value = _position.TotalSeconds;
                _isMovingLine = false;
                if (DateTime.UtcNow - _touched > ControlsShown)
                    Controls.Visibility = Visibility.Collapsed;
            }
            TimeText.Text = Clock(TimeSpan.FromSeconds(Line.Value)) + " / " + Clock(streams.Length);
            if (Panel.Visibility == Visibility.Visible)
                StatsText.Text = Describe(streams);
        }

        /// <summary>Всё, что нужно знать о пробе. Помещается на один снимок экрана.</summary>
        private string Describe(VideoStreams streams)
        {
            var format = streams.Picture.Format;
            return format.Width + "×" + format.Height + ", " + format.FramesPerSecond + " к/с, " + streams.Client + ", " + _mode
                + "\n" + _measurements.Describe()
                + "\nзапас: видео " + Seconds(streams.Picture.BufferedUntil - _position) + ", звук " + Seconds(streams.Sound.BufferedUntil - _position)
                + ", загрузка " + (streams.Picture.Speed / 1024).ToString("0") + " КБ/с"
                + "\nкадров отдано " + _source.Frames + ", сбоев сети " + (streams.Picture.Failures + streams.Sound.Failures)
                + ", новых ссылок " + (streams.Picture.Renewals + streams.Sound.Renewals) + ", сообщений о просмотре " + _reporter.Sent
                + "\nпамять " + MemoryManager.AppMemoryUsage / 1048576 + " из " + MemoryManager.AppMemoryUsageLimit / 1048576 + " МБ"
                + (_refusals.Length == 0 ? "" : "\nтелефон не принял:" + _refusals);
        }

        private static string Seconds(TimeSpan time)
        {
            return Math.Max(0, time.TotalSeconds).ToString("0") + " с";
        }

        internal static string Clock(TimeSpan time)
        {
            return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
        }
    }
}
