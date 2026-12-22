using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Golub.Client
{
    /// <summary>
    /// Папка файлов. Открытие, переименование и удаление идут по очереди: иначе вытеснение из кэша могло бы удалить файл,
    /// который как раз открывают. Файл, который больше не нужен и никем не занят, удаляется.
    /// </summary>
    internal sealed class FileStore
    {
        private readonly object _sync;
        private readonly IFileStorage _storage;
        private readonly ClientEvents _events;
        private readonly SemaphoreSlim _disk = new SemaphoreSlim(1);
        private readonly Dictionary<string, int> _busy = new Dictionary<string, int>();

        /// <param name="sync">Общая блокировка.</param>
        public FileStore(object sync, IFileStorage storage, ClientEvents events)
        {
            _sync = sync;
            _storage = storage;
            _events = events;
        }

        /// <summary>Нужен ли файл. Вызывается под общей блокировкой; null — вход не выполнен и не нужен никакой.</summary>
        public Func<string, bool> IsKnown { get; set; }

        /// <summary>Вызывать под общей блокировкой.</summary>
        public bool IsBusy(string name)
        {
            return _busy.ContainsKey(name);
        }

        /// <summary>До вызова Dispose файл не удалят.</summary>
        public IDisposable Use(string name)
        {
            lock (_sync)
            {
                int count;
                _busy.TryGetValue(name, out count);
                _busy[name] = count + 1;
            }
            return new Usage(this, name);
        }

        public Task<Stream> OpenAsync(string name)
        {
            return WithDiskAsync(() => _storage.OpenAsync(name));
        }

        /// <returns>null, если файла нет.</returns>
        public Task<Stream> OpenReadAsync(string name)
        {
            return WithDiskAsync(() => _storage.OpenReadAsync(name));
        }

        public Task MoveAsync(string name, string newName)
        {
            return WithDiskAsync(async () =>
            {
                await _storage.MoveAsync(name, newName).ConfigureAwait(false);
                return true;
            });
        }

        /// <summary>
        /// Удаляет файл, если он не нужен и не занят. Неудача не страшна: оставшееся уберёт <see cref="CleanAsync"/>.
        /// </summary>
        public async Task DeleteAsync(string name)
        {
            try
            {
                await WithDiskAsync(async () =>
                {
                    // Проверка здесь, в очереди к диску: кто займёт файл позже, тот и откроет его после удаления.
                    lock (_sync)
                        if (IsBusy(name) || IsKnown?.Invoke(name) == true)
                            return false;
                    await _storage.DeleteAsync(name).ConfigureAwait(false);
                    return true;
                }).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _events.RaiseFailed(e); // например, файл ещё открыт для просмотра
            }
        }

        /// <summary>Удаляет ненужные файлы: приложение могло закрыться посреди загрузки или выхода из аккаунта.</summary>
        public async Task CleanAsync()
        {
            string[] names;
            try
            {
                names = await WithDiskAsync(() => _storage.ListAsync()).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _events.RaiseFailed(e);
                return;
            }
            foreach (var name in names)
                await DeleteAsync(name).ConfigureAwait(false);
        }

        private async Task<T> WithDiskAsync<T>(Func<Task<T>> work)
        {
            await _disk.WaitAsync().ConfigureAwait(false);
            try
            {
                return await work().ConfigureAwait(false);
            }
            finally
            {
                _disk.Release();
            }
        }

        private void Release(string name)
        {
            lock (_sync)
            {
                if (--_busy[name] > 0)
                    return;
                _busy.Remove(name);
                if (IsKnown?.Invoke(name) == true)
                    return;
            }
            var ignored = DeleteAsync(name);
        }

        private sealed class Usage : IDisposable
        {
            private readonly FileStore _store;
            private string _name;

            public Usage(FileStore store, string name)
            {
                _store = store;
                _name = name;
            }

            public void Dispose()
            {
                var name = Interlocked.Exchange(ref _name, null);
                if (name != null)
                    _store.Release(name);
            }
        }
    }
}
