using System.IO;
using System.Threading.Tasks;

namespace Golub.Client
{
    /// <summary>
    /// Папка для загруженных файлов. Они бывают больше оперативной памяти, поэтому читаются и пишутся потоком.
    /// Папка целиком принадлежит клиенту: незнакомые файлы он удаляет.
    /// </summary>
    public interface IFileStorage
    {
        /// <summary>
        /// Открывает файл для чтения и записи, а если его нет — создаёт пустой. Пока поток не закрыт, этот файл
        /// больше никто не открывает.
        /// </summary>
        Task<Stream> OpenAsync(string name);

        /// <summary>Открывает файл для чтения. Читать один файл могут несколько потоков сразу.</summary>
        /// <returns>null, если файла нет.</returns>
        Task<Stream> OpenReadAsync(string name);

        /// <summary>Переименовывает файл, заменяя существующий.</summary>
        Task MoveAsync(string name, string newName);

        /// <summary>Удаляет файл. Если его нет, ничего не делает.</summary>
        Task DeleteAsync(string name);

        Task<string[]> ListAsync();
    }
}
