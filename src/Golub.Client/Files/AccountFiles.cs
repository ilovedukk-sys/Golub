using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.MTProto;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Client
{
    /// <summary>Файлы аккаунта: скачанные, и вложения неотправленных сообщений.</summary>
    internal sealed class AccountFiles
    {
        private const int CopySize = 1 << 16;

        private readonly object _sync;
        private readonly Database _database;
        private readonly ApiConnection _api;
        private readonly FileStore _store;
        private readonly FileCache _cache;
        private readonly Peers _peers;
        private readonly History _history;
        private readonly Outgoing _outgoing;
        private readonly Downloads _downloads;

        public AccountFiles(object sync, Database database, ApiConnection api, FileStore store, long limit, Peers peers, History history,
            Outgoing outgoing, ClientEvents events, ICrypto crypto)
        {
            _sync = sync;
            _database = database;
            _api = api;
            _store = store;
            _cache = new FileCache(database, limit);
            _peers = peers;
            _history = history;
            _outgoing = outgoing;
            _downloads = new Downloads(sync, api, store, _cache, Locate, RefreshAsync, TrimAsync);
            Uploads = new Uploads(sync, api, store, outgoing, events, crypto);
            store.IsKnown = IsKnown;
            outgoing.Removed += OnOutgoingRemoved;
        }

        public Uploads Uploads { get; }

        /// <summary>Сколько байт занимают скачанные файлы. Вызывать под общей блокировкой.</summary>
        public long Size
        {
            get { return _cache.Size; }
        }

        /// <summary>Файл уже скачан. Вызывать под общей блокировкой.</summary>
        public bool IsLoaded(RemoteFile file)
        {
            return file.Content != null || _cache.IsComplete(file.Key);
        }

        public Task<Stream> OpenAsync(RemoteFile file, IProgress<long> progress, CancellationToken cancellation)
        {
            return _downloads.OpenAsync(file, progress, cancellation);
        }

        /// <summary>Удаляет скачанное, кроме того, что загружается прямо сейчас.</summary>
        public Task ClearAsync()
        {
            return TrimAsync(0);
        }

        /// <summary>Сохраняет копию вложения. Пока сообщения с ним нет в очереди, файл нужно держать занятым.</summary>
        /// <returns>Размер файла.</returns>
        public async Task<long> CopyAsync(Stream content, string name, CancellationToken cancellation)
        {
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _api.Closed))
            using (var copy = await _store.OpenAsync(name).ConfigureAwait(false))
            {
                await content.CopyToAsync(copy, CopySize, linked.Token).ConfigureAwait(false);
                await copy.FlushAsync(linked.Token).ConfigureAwait(false);
                return copy.Length;
            }
        }

        private bool IsKnown(string name)
        {
            return _cache.Names.Contains(name) || _outgoing.WithFiles().Any(m => m.FileName == name);
        }

        private Task TrimAsync()
        {
            return TrimAsync(null);
        }

        private async Task TrimAsync(long? limit)
        {
            string[] names;
            lock (_sync)
                names = _cache.TakeExcess(key => _store.IsBusy(key.Name), limit).Select(key => key.Name).ToArray();
            foreach (var name in names)
                await _store.DeleteAsync(name).ConfigureAwait(false);
        }

        private InputFileLocationBase Locate(RemoteFile file)
        {
            var peer = file.Kind == RemoteFileKind.PeerPhoto ? _peers.InputPeer(file.Chat) : null;
            if (file.Kind == RemoteFileKind.PeerPhoto && peer == null)
                throw new InvalidOperationException("Неизвестный собеседник " + file.Chat);
            return file.Location(peer);
        }

        // Пропуск действует недолго. Новый приходит вместе с сообщением, в котором лежит файл:
        // https://core.telegram.org/api/file-references
        private async Task<bool> RefreshAsync(RemoteFile file)
        {
            var id = new InputMessageBase[] { new InputMessageID { Id = file.MessageId } };
            InputChannelBase channel;
            lock (_sync)
                channel = file.Chat.IsChannel ? _peers.InputChannel(file.Chat) : null;
            if (file.MessageId == 0 || file.Chat.IsChannel && channel == null)
                return false;
            var answer = channel != null
                ? await _api.CallAsync(new ChannelsGetMessages { Channel = channel, Id = id }).ConfigureAwait(false)
                : await _api.CallAsync(new MessagesGetMessages { Id = id }).ConfigureAwait(false);
            var messages = (answer as MessagesMessages)?.Messages ?? (answer as MessagesMessagesSlice)?.Messages ??
                           (answer as MessagesChannelMessages)?.Messages;
            var message = messages?.FirstOrDefault(m => m.Id() == file.MessageId) as Message;
            lock (_sync)
            {
                _api.Closed.ThrowIfCancellationRequested();
                if (message == null || !file.Refresh(message))
                    return false;
                // Сам ответ мог устареть, поэтому из него берётся только вложение.
                var known = _history.Get(file.Chat, file.MessageId) as Message;
                if (known != null && RemoteFile.HaveSameFile(known, message))
                {
                    known.Media = message.Media;
                    _history.Replace(file.Chat, known);
                }
                return true;
            }
        }

        private void OnOutgoingRemoved(OutgoingMessage message, MessageBase sent)
        {
            if (message.File == null)
                return;
            // Документ дошёл без изменений, и его копия станет скачанным файлом. Фото сервер пережимает, оно уже другое.
            var file = message.File.IsPhoto ? null : RemoteFile.Of(sent);
            var usage = file != null && file.Size == message.File.Size && !_cache.IsComplete(file.Key) ? _store.Use(message.FileName) : null;
            _api.Run(async () =>
            {
                // Если приложение закроют раньше, чем запись попадёт на диск, сообщение вернётся в очередь и копия ещё понадобится.
                await _database.FlushAsync().ConfigureAwait(false);
                if (usage != null)
                    using (usage)
                        await KeepAsync(message.FileName, file).ConfigureAwait(false);
                else
                    await Uploads.ForgetAsync(message).ConfigureAwait(false);
            });
        }

        private async Task KeepAsync(string name, RemoteFile file)
        {
            using (_store.Use(file.Key.Name))
            {
                await _store.MoveAsync(name, file.Key.Name).ConfigureAwait(false);
                lock (_sync)
                {
                    _api.Closed.ThrowIfCancellationRequested();
                    _cache.Set(file.Key, file.Size, true);
                }
                await TrimAsync().ConfigureAwait(false);
            }
        }
    }
}
