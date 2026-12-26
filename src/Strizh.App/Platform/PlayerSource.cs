using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Strizh.Media;
using Strizh.YouTube;
using Windows.Media.Core;
using Windows.Media.MediaProperties;

namespace Strizh.App
{
    /// <summary>Отдаёт проигрывателю телефона кадры и звук, которые загружает приложение.</summary>
    internal sealed class PlayerSource : IDisposable
    {
        private readonly VideoStreams _streams;
        private readonly bool _isAdts;
        private CancellationTokenSource _reading = new CancellationTokenSource();
        private int _frames;

        /// <param name="isAdts">Передавать звук с заголовками ADTS. Если телефон не понимает голый AAC, поймёт этот.</param>
        public PlayerSource(VideoStreams streams, bool isAdts)
        {
            _streams = streams;
            _isAdts = isAdts;
            var picture = streams.Picture.Track;
            var video = VideoEncodingProperties.CreateH264();
            video.Width = (uint)picture.Width;
            video.Height = (uint)picture.Height;
            video.ProfileId = picture.Profile;
            video.Bitrate = (uint)streams.Picture.Format.Bitrate;
            if (streams.Picture.Format.FramesPerSecond > 0)
            {
                video.FrameRate.Numerator = (uint)streams.Picture.Format.FramesPerSecond;
                video.FrameRate.Denominator = 1;
            }
            var sound = streams.Sound.Track;
            var bitrate = (uint)streams.Sound.Format.Bitrate;
            var audio = isAdts ? AudioEncodingProperties.CreateAacAdts((uint)sound.SampleRate, (uint)sound.Channels, bitrate)
                : AudioEncodingProperties.CreateAac((uint)sound.SampleRate, (uint)sound.Channels, bitrate);
            Source = new MediaStreamSource(new VideoStreamDescriptor(video), new AudioStreamDescriptor(audio))
            {
                CanSeek = true,
                Duration = streams.Length,
                BufferTime = TimeSpan.Zero, // запас держим сами
            };
            Source.Starting += OnStarting;
            Source.SampleRequested += OnSampleRequested;
        }

        /// <summary>Загрузка не удалась совсем. Приходит из фонового потока.</summary>
        public event Action<Exception> Failed;

        public MediaStreamSource Source { get; }

        /// <summary>Сколько кадров забрал проигрыватель.</summary>
        public int Frames
        {
            get { return _frames; }
        }

        // Все события приходят из фоновых потоков.
        private void OnStarting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs e)
        {
            var position = e.Request.StartPosition;
            if (position == null)
                return; // продолжение после паузы
            // Те, кто ещё ждёт кадров с прежнего места, новых получить не должны.
            var previous = Interlocked.Exchange(ref _reading, new CancellationTokenSource());
            previous.Cancel();
            try
            {
                e.Request.SetActualStartPosition(_streams.Seek(position.Value));
            }
            catch (ObjectDisposedException)
            {
                // Страницу уже закрыли.
            }
        }

        private void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs e)
        {
            var request = e.Request;
            var isVideo = request.StreamDescriptor is VideoStreamDescriptor;
            var reader = isVideo ? _streams.Picture : _streams.Sound;
            var cancellation = Volatile.Read(ref _reading).Token;
            try
            {
                MediaPacket packet;
                Task wait;
                if (reader.TryRead(out packet, out wait))
                {
                    if (packet != null) // без кадра проигрыватель поймёт, что видео кончилось
                        request.Sample = Create(packet, isVideo);
                    return;
                }
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (Exception error)
            {
                Fail(error);
                return;
            }
            var ignored = WaitAsync(request, request.GetDeferral(), reader, isVideo, cancellation);
        }

        private async Task WaitAsync(MediaStreamSourceSampleRequest request, MediaStreamSourceSampleRequestDeferral deferral, TrackReader reader, bool isVideo, CancellationToken cancellation)
        {
            try
            {
                var packet = await reader.ReadAsync(cancellation).ConfigureAwait(false);
                if (packet != null)
                    request.Sample = Create(packet, isVideo);
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception error)
            {
                Fail(error);
            }
            finally
            {
                deferral.Complete();
            }
        }

        private MediaStreamSample Create(MediaPacket packet, bool isVideo)
        {
            // Данные не копируются: проигрыватель берёт их прямо из загруженного куска.
            var buffer = !isVideo && _isAdts ? packet.ToAdts(_streams.Sound.Track).AsBuffer() : packet.Data.AsBuffer(packet.Offset, packet.Count);
            var sample = MediaStreamSample.CreateFromBuffer(buffer, packet.Time);
            sample.Duration = packet.Duration;
            sample.KeyFrame = packet.IsKey;
            if (isVideo)
                Interlocked.Increment(ref _frames);
            return sample;
        }

        private void Fail(Exception error)
        {
            Failed?.Invoke(error);
            Source.NotifyError(MediaStreamSourceErrorStatus.Other);
        }

        public void Dispose()
        {
            Volatile.Read(ref _reading).Cancel();
            _streams.Dispose();
        }
    }
}
