using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Golub.MTProto;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Client
{
    /// <summary>
    /// Скачивание файлов: https://core.telegram.org/api/files#downloading-files. Части запрашиваются по нескольку сразу,
    /// а записываются строго по порядку, поэтому прерванная загрузка продолжается с того места, где файл кончился.
    /// </summary>
    internal sealed class Downloads
    {
        private const int PartSize = 1 << 17;

        /// <summary>Сколько частей одного файла запрашивать сразу.</summary>
        private const int Window = 4;

        private const long LargeSize = 20 << 20;
        private const int MaxSmall = 4;
        private const int MaxLarge = 1;

        private readonly object _sync;
        private readonly ApiConnection _api;
        private readonly FileStore _store;
        private readonly FileCache _cache;
        private readonly Func<RemoteFile, InputFileLocationBase> _locate;
        private readonly Func<RemoteFile, Task<bool>> _refresh;
        private readonly Func<Task> _trim;
        private readonly SemaphoreSlim _smallSlots = new SemaphoreSlim(MaxSmall);
        private readonly SemaphoreSlim _largeSlots = new SemaphoreSlim(MaxLarge);
        private readonly Dictionary<FileKey, Download> _active = new Dictionary<FileKey, Download>();

        /// <param name="locate">Адрес файла для запроса. Вызывается под общей блокировкой.</param>
        /// <param name="refresh">Обновляет устаревший пропуск к файлу; false — файла в сообщении больше нет.</param>
        /// <param name="trim">Освобождает место после загрузки.</param>
        public Downloads(object sync, ApiConnection api, FileStore store, FileCache cache, Func<RemoteFile, InputFileLocationBase> locate,
            Func<RemoteFile, Task<bool>> refresh, Func<Task> trim)
        {
            _sync = sync;
            _api = api;
            _store = store;
            _cache = cache;
            _locate = locate;
            _refresh = refresh;
            _trim = trim;
        }

        /// <summary>Скачивает файл, если его ещё нет, и открывает. Одновременные вызовы ждут одной загрузки.</summary>
        /// <param name="progress">Получает число скачанных байт.</param>
        public async Task<Stream> OpenAsync(RemoteFile file, IProgress<long> progress, CancellationToken cancellation)
        {
            if (file.Content != null)
                return new MemoryStream(file.Content, false);
            using (_store.Use(file.Key.Name))
            {
                while (true)
                {
                    await LoadAsync(file, progress, cancellation).ConfigureAwait(false);
                    var stream = await _store.OpenReadAsync(file.Key.Name).ConfigureAwait(false);
                    lock (_sync)
                    {
                        if (stream?.Length == _cache.LoadedOf(file.Key))
                        {
                            _cache.Touch(file.Key);
                            return stream;
                        }
                        // Файл стёрли или испортили без нашего ведома, например при очистке памяти телефона.
                        _cache.Remove(file.Key);
                    }
                    stream?.Dispose();
                }
            }
        }

        private async Task LoadAsync(RemoteFile file, IProgress<long> progress, CancellationToken cancellation)
        {
            Download download;
            lock (_sync)
            {
                if (_cache.IsComplete(file.Key))
                    return;
                Download previous;
                if (!_active.TryGetValue(file.Key, out previous) || previous.IsAbandoned)
                {
                    download = new Download(file, _api.Closed);
                    download.Task = Task.Run(() => RunAsync(download, previous));
                    _active[file.Key] = download;
                }
                else
                {
                    download = previous;
                }
                download.Waiting++;
                if (progress != null)
                    download.Progress += progress.Report;
            }
            try
            {
                await Task.WhenAny(download.Task, Task.Delay(Timeout.Infinite, cancellation)).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                await download.Task.ConfigureAwait(false);
            }
            finally
            {
                lock (_sync)
                {
                    if (progress != null)
                        download.Progress -= progress.Report;
                    if (--download.Waiting == 0)
                        download.Abandon(); // начало файла остаётся на диске: продолжить можно позже
                }
            }
        }

        private async Task RunAsync(Download download, Download previous)
        {
            try
            {
                // Прошлая загрузка этого файла отменена, но ещё может дописывать последнюю часть.
                if (previous != null)
                    await Task.WhenAny(previous.Task).ConfigureAwait(false);
                using (_store.Use(download.File.Key.Name))
                {
                    var slots = download.File.Size > LargeSize ? _largeSlots : _smallSlots;
                    await slots.WaitAsync(download.Cancellation).ConfigureAwait(false);
                    try
                    {
                        await DownloadAsync(download).ConfigureAwait(false);
                    }
                    finally
                    {
                        slots.Release();
                    }
                    await _trim().ConfigureAwait(false);
                }
            }
            finally
            {
                lock (_sync)
                {
                    Download current;
                    if (_active.TryGetValue(download.File.Key, out current) && current == download)
                        _active.Remove(download.File.Key);
                }
            }
        }

        private async Task DownloadAsync(Download download)
        {
            var file = download.File;
            long loaded;
            lock (_sync)
            {
                download.Cancellation.ThrowIfCancellationRequested();
                loaded = _cache.LoadedOf(file.Key);
                _cache.Set(file.Key, loaded, false);
            }
            using (var stream = await _store.OpenAsync(file.Key.Name).ConfigureAwait(false))
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(download.Cancellation))
            {
                loaded = Math.Min(loaded, stream.Length) / PartSize * PartSize;
                stream.SetLength(loaded);
                stream.Position = loaded;
                var parts = new Queue<Task<byte[]>>();
                try
                {
                    var next = loaded;
                    var isEnd = false;
                    while (!isEnd)
                    {
                        // Без размера неизвестно, есть ли следующая часть, поэтому тогда части идут по одной.
                        while (parts.Count == 0 || parts.Count < Window && next < file.Size)
                        {
                            parts.Enqueue(LoadPartAsync(download, next, stop.Token));
                            next += PartSize;
                        }
                        var part = await parts.Dequeue().ConfigureAwait(false);
                        isEnd = part.Length < PartSize || file.Size != 0 && loaded + part.Length >= file.Size;
                        await stream.WriteAsync(part, 0, part.Length, stop.Token).ConfigureAwait(false);
                        await stream.FlushAsync(stop.Token).ConfigureAwait(false);
                        loaded += part.Length;
                        // Размер миниатюр сервер иногда указывает неточно, а документ должен прийти целиком.
                        if (isEnd && loaded != file.Size && file.Kind == RemoteFileKind.Document && file.Type == "")
                            throw new IOException("Сервер прислал " + loaded + " байт вместо " + file.Size);
                        lock (_sync)
                        {
                            stop.Token.ThrowIfCancellationRequested(); // после выхода из аккаунта записывать уже нечего и некуда
                            _cache.Set(file.Key, loaded, isEnd);
                            download.Report(loaded);
                        }
                    }
                }
                finally
                {
                    stop.Cancel();
                    // Ответы на лишние запросы никому не нужны, как и их ошибки.
                    await Task.WhenAny(Task.WhenAll(parts)).ConfigureAwait(false);
                }
            }
        }

        private async Task<byte[]> LoadPartAsync(Download download, long offset, CancellationToken cancellation)
        {
            var file = download.File;
            var refreshes = 0;
            while (true)
            {
                byte[] reference;
                var dc = file.Dc;
                var request = new UploadGetFile { Offset = offset, Limit = PartSize };
                lock (_sync)
                {
                    reference = file.Reference;
                    request.Location = _locate(file);
                }
                try
                {
                    var answer = await _api.CallFileAsync(dc, request, cancellation).ConfigureAwait(false);
                    var part = answer as UploadFile;
                    if (part == null)
                        throw new NotSupportedException("Файл раздаёт CDN, а приложение не объявляло, что умеет им пользоваться");
                    return part.Bytes;
                }
                catch (RpcException e)
                {
                    if (e.Type == "FILE_MIGRATE" && e.Parameter != dc)
                    {
                        file.Dc = e.Parameter;
                        continue;
                    }
                    if (!e.Type.StartsWith("FILE_REFERENCE_", StringComparison.Ordinal) || ++refreshes > 2 ||
                        !await RefreshAsync(download, reference).ConfigureAwait(false))
                        throw;
                }
            }
        }

        // Части загружаются одновременно, и отказ получат сразу несколько, а обновить пропуск нужно один раз.
        private Task<bool> RefreshAsync(Download download, byte[] failed)
        {
            lock (_sync)
            {
                if (download.File.Reference != failed)
                    return Task.FromResult(true);
                if (download.Refreshing == null || download.Refreshing.IsCompleted)
                    download.Refreshing = _refresh(download.File);
                return download.Refreshing;
            }
        }

        private sealed class Download
        {
            private readonly CancellationTokenSource _cancellation;

            public readonly RemoteFile File;
            public Task Task;
            public Task<bool> Refreshing;

            /// <summary>Сколько вызовов ждут этот файл.</summary>
            public int Waiting;

            public Download(RemoteFile file, CancellationToken closed)
            {
                File = file;
                _cancellation = CancellationTokenSource.CreateLinkedTokenSource(closed);
                Cancellation = _cancellation.Token;
            }

            public event Action<long> Progress;

            public CancellationToken Cancellation { get; }

            public bool IsAbandoned
            {
                get { return Cancellation.IsCancellationRequested; }
            }

            public void Abandon()
            {
                _cancellation.Cancel();
            }

            public void Report(long loaded)
            {
                Progress?.Invoke(loaded);
            }
        }
    }
}
