using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Golub.Screens;
using Windows.ApplicationModel;
using Windows.Devices.Enumeration;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Golub.App
{
    /// <summary>Что сделать с записанным кружком.</summary>
    internal sealed class RoundRequest
    {
        public RoundRequest(Action<SquareVideo> send)
        {
            Send = send;
        }

        public Action<SquareVideo> Send { get; }
    }

    /// <summary>Запись видеосообщения-кружка.</summary>
    public sealed partial class RoundPage : Page
    {
        // Длиннее Telegram не разрешает; запас — на то, что запись останавливается не мгновенно.
        private static readonly TimeSpan MaxLength = TimeSpan.FromSeconds(59);
        private static readonly TimeSpan MinLength = TimeSpan.FromSeconds(1);

        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        private RoundRequest _request;
        private IReadOnlyList<DeviceInformation> _cameras;
        private int _camera;
        private RoundRecorder _recorder;
        private DateTime _since;
        private bool _isRecording;
        private bool _isClosed;

        public RoundPage()
        {
            InitializeComponent();
            SwitchButton.Label = Texts.SwitchCamera;
            _timer.Tick += OnTick;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            _request = (RoundRequest)e.Parameter;
            // Свёрнутому приложению камера не положена: если её не отпустить, система его закроет.
            Application.Current.Suspending += OnSuspending;
            try
            {
                _cameras = await RoundRecorder.FindCamerasAsync();
                await OpenAsync();
            }
            catch (Exception)
            {
                await FailAsync();
            }
        }

        protected override async void OnNavigatedFrom(NavigationEventArgs e)
        {
            Application.Current.Suspending -= OnSuspending;
            await CloseAsync();
        }

        private async void OnSuspending(object sender, SuspendingEventArgs e)
        {
            var deferral = e.SuspendingOperation.GetDeferral();
            await CloseAsync();
            GoBack();
            deferral.Complete();
        }

        private async Task OpenAsync()
        {
            ShowState(true);
            await ReleaseAsync();
            if (_cameras.Count == 0)
                throw new InvalidOperationException("Камеры нет");
            var recorder = await RoundRecorder.OpenAsync(_cameras[_camera]);
            if (_isClosed)
            {
                recorder.Dispose(); // пока камера включалась, со страницы ушли
                return;
            }
            _recorder = recorder;
            Preview.Source = recorder.Capture;
            await recorder.StartPreviewAsync();
            ShowState(false);
        }

        private async Task ReleaseAsync()
        {
            var recorder = _recorder;
            _recorder = null;
            Preview.Source = null;
            if (recorder != null)
                await recorder.CloseAsync();
        }

        private async Task CloseAsync()
        {
            _isClosed = true;
            _timer.Stop();
            _isRecording = false;
            await ReleaseAsync();
        }

        private async Task FailAsync()
        {
            if (_isClosed)
                return;
            await new MessageDialog(Texts.NoCamera).ShowAsync();
            GoBack();
        }

        private void GoBack()
        {
            if (Frame != null && Frame.Content == this && Frame.CanGoBack)
                Frame.GoBack();
        }

        private void ShowState(bool isBusy)
        {
            Progress.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
            RecordButton.IsEnabled = !isBusy;
            RecordButton.Icon = new SymbolIcon(_isRecording ? Symbol.Send : Symbol.Video);
            RecordButton.Label = _isRecording ? Texts.Send : Texts.StartRecording;
            SwitchButton.IsEnabled = !isBusy && !_isRecording && _cameras != null && _cameras.Count > 1;
            HintText.Text = _isRecording ? Texts.RoundCancelHint : Texts.RoundHint;
            if (!_isRecording)
                TimeText.Text = "";
        }

        private async void OnSwitch(object sender, RoutedEventArgs e)
        {
            _camera = (_camera + 1) % _cameras.Count;
            try
            {
                await OpenAsync();
            }
            catch (Exception)
            {
                await FailAsync();
            }
        }

        private async void OnRecord(object sender, RoutedEventArgs e)
        {
            if (_isRecording)
            {
                await SendAsync();
                return;
            }
            ShowState(true);
            try
            {
                await _recorder.StartAsync();
                if (_isClosed)
                    return;
                _isRecording = true;
                _since = DateTime.UtcNow;
                _timer.Start();
                ShowState(false);
            }
            catch (Exception)
            {
                await FailAsync();
            }
        }

        private async void OnTick(object sender, object e)
        {
            var length = DateTime.UtcNow - _since;
            TimeText.Text = length.ToString(@"m\:ss");
            RecordButton.IsEnabled = length >= MinLength;
            if (length >= MaxLength)
                await SendAsync();
        }

        private async Task SendAsync()
        {
            if (!_isRecording)
                return; // минута кончилась в тот же миг, когда нажали кнопку
            _isRecording = false;
            _timer.Stop();
            ShowState(true);
            try
            {
                var video = await _recorder.StopAsync();
                if (_isClosed)
                    return;
                _request.Send(video);
                GoBack();
            }
            catch (Exception)
            {
                await FailAsync();
            }
        }
    }
}
