using System.Threading.Tasks;

namespace Golub.Client
{
    /// <summary>
    /// Папка с файлами. На телефоне это LocalFolder приложения. Методы для одного файла вызываются по очереди.
    /// </summary>
    public interface IStorage
    {
        /// <returns>null, если файла нет.</returns>
        Task<byte[]> ReadAsync(string name);

        /// <summary>
        /// Заменяет файл целиком. После сбоя на диске должен остаться или старый файл, или новый:
        /// нужно записать данные рядом и затем переименовать.
        /// </summary>
        Task ReplaceAsync(string name, byte[] data);

        /// <summary>Дописывает в конец. Недописанный из-за сбоя хвост допустим: он распознаётся при чтении.</summary>
        Task AppendAsync(string name, byte[] data);
    }
}
