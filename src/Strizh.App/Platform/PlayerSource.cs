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
    /// <summary>В каком виде отдавать видео проигрывателю. Если не подошёл один, проба переходит к следующему.</summary>
    internal enum PlayerMode
    {
        /// <summary>Видео и голый AAC.</summary>
        Normal,

        /// <summary>Видео и AAC с заголовками ADTS.</summary>
        Adts,

        /// <summary>Одно видео: если пошло оно, значит, дело в звуке.</summary>
        PictureOnly,

        /// <summary>Один звук: если пошёл он, значит, дело в видео.</summary>
        SoundOnly,
    }

    /// <summary>Отдаёт проигрывателю телефона кадры и звук, которые загружает приложение.</summary>
    internal sealed class PlayerSource : IDisposable
    {
        private readonly VideoStreams _streams;
        private readonly PlayerMode _mode;
        private CancellationTokenSource _reading = new CancellationTokenSource();
        private int _isFresh = 1; // загрузка с начала уже идёт, и перематывать на него незачем
        private int _frames;

        public PlayerSource(VideoStreams streams, PlayerMode mode)
        {
            _streams = streams;
            _mode = mode;
            var picture = new VideoStreamDescriptor(DescribePicture(streams.Picture));
            var sound = new AudioStreamDescriptor(DescribeSound(streams.Sound, mode == PlayerMode.Adts));
            Source = new MediaStreamSource(mode == PlayerMode.SoundOnly ? (IMediaStreamDescriptor)sound : picture)
            {
                CanSeek = true,
                Duration = streams.Length,
                BufferTime = TimeSpan.Zero, // запас держим сами
            };
            if (mode == PlayerMode.Normal || mode == PlayerMode.Adts)
                Source.AddStreamDescriptor(sound);
            Source.Starting += OnStarting;
            Source.SampleRequested += OnSampleRequested;
            streams.Seek(TimeSpan.Zero);
        }

        private static VideoEncodingProperties DescribePicture(TrackReader reader)
        {
            var result = VideoEncodingProperties.CreateH264();
            result.Width = (uint)reader.Track.Width;
            result.Height = (uint)reader.Track.Height;
            result.ProfileId = reader.Track.Profile;
            result.Bitrate = (uint)reader.Format.Bitrate;
            if (reader.Format.FramesPerSecond > 0)
            {
                result.FrameRate.Numerator = (uint)reader.Format.FramesPerSecond;
                result.FrameRate.Denominator = 1;
            }
            return result;
        }

        private static AudioEncodingProperties DescribeSound(TrackReader reader, bool isAdts)
        {
            var rate = (uint)reader.Track.SampleRate;
            var channels = (uint)reader.Track.Channels;
            var bitrate = (uint)reader.Format.Bitrate;
            return isAdts ? AudioEncodingProperties.CreateAacAdts(rate, channels, bitrate) : AudioEncodingProperties.CreateAac(rate, channels, bitrate);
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
            if (Interlocked.Exchange(ref _isFresh, 0) == 1 && position.Value == TimeSpan.Zero)
            {
                e.Request.SetActualStartPosition(TimeSpan.Zero);
                return;
            }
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
            var buffer = !isVideo && _mode == PlayerMode.Adts ? packet.ToAdts(_streams.Sound.Track).AsBuffer() : packet.Data.AsBuffer(packet.Offset, packet.Count);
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
