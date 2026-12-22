using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Golub.MTProto;
using Golub.TL;
using Golub.TL.Api.Methods;

namespace Golub.Client
{
    /// <summary>
    /// Загрузка вложений на сервер: https://core.telegram.org/api/files#uploading-files. Само сообщение отправляется
    /// отдельно, когда на сервере окажутся все части.
    /// </summary>
    internal sealed class Uploads
    {
        /// <summary>Сколько частей отправлять сразу.</summary>
        private const int Window = 4;

        private const int MaxFiles = 2;

        private readonly object _sync;
        private readonly ApiConnection _api;
        private readonly FileStore _store;
        private readonly Outgoing _outgoing;
        private readonly ClientEvents _events;
        private readonly ICrypto _crypto;
        private readonly SemaphoreSlim _slots = new SemaphoreSlim(MaxFiles);
        private readonly Dictionary<long, Upload> _active = new Dictionary<long, Upload>();

        public Uploads(object sync, ApiConnection api, FileStore store, Outgoing outgoing, ClientEvents events, ICrypto crypto)
        {
            _sync = sync;
            _api = api;
            _store = store;
            _outgoing = outgoing;
            _events = events;
            _crypto = crypto;
        }

        /// <summary>Все части на сервере, сообщение можно отправлять. Вызывается под общей блокировкой.</summary>
        public event Action<OutgoingMessage> Uploaded;

        /// <summary>Загрузить не удалось. Вызывается под общей блокировкой.</summary>
        public event Action<OutgoingMessage, string> Failed;

        /// <summary>Начинает или продолжает загрузку. Вызывать под общей блокировкой.</summary>
        public void Start(OutgoingMessage message)
        {
            if (_active.ContainsKey(message.RandomId))
                return;
            var upload = new Upload(_api.Closed);
            _active.Add(message.RandomId, upload);
            upload.Task = Task.Run(() => RunAsync(message, upload.Stop.Token));
        }

        /// <summary>Сервер потерял части: загружает файл заново. Вызывать под общей блокировкой.</summary>
        public void Restart(OutgoingMessage message)
        {
            message.File.Start(_crypto.RandomInt64());
            _outgoing.Save(message);
            Start(message);
        }

        /// <summary>Прекращает загрузку и удаляет копию файла. Сообщения в очереди уже быть не должно.</summary>
        public Task ForgetAsync(OutgoingMessage message)
        {
            lock (_sync)
            {
                Upload upload;
                if (_active.TryGetValue(message.RandomId, out upload))
                    upload.Stop.Cancel();
            }
            return _store.DeleteAsync(message.FileName); // если загрузка ещё не закончилась, файл удалится после неё
        }

        // Исключений не бросает: о неудаче сообщает Failed.
        private async Task RunAsync(OutgoingMessage message, CancellationToken cancellation)
        {
            string error = null;
            try
            {
                await _slots.WaitAsync(cancellation).ConfigureAwait(false);
                try
                {
                    using (_store.Use(message.FileName))
                    using (var stream = await _store.OpenReadAsync(message.FileName).ConfigureAwait(false))
                    {
                        if (stream?.Length != message.File.Size)
                            throw new IOException("Копия файла пропала");
                        await UploadAsync(message, stream, cancellation).ConfigureAwait(false);
                    }
                }
                finally
                {
                    _slots.Release();
                }
            }
            catch (OperationCanceledException)
            {
                // Сообщение убрали из очереди, вышли из аккаунта или закрыли клиент.
            }
            catch (Exception e)
            {
                error = (e as RpcException)?.Error ?? e.Message;
            }
            lock (_sync)
            {
                _active.Remove(message.RandomId);
                if (cancellation.IsCancellationRequested)
                    return;
                if (error == null)
                    Uploaded?.Invoke(message);
                else
                    Failed?.Invoke(message, error);
            }
        }

        private async Task UploadAsync(OutgoingMessage message, Stream stream, CancellationToken cancellation)
        {
            var file = message.File;
            int next;
            lock (_sync)
            {
                if (file.FileId == 0)
                    file.Start(_crypto.RandomInt64());
                next = file.UploadedParts;
            }
            stream.Position = (long)next * file.PartSize;
            var parts = new Queue<Task>();
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                try
                {
                    while (next < file.Parts || parts.Count > 0)
                    {
                        while (next < file.Parts && parts.Count < Window)
                        {
                            var bytes = await ReadPartAsync(stream, file, next, stop.Token).ConfigureAwait(false);
                            parts.Enqueue(SavePartAsync(file, next, bytes, stop.Token));
                            next++;
                        }
                        await parts.Dequeue().ConfigureAwait(false);
                        lock (_sync)
                        {
                            stop.Token.ThrowIfCancellationRequested();
                            file.UploadedParts++;
                            _outgoing.Save(message);
                            _events.RaiseOutgoing(message);
                        }
                    }
                }
                finally
                {
                    stop.Cancel();
                    await Task.WhenAny(Task.WhenAll(parts)).ConfigureAwait(false);
                }
            }
        }

        private static async Task<byte[]> ReadPartAsync(Stream stream, OutgoingFile file, int part, CancellationToken cancellation)
        {
            var bytes = new byte[(int)Math.Min(file.PartSize, file.Size - (long)part * file.PartSize)];
            for (var read = 0; read < bytes.Length;)
            {
                var count = await stream.ReadAsync(bytes, read, bytes.Length - read, cancellation).ConfigureAwait(false);
                if (count == 0)
                    throw new EndOfStreamException();
                read += count;
            }
            return bytes;
        }

        private async Task SavePartAsync(OutgoingFile file, int part, byte[] bytes, CancellationToken cancellation)
        {
            var request = file.IsBig
                ? (TLMethod<bool>)new UploadSaveBigFilePart { FileId = file.FileId, FilePart = part, FileTotalParts = file.Parts, Bytes = bytes }
                : new UploadSaveFilePart { FileId = file.FileId, FilePart = part, Bytes = bytes };
            if (!await _api.CallFileAsync(_api.HomeDc, request, cancellation).ConfigureAwait(false))
                throw new IOException("Сервер не принял часть файла");
        }

        private sealed class Upload
        {
            public readonly CancellationTokenSource Stop;
            public Task Task;

            public Upload(CancellationToken closed)
            {
                Stop = CancellationTokenSource.CreateLinkedTokenSource(closed);
            }
        }
    }
}
