using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Security.Cryptography.DataProtection;
using Windows.Storage;

namespace Strizh.App
{
    /// <summary>Файл, зашифрованный ключом, который телефон хранит сам: скопированный с телефона, он бесполезен.</summary>
    internal sealed class SecretFile
    {
        private readonly SemaphoreSlim _writing = new SemaphoreSlim(1);
        private readonly string _name;

        public SecretFile(string name)
        {
            _name = name;
        }

        /// <returns>null, если файла нет или прочесть его нельзя.</returns>
        public async Task<string> ReadAsync()
        {
            try
            {
                var file = await ApplicationData.Current.LocalFolder.GetFileAsync(_name).AsTask().ConfigureAwait(false);
                var hidden = await FileIO.ReadBufferAsync(file).AsTask().ConfigureAwait(false);
                var data = (await new DataProtectionProvider().UnprotectAsync(hidden).AsTask().ConfigureAwait(false)).ToArray();
                return Encoding.UTF8.GetString(data, 0, data.Length);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <param name="text">null стирает файл.</param>
        public async Task WriteAsync(string text)
        {
            await _writing.WaitAsync().ConfigureAwait(false);
            try
            {
                var folder = ApplicationData.Current.LocalFolder;
                if (text == null)
                {
                    try
                    {
                        await (await folder.GetFileAsync(_name).AsTask().ConfigureAwait(false)).DeleteAsync().AsTask().ConfigureAwait(false);
                    }
                    catch (FileNotFoundException)
                    {
                    }
                    return;
                }
                var hidden = await new DataProtectionProvider("LOCAL=user").ProtectAsync(Encoding.UTF8.GetBytes(text).AsBuffer()).AsTask().ConfigureAwait(false);
                // Сначала новый файл целиком, потом замена: при сбое останется или старый, или новый.
                var file = await folder.CreateFileAsync(_name + ".new", CreationCollisionOption.ReplaceExisting).AsTask().ConfigureAwait(false);
                await FileIO.WriteBufferAsync(file, hidden).AsTask().ConfigureAwait(false);
                await file.RenameAsync(_name, NameCollisionOption.ReplaceExisting).AsTask().ConfigureAwait(false);
            }
            finally
            {
                _writing.Release();
            }
        }
    }
}
