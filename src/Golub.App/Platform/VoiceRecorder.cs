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
        private bool _isRecording;

        /// <exception cref="Exception">Микрофон занят, выключен или запрещён.</exception>
        public async Task StartAsync()
        {
            await _capture.InitializeAsync(new MediaCaptureInitializationSettings { StreamingCaptureMode = StreamingCaptureMode.Audio });
            var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Low);
            profile.Audio = AudioEncodingProperties.CreatePcm(Rate, 1, 16);
            await _capture.StartRecordToStreamAsync(profile, _stream);
            _isRecording = true;
        }

        /// <returns>Файл WAV.</returns>
        public async Task<byte[]> StopAsync()
        {
            _isRecording = false;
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
                if (_isRecording)
                    await _capture.StopRecordAsync();
            }
            catch (Exception)
            {
                // Телефон уже остановил запись сам, например из-за звонка.
            }
            Close();
        }

        private void Close()
        {
            _isRecording = false;
            _capture.Dispose();
            _stream.Dispose();
        }
    }
}
