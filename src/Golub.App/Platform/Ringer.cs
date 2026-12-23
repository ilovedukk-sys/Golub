using System;
using System.IO;
using System.Threading.Tasks;
using Windows.Phone.Devices.Notification;
using Windows.UI.Xaml.Controls;

namespace Golub.App
{
    /// <summary>Звонок входящего вызова и гудки исходящего. Мелодия своя, рассчитывается на месте.</summary>
    internal sealed class Ringer
    {
        private const int Rate = 16000;

        private readonly MediaElement _element;
        private bool _isVibrating;

        public Ringer(MediaElement element)
        {
            _element = element;
            _element.IsLooping = true;
        }

        public void PlayIncoming()
        {
            // Две ноты по очереди, потом пауза.
            Play(2.4, 0.35, time => time < 1.2 && time % 0.6 < 0.5 ? (time % 0.3 < 0.15 ? 880 : 1175) : 0);
            Vibrate();
        }

        public void PlayOutgoing()
        {
            Play(4, 0.12, time => time < 1 ? 425 : 0);
        }

        public void Stop()
        {
            _isVibrating = false;
            _element.Stop();
            _element.ClearValue(MediaElement.SourceProperty);
        }

        private void Play(double seconds, double volume, Func<double, double> frequencyAt)
        {
            var stream = new MemoryStream();
            var writer = new BinaryWriter(stream);
            var count = (int)(seconds * Rate);
            writer.Write(0x46464952); // RIFF
            writer.Write(36 + count * 2);
            writer.Write(0x45564157); // WAVE
            writer.Write(0x20746D66); // fmt
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(Rate);
            writer.Write(Rate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(0x61746164); // data
            writer.Write(count * 2);
            double phase = 0, level = 0;
            for (var i = 0; i < count; i++)
            {
                var frequency = frequencyAt((double)i / Rate);
                level += ((frequency == 0 ? 0 : volume) - level) * 0.01; // плавно, без щелчков
                phase += 2 * Math.PI * frequency / Rate;
                writer.Write((short)(Math.Sin(phase) * level * short.MaxValue));
            }
            writer.Flush();
            stream.Position = 0;
            _element.SetSource(stream.AsRandomAccessStream(), "audio/wav");
            _element.Play();
        }

        private async void Vibrate()
        {
            _isVibrating = true;
            while (_isVibrating)
            {
                VibrationDevice.GetDefault()?.Vibrate(TimeSpan.FromMilliseconds(600));
                await Task.Delay(2400);
            }
        }
    }
}
