using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Golub.Client;
using Windows.Security.Cryptography.DataProtection;

namespace Golub.App
{
    /// <summary>Шифрует файлы ключом, который телефон хранит сам: скопированный с него файл никто не прочтёт.</summary>
    internal sealed class ProtectedStorage : IStorage
    {
        private readonly IStorage _storage;

        public ProtectedStorage(IStorage storage)
        {
            _storage = storage;
        }

        public async Task<byte[]> ReadAsync(string name)
        {
            var data = await _storage.ReadAsync(name).ConfigureAwait(false);
            if (data == null || data.Length == 0)
                return null;
            try
            {
                return (await new DataProtectionProvider().UnprotectAsync(data.AsBuffer()).AsTask().ConfigureAwait(false)).ToArray();
            }
            catch (Exception)
            {
                return null; // файл повреждён или перенесён с другого телефона; без ключей нужно просто войти заново
            }
        }

        public async Task ReplaceAsync(string name, byte[] data)
        {
            var hidden = await new DataProtectionProvider("LOCAL=user").ProtectAsync(data.AsBuffer()).AsTask().ConfigureAwait(false);
            await _storage.ReplaceAsync(name, hidden.ToArray()).ConfigureAwait(false);
        }

        public Task AppendAsync(string name, byte[] data)
        {
            throw new NotSupportedException("Зашифрованный файл можно только заменить целиком");
        }
    }
}
