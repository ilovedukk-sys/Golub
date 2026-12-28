using System;
using System.IO;
using System.Threading.Tasks;
using Golub.Screens;
using Windows.Storage.Streams;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Golub.App
{
    /// <summary>
    /// Проигрывает кружки прямо в переписке. Проигрыватель один и вставляется в то сообщение, которое играет: телефон не потянул бы
    /// по одному на каждое.
    /// </summary>
    internal sealed class RoundPlayer
    {
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        private MediaElement _element;
        private InMemoryRandomAccessStream _content;
        private MessageRow _row;

        public RoundPlayer()
        {
            _timer.Tick += (sender, e) => ShowPosition();
        }

        /// <summary>Запускает, ставит на паузу или продолжает.</summary>
        /// <param name="open">Скачивает запись; null — не вышло.</param>
        /// <returns>false — телефон не смог её проиграть.</returns>
        public async Task<bool> ToggleAsync(MessageView view, MessageRow row, Func<Task<Stream>> open)
        {
            if (row == _row)
            {
                if (_element == null)
                    return true; // ещё качается
                if (row.IsPlaying)
                    Pause();
                else
                    Play();
                return true;
            }

            Stop();
            _row = row;
            var file = await open();
            if (row != _row || view.Row != row)
            {
                file?.Dispose();
                if (row == _row)
                    Stop(); // пока качалось, сообщение ушло с экрана
                return true;
            }
            if (file == null)
            {
                Stop();
                return true;
            }
            // Проигрыватель читает запись из другого потока и умеет это только с потоками самой системы.
            _content = new InMemoryRandomAccessStream();
            using (file)
                await RandomAccessStream.CopyAsync(file.AsInputStream(), _content);
            if (row != _row)
                return true;
            _content.Seek(0);

            var result = new TaskCompletionSource<bool>();
            _element = new MediaElement { AutoPlay = false, Stretch = Stretch.UniformToFill, AudioCategory = AudioCategory.Other };
            var element = _element;
            element.MediaOpened += (sender, e) =>
            {
                result.TrySetResult(true);
                if (_element == element)
                    Play();
            };
            element.MediaFailed += (sender, e) =>
            {
                result.TrySetResult(false);
                if (_element == element)
                    Stop();
            };
            element.MediaEnded += (sender, e) =>
            {
                if (_element == element)
                    Stop();
            };
            // Сообщение прокрутили за край экрана или его место заняло другое.
            element.Unloaded += (sender, e) =>
            {
                result.TrySetResult(true);
                if (_element == element)
                    Stop();
            };
            view.ShowVideo(element);
            element.SetSource(_content, "video/mp4");
            return await result.Task;
        }

        public void Stop()
        {
            _timer.Stop();
            var element = _element;
            _element = null;
            if (element != null)
            {
                element.Stop();
                element.ClearValue(MediaElement.SourceProperty);
                (element.Parent as Panel)?.Children.Remove(element);
            }
            _content?.Dispose();
            _content = null;
            if (_row != null)
            {
                _row.IsPlaying = false;
                _row.Played = 0;
            }
            _row = null;
        }

        private void Play()
        {
            _element.Play();
            _timer.Start();
            _row.IsPlaying = true;
        }

        private void Pause()
        {
            _element.Pause();
            _timer.Stop();
            _row.IsPlaying = false;
        }

        private void ShowPosition()
        {
            if (_row != null && _element != null && _row.RoundSeconds > 0)
                _row.Played = Math.Min(1, _element.Position.TotalSeconds / _row.RoundSeconds);
        }
    }
}
