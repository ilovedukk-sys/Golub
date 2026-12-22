using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace Golub.App
{
    /// <summary>Записывает звук с микрофона.</summary>
    internal sealed class VoiceRecorder
    {
        private const uint Rate = 16000; // столько нужно кодировщику речи

        private readonly MediaCapture _capture = new MediaCapture();
        private readonly InMemoryRandomAccessStream _stream = new InMemoryRandomAccessStream();
        private Task _starting;

        /// <exception cref="Exception">Микрофон занят, выключен или запрещён.</exception>
        public Task StartAsync()
        {
            return _starting = OpenAsync();
        }

        private async Task OpenAsync()
        {
            await _capture.InitializeAsync(new MediaCaptureInitializationSettings { StreamingCaptureMode = StreamingCaptureMode.Audio });
            var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Low);
            profile.Audio = AudioEncodingProperties.CreatePcm(Rate, 1, 16);
            await _capture.StartRecordToStreamAsync(profile, _stream);
        }

        /// <returns>Файл WAV.</returns>
        public async Task<byte[]> StopAsync()
        {
            await _starting; // микрофон включается не мгновенно, и кнопку могли нажать раньше
            await _capture.StopRecordAsync();
            var content = new byte[_stream.Size];
            await _stream.GetInputStreamAt(0).ReadAsync(content.AsBuffer(), (uint)content.Length, InputStreamOptions.None);
            Close();
            return content;
        }

        /// <summary>Запись не нужна. Микрофон нужно отпустить, даже если записать не вышло.</summary>
        public async Task CancelAsync()
        {
            try
            {
                await _starting;
                await _capture.StopRecordAsync();
            }
            catch (Exception)
            {
                // Запись не началась, или телефон уже остановил её сам, например из-за звонка.
            }
            Close();
        }

        private void Close()
        {
            _capture.Dispose();
            _stream.Dispose();
        }
    }
}
