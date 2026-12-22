using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Golub.Client;
using Windows.Storage;

namespace Golub.App
{
    /// <summary>Папка внутри данных приложения. Другим приложениям она недоступна, а при удалении приложения стирается.</summary>
    internal sealed class PhoneStorage : IStorage, IFileStorage
    {
        private readonly StorageFolder _folder;

        private PhoneStorage(StorageFolder folder)
        {
            _folder = folder;
        }

        public static async Task<PhoneStorage> OpenFolderAsync(string name)
        {
            return new PhoneStorage(await ApplicationData.Current.LocalFolder
                .CreateFolderAsync(name, CreationCollisionOption.OpenIfExists).AsTask().ConfigureAwait(false));
        }

        public async Task<byte[]> ReadAsync(string name)
        {
            var file = await FindAsync(name).ConfigureAwait(false);
            if (file == null)
                return null;
            var content = await FileIO.ReadBufferAsync(file).AsTask().ConfigureAwait(false);
            return content.ToArray();
        }

        public async Task ReplaceAsync(string name, byte[] data)
        {
            // Сначала новый файл целиком, потом замена: при сбое останется или старый, или новый.
            var file = await _folder.CreateFileAsync(name + ".new", CreationCollisionOption.ReplaceExisting).AsTask().ConfigureAwait(false);
            await WriteAsync(file, 0, data).ConfigureAwait(false);
            await file.RenameAsync(name, NameCollisionOption.ReplaceExisting).AsTask().ConfigureAwait(false);
        }

        public async Task AppendAsync(string name, byte[] data)
        {
            await WriteAsync(await CreateAsync(name).ConfigureAwait(false), null, data).ConfigureAwait(false);
        }

        public async Task<Stream> OpenAsync(string name)
        {
            var file = await CreateAsync(name).ConfigureAwait(false);
            return (await file.OpenAsync(FileAccessMode.ReadWrite).AsTask().ConfigureAwait(false)).AsStream();
        }

        public async Task<Stream> OpenReadAsync(string name)
        {
            var file = await FindAsync(name).ConfigureAwait(false);
            return file == null ? null : (await file.OpenAsync(FileAccessMode.Read).AsTask().ConfigureAwait(false)).AsStreamForRead();
        }

        public async Task MoveAsync(string name, string newName)
        {
            var file = await _folder.GetFileAsync(name).AsTask().ConfigureAwait(false);
            await file.RenameAsync(newName, NameCollisionOption.ReplaceExisting).AsTask().ConfigureAwait(false);
        }

        public async Task DeleteAsync(string name)
        {
            var file = await FindAsync(name).ConfigureAwait(false);
            if (file != null)
                await file.DeleteAsync(StorageDeleteOption.PermanentDelete).AsTask().ConfigureAwait(false);
        }

        public async Task<string[]> ListAsync()
        {
            return (await _folder.GetFilesAsync().AsTask().ConfigureAwait(false)).Select(file => file.Name).ToArray();
        }

        private async Task<StorageFile> CreateAsync(string name)
        {
            return await _folder.CreateFileAsync(name, CreationCollisionOption.OpenIfExists).AsTask().ConfigureAwait(false);
        }

        // Способа спросить, есть ли файл, в Windows Phone 8.1 нет.
        private async Task<StorageFile> FindAsync(string name)
        {
            try
            {
                return await _folder.GetFileAsync(name).AsTask().ConfigureAwait(false);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        }

        /// <param name="position">Откуда писать; null — с конца.</param>
        private static async Task WriteAsync(StorageFile file, ulong? position, byte[] data)
        {
            using (var stream = await file.OpenAsync(FileAccessMode.ReadWrite).AsTask().ConfigureAwait(false))
            {
                stream.Seek(position ?? stream.Size);
                await stream.WriteAsync(data.AsBuffer()).AsTask().ConfigureAwait(false);
                await stream.FlushAsync().AsTask().ConfigureAwait(false);
            }
        }
    }
}
