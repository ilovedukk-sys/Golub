using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Golub.Screens;
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace Golub.App
{
    /// <summary>
    /// Снимает видео для кружка. Квадратным его делает <see cref="SquareVideo"/>: обрезать видео Windows Phone 8.1 не умеет.
    /// </summary>
    internal sealed class RoundRecorder : IDisposable
    {
        // Кружок на экране маленький: большего размера не видно, а отправлять его дольше.
        private const uint BestSide = 480;
        private const uint VideoBitrate = 1000000;
        private const uint AudioBitrate = 64000;

        private readonly InMemoryRandomAccessStream _stream = new InMemoryRandomAccessStream();
        private readonly bool _isFront;
        private VideoEncodingProperties _format;
        private bool _isPreviewing;
        private bool _isRecording;
        private bool _isDisposed;

        private RoundRecorder(MediaCapture capture, bool isFront)
        {
            Capture = capture;
            _isFront = isFront;
        }

        public MediaCapture Capture { get; }

        /// <summary>Телефон держат вертикально, а матрица камеры стоит боком, у передней — в другую сторону.</summary>
        private int Rotation
        {
            get { return _isFront ? 270 : 90; }
        }

        /// <summary>Какие камеры есть: сначала передняя.</summary>
        public static async Task<IReadOnlyList<DeviceInformation>> FindCamerasAsync()
        {
            var cameras = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            return cameras.OrderBy(camera => IsFront(camera) ? 0 : 1).ToArray();
        }

        /// <exception cref="Exception">Камера занята, выключена или запрещена.</exception>
        public static async Task<RoundRecorder> OpenAsync(DeviceInformation camera)
        {
            var recorder = new RoundRecorder(new MediaCapture(), IsFront(camera));
            try
            {
                await recorder.Capture.InitializeAsync(new MediaCaptureInitializationSettings { VideoDeviceId = camera.Id, StreamingCaptureMode = StreamingCaptureMode.AudioAndVideo });
                await recorder.ChooseFormatAsync();
                recorder.Capture.SetPreviewRotation(recorder._isFront ? VideoRotation.Clockwise270Degrees : VideoRotation.Clockwise90Degrees);
                return recorder;
            }
            catch (Exception)
            {
                recorder.Dispose();
                throw;
            }
        }

        private static bool IsFront(DeviceInformation camera)
        {
            return camera.EnclosureLocation != null && camera.EnclosureLocation.Panel == Windows.Devices.Enumeration.Panel.Front;
        }

        // Самый маленький размер, которого хватает на квадрат, а если такого нет — самый большой.
        private async Task ChooseFormatAsync()
        {
            var controller = Capture.VideoDeviceController;
            var formats = controller.GetAvailableMediaStreamProperties(MediaStreamType.VideoRecord).OfType<VideoEncodingProperties>()
                .Where(format => format.Width > 0 && format.Height > 0).OrderBy(format => (long)format.Width * format.Height).ToList();
            _format = formats.FirstOrDefault(format => Math.Min(format.Width, format.Height) >= BestSide) ?? formats.LastOrDefault();
            if (_format != null)
                await controller.SetMediaStreamPropertiesAsync(MediaStreamType.VideoRecord, _format);
            else
                _format = (VideoEncodingProperties)controller.GetMediaStreamProperties(MediaStreamType.VideoRecord);
        }

        public async Task StartPreviewAsync()
        {
            await Capture.StartPreviewAsync();
            _isPreviewing = true;
        }

        public async Task StartAsync()
        {
            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Vga);
            profile.Video.Width = _format.Width;
            profile.Video.Height = _format.Height;
            profile.Video.Bitrate = VideoBitrate;
            profile.Audio.Bitrate = AudioBitrate;
            _isRecording = true;
            await Capture.StartRecordToStreamAsync(profile, _stream);
        }

        /// <exception cref="FormatException">Записалось не то, что ждали.</exception>
        public async Task<SquareVideo> StopAsync()
        {
            await Capture.StopRecordAsync();
            _isRecording = false;
            var content = new byte[_stream.Size];
            await _stream.GetInputStreamAt(0).ReadAsync(content.AsBuffer(), (uint)content.Length, InputStreamOptions.None);
            return await Task.Run(() => SquareVideo.Create(content, Rotation));
        }

        /// <summary>Отпускает камеру. Пока она занята, ею не может пользоваться никто другой.</summary>
        public async Task CloseAsync()
        {
            if (_isDisposed)
                return;
            _isDisposed = true;
            try
            {
                if (_isRecording)
                    await Capture.StopRecordAsync();
                if (_isPreviewing)
                    await Capture.StopPreviewAsync();
            }
            catch (Exception)
            {
                // Телефон мог уже остановить камеру сам.
            }
            Capture.Dispose();
            _stream.Dispose();
        }

        public void Dispose()
        {
            if (_isDisposed)
                return;
            _isDisposed = true;
            Capture.Dispose();
            _stream.Dispose();
        }
    }
}
