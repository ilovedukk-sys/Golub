using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Strizh.Media
{
    /// <summary>
    /// Загружает дорожку с запасом и отдаёт её по кадру. Обрыв связи пережидает, а если ссылка перестала работать, просит новую
    /// и продолжает с того же места. Методы можно вызывать из любых потоков, но читать — только из одного.
    /// </summary>
    public sealed class TrackReader : IDisposable
    {
        // Запас ограничен и временем, и памятью: у приложения на телефоне с 512 МБ её всего 185 МБ.
        private static readonly TimeSpan MaxAhead = TimeSpan.FromSeconds(40);
        private const int MaxBytes = 10 * 1024 * 1024;

        // Столько раз подряд можно не получить кусок. Паузы растут до 8 секунд, всего выходит около минуты.
        private const int MaxFailures = 10;
        private const int MaxRefusals = 3;

        private readonly object _lock = new object();
        private readonly HttpClient _http;
        private readonly Func<MediaFormat, CancellationToken, Task<MediaFormat>> _renew;
        private readonly Func<int, TimeSpan> _pause;
        private readonly Queue<MediaPacket> _packets = new Queue<MediaPacket>();
        private MediaFormat _format;
        private Segment[] _segments;
        private CancellationTokenSource _loading;
        private TaskCompletionSource<bool> _changed = new TaskCompletionSource<bool>();
        private Exception _error;
        private bool _isLoaded;
        private bool _isDisposed;
        private long _bytes; // в очереди
        private TimeSpan _bufferedUntil;
        private long _loadedBytes;
        private TimeSpan _loadTime;

        /// <param name="renew">Даёт новую ссылку взамен той, что не работает.</param>
        /// <param name="pause">Сколько ждать после неудачи с этим номером; null — обычные паузы.</param>
        public TrackReader(HttpClient http, MediaFormat format, Func<MediaFormat, CancellationToken, Task<MediaFormat>> renew, Func<int, TimeSpan> pause = null)
        {
            _http = http;
            _format = format;
            _renew = renew;
            _pause = pause ?? (failure => TimeSpan.FromSeconds(Math.Min(8, 1 << Math.Min(failure, 3))));
        }

        /// <summary>Описание дорожки. Есть после OpenAsync.</summary>
        public Track Track { get; private set; }

        public MediaFormat Format
        {
            get { return _format; }
        }

        public TimeSpan Length { get; private set; }

        /// <summary>До какого места видео уже загружено.</summary>
        public TimeSpan BufferedUntil
        {
            get
            {
                lock (_lock)
                    return _bufferedUntil;
            }
        }

        /// <summary>Сколько раз пришлось брать новую ссылку.</summary>
        public int Renewals { get; private set; }

        /// <summary>Сколько раз загрузка срывалась из-за сети.</summary>
        public int Failures { get; private set; }

        /// <summary>Скорость загрузки в байтах в секунду, без пауз между кусками.</summary>
        public double Speed
        {
            get
            {
                lock (_lock)
                    return _loadTime > TimeSpan.Zero ? _loadedBytes / _loadTime.TotalSeconds : 0;
            }
        }

        /// <summary>Загружает начало файла. Кадры пойдут после Seek.</summary>
        public async Task OpenAsync(CancellationToken cancellation)
        {
            await LoadHeaderAsync(cancellation).ConfigureAwait(false);
            var last = _segments[_segments.Length - 1];
            Length = last.Start + last.Duration;
        }

        /// <summary>Переходит к месту и начинает загрузку с него.</summary>
        /// <param name="isExact">Отдавать только то, что идёт с этого места. Для видео нельзя: кадр не раскодируется без предыдущих.</param>
        /// <returns>С какого места на самом деле пойдут данные: у видео это начало куска.</returns>
        public TimeSpan Seek(TimeSpan position, bool isExact)
        {
            int index;
            CancellationTokenSource loading;
            CancellationTokenSource previous;
            TaskCompletionSource<bool> changed;
            lock (_lock)
            {
                if (_isDisposed)
                    throw new ObjectDisposedException(nameof(TrackReader));
                index = FindSegment(_segments, position);
                previous = _loading;
                _loading = loading = new CancellationTokenSource();
                _packets.Clear();
                _bytes = 0;
                _error = null;
                _isLoaded = false;
                _bufferedUntil = _segments[index].Start;
                changed = Change();
            }
            previous?.Cancel();
            changed.TrySetResult(true);
            var from = isExact ? position : _segments[index].Start;
            var ignored = Task.Run(() => LoadAllAsync(index, isExact ? position : TimeSpan.MinValue, loading));
            return from;
        }

        /// <summary>Следующий кадр. Если он ещё не загружен, ждёт.</summary>
        /// <returns>null, если дорожка кончилась.</returns>
        /// <exception cref="Exception">Загрузить не вышло, и повторы не помогли.</exception>
        public async Task<MediaPacket> ReadAsync(CancellationToken cancellation)
        {
            while (true)
            {
                Task wait;
                MediaPacket packet;
                if (TryRead(out packet, out wait))
                    return packet;
                using (var canceled = new CancellationTokenSource())
                using (cancellation.Register(canceled.Cancel))
                    await Task.WhenAny(wait, Task.Delay(-1, canceled.Token)).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
            }
        }

        /// <summary>То же без ожидания: почти всегда кадр уже есть.</summary>
        /// <param name="wait">Чего ждать, если кадра пока нет.</param>
        public bool TryRead(out MediaPacket packet, out Task wait)
        {
            TaskCompletionSource<bool> changed;
            lock (_lock)
            {
                packet = null;
                wait = _changed.Task;
                if (_isDisposed)
                    throw new ObjectDisposedException(nameof(TrackReader));
                if (_packets.Count == 0)
                {
                    if (_error != null)
                        throw _error;
                    return _isLoaded;
                }
                packet = _packets.Dequeue();
                _bytes -= packet.Count;
                changed = Change();
            }
            changed.TrySetResult(true); // место в запасе освободилось
            return true;
        }

        public void Dispose()
        {
            CancellationTokenSource loading;
            TaskCompletionSource<bool> changed;
            lock (_lock)
            {
                if (_isDisposed)
                    return;
                _isDisposed = true;
                loading = _loading;
                _packets.Clear();
                changed = Change();
            }
            loading?.Cancel();
            changed.TrySetResult(true);
        }

        // Возвращает прежнее ожидание. Завершать его надо уже вне блокировки: продолжения выполнятся сразу же.
        private TaskCompletionSource<bool> Change()
        {
            var changed = _changed;
            _changed = new TaskCompletionSource<bool>();
            return changed;
        }

        #region Загрузка

        private async Task LoadAllAsync(int index, TimeSpan from, CancellationTokenSource loading)
        {
            var cancellation = loading.Token;
            try
            {
                for (; index < _segments.Length; index++)
                {
                    await WaitForRoomAsync(loading).ConfigureAwait(false);
                    var segment = _segments[index];
                    var data = await LoadAsync(() => _segments[index], cancellation).ConfigureAwait(false);
                    var packets = Mp4.ReadSegment(Track, data);
                    if (packets.Count == 0)
                        throw new FormatException("В куске видео нет кадров");
                    Add(loading, packets, from, segment.Start + segment.Duration);
                }
                Finish(loading, null);
            }
            catch (Exception e)
            {
                if (!cancellation.IsCancellationRequested)
                    Finish(loading, e);
            }
        }

        private async Task WaitForRoomAsync(CancellationTokenSource loading)
        {
            while (true)
            {
                Task wait;
                lock (_lock)
                {
                    loading.Token.ThrowIfCancellationRequested();
                    if (_packets.Count == 0 || (_bytes < MaxBytes && _bufferedUntil - _packets.Peek().Time < MaxAhead))
                        return;
                    wait = _changed.Task;
                }
                await wait.ConfigureAwait(false);
            }
        }

        private void Add(CancellationTokenSource loading, List<MediaPacket> packets, TimeSpan from, TimeSpan end)
        {
            TaskCompletionSource<bool> changed;
            lock (_lock)
            {
                if (loading != _loading || _isDisposed)
                    return; // пока кусок загружался, видео перемотали
                foreach (var packet in packets)
                    if (packet.Time + packet.Duration > from)
                    {
                        _packets.Enqueue(packet);
                        _bytes += packet.Count;
                    }
                _bufferedUntil = end;
                changed = Change();
            }
            changed.TrySetResult(true);
        }

        private void Finish(CancellationTokenSource loading, Exception error)
        {
            TaskCompletionSource<bool> changed;
            lock (_lock)
            {
                if (loading != _loading)
                    return;
                _error = error;
                _isLoaded = error == null;
                changed = Change();
            }
            changed.TrySetResult(true);
        }

        private async Task LoadHeaderAsync(CancellationToken cancellation)
        {
            var format = _format;
            Segment[] segments;
            var data = await LoadAsync(() => new Segment { Offset = 0, Size = _format.HeaderSize }, cancellation).ConfigureAwait(false);
            var track = Mp4.ReadHeader(data, out segments);
            foreach (var segment in segments)
                if (segment.Size <= 0 || segment.Offset + segment.Size > format.Size)
                    throw new FormatException("Оглавление видео не сходится с размером файла");
            Track = track;
            _segments = segments;
        }

        /// <summary>Загружает кусок, сколько бы попыток и ссылок на это ни ушло.</summary>
        /// <param name="find">Где кусок лежит. Спрашивается перед каждой попыткой: по новой ссылке может оказаться другой файл.</param>
        private async Task<byte[]> LoadAsync(Func<Segment> find, CancellationToken cancellation)
        {
            var failures = 0;
            var refusals = 0;
            while (true)
            {
                Exception error;
                var format = _format;
                var segment = find();
                try
                {
                    var watch = Stopwatch.StartNew();
                    var data = await RangeLoader.LoadAsync(_http, format, segment.Offset, segment.Size, cancellation).ConfigureAwait(false);
                    lock (_lock)
                    {
                        _loadedBytes += data.Length;
                        _loadTime += watch.Elapsed;
                    }
                    return data;
                }
                catch (LinkRefusedException e)
                {
                    if (++refusals > MaxRefusals)
                        throw;
                    error = e;
                }
                catch (Exception e) when (IsNetwork(e) && !cancellation.IsCancellationRequested)
                {
                    Failures++;
                    if (++failures >= MaxFailures)
                        throw;
                    error = e;
                }
                if (error is LinkRefusedException)
                    try
                    {
                        await RenewAsync(format, cancellation).ConfigureAwait(false);
                        continue;
                    }
                    catch (Exception e) when (IsNetwork(e) && !cancellation.IsCancellationRequested)
                    {
                        if (++failures >= MaxFailures)
                            throw;
                    }
                await Task.Delay(_pause(failures), cancellation).ConfigureAwait(false);
            }
        }

        private async Task RenewAsync(MediaFormat refused, CancellationToken cancellation)
        {
            var format = await _renew(refused, cancellation).ConfigureAwait(false);
            Renewals++;
            _format = format;
            // Обычно это тот же файл на другом сервере. Если автор успел его заменить, прежнее оглавление уже не подходит, а место
            // в новом пришлось бы искать по времени: такое видео проще открыть заново.
            if (_segments != null && (format.Size != refused.Size || format.Version != refused.Version))
                throw new FormatException("Видео изменилось, пока его смотрели");
        }

        // Отмена без нашей просьбы — это истёкшее время HttpClient.
        private static bool IsNetwork(Exception e)
        {
            return e is HttpRequestException || e is IOException || e is OperationCanceledException;
        }

        #endregion

        private static int FindSegment(Segment[] segments, TimeSpan position)
        {
            var low = 0;
            var high = segments.Length - 1;
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (segments[middle].Start <= position)
                    low = middle;
                else
                    high = middle - 1;
            }
            return low;
        }
    }
}
