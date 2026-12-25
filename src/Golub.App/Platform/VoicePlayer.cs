using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Golub.Media;
using Golub.Screens;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Golub.App
{
    /// <summary>
    /// Проигрывает голосовые. Формат Ogg Opus система не знает, поэтому звук раскодирует приложение и отдаёт его
    /// проигрывателю небольшими кусками.
    /// </summary>
    internal sealed class VoicePlayer
    {
        // Кусок в пятую часть секунды: реже спрашивают — меньше накладных расходов.
        private const int SamplesInPiece = OggOpusReader.Rate / 5;

        private readonly object _lock = new object();
        private readonly MediaElement _element;
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        private MessageRow _row;
        private OggOpusReader _reader;
        private TimeSpan _length;

        public VoicePlayer(MediaElement element)
        {
            _element = element;
            _element.MediaEnded += (sender, e) => Stop();
            _element.MediaFailed += (sender, e) => Stop();
            _timer.Tick += (sender, e) => ShowPosition();
        }

        /// <summary>Запускает, ставит на паузу или продолжает.</summary>
        /// <param name="open">Скачивает запись; null — не вышло.</param>
        /// <param name="share">С какого места, от 0 до 1; null — с прежнего.</param>
        public async Task ToggleAsync(MessageRow row, double? share, Func<Task<Stream>> open)
        {
            if (row == _row)
            {
                if (_reader == null)
                    return; // ещё качается
                if (share != null)
                {
                    var place = Math.Max(0, Math.Min(1, share.Value));
                    _element.Position = TimeSpan.FromSeconds(_length.TotalSeconds * place);
                    row.Played = place; // на паузе положение никто не обновляет
                }
                else if (row.IsPlaying)
                    Pause();
                else
                    Play();
                return;
            }

            Stop();
            _row = row;
            var file = await open();
            if (row != _row)
            {
                file?.Dispose();
                return; // пока качалось, включили другое или вышли из чата
            }
            if (file == null)
            {
                Stop();
                return;
            }
            var content = new MemoryStream();
            using (file)
                await file.CopyToAsync(content);
            content.Position = 0;
            OggOpusReader reader;
            try
            {
                reader = new OggOpusReader(content, new OggOpusOptions { Mono = true, AcceptDamaged = true });
            }
            catch (MediaFormatException)
            {
                Stop();
                return;
            }
            _length = TimeSpan.FromSeconds(Math.Max(1, row.VoiceSeconds));
            lock (_lock)
                _reader = reader;
            _element.SetMediaStreamSource(CreateSource(reader));
            Play();
        }

        public void Stop()
        {
            _timer.Stop();
            _element.Stop();
            _element.ClearValue(MediaElement.SourceProperty);
            if (_row != null)
            {
                _row.IsPlaying = false;
                _row.Played = 0;
            }
            _row = null;
            lock (_lock)
                _reader = null;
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
            if (_row != null)
                _row.Played = Math.Min(1, _element.Position.TotalSeconds / _length.TotalSeconds);
        }

        private MediaStreamSource CreateSource(OggOpusReader reader)
        {
            var source = new MediaStreamSource(new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(OggOpusReader.Rate, 1, 16)))
            {
                CanSeek = true,
                Duration = _length,
            };
            // Оба события приходят из фоновых потоков.
            source.Starting += (sender, e) =>
            {
                var position = e.Request.StartPosition;
                if (position == null)
                    return; // продолжение после паузы
                lock (_lock)
                    reader.Seek(position.Value);
                e.Request.SetActualStartPosition(position.Value);
            };
            source.SampleRequested += (sender, e) =>
            {
                lock (_lock)
                {
                    if (reader != _reader)
                        return;
                    var start = reader.Position;
                    var piece = new MemoryStream();
                    while (piece.Length < SamplesInPiece * 2)
                    {
                        var samples = reader.Read();
                        if (samples == null)
                            break;
                        var bytes = new byte[samples.Length * 2];
                        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
                        piece.Write(bytes, 0, bytes.Length);
                    }
                    if (piece.Length == 0)
                        return; // без куска проигрыватель поймёт, что запись кончилась
                    var sample = MediaStreamSample.CreateFromBuffer(piece.ToArray().AsBuffer(), start);
                    sample.Duration = reader.Position - start;
                    e.Request.Sample = sample;
                }
            };
            return source;
        }
    }
}
