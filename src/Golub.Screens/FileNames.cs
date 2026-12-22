using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Golub.Client;

namespace Golub.Screens
{
    /// <summary>Имена файлов из чужих сообщений.</summary>
    public static class FileNames
    {
        private const int MaxLength = 100;

        /// <summary>
        /// Безопасное имя для сохранения. Исходное придумал отправитель: в нём могут быть «..\\», двоеточия и другие опасные знаки.
        /// </summary>
        /// <param name="number">Номер сообщения: им файл назовётся, если имени нет.</param>
        public static string Safe(RemoteFile file, int number)
        {
            var name = file.Name?.Split('/', '\\').Last() ?? "";
            name = string.Concat(name.Select(c => char.IsControl(c) || "<>:\"|?*".IndexOf(c) >= 0 ? '_' : c)).Trim().TrimEnd('.', ' ');
            if (name.Trim('.', ' ') == "")
                return number + ExtensionOf(file.MimeType);
            // В Windows эти имена означают устройства, даже с расширением.
            if (Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM\d|LPT\d)\s*(\.|$)", RegexOptions.IgnoreCase))
                name = "_" + name;
            var extension = Path.GetExtension(name);
            return name.Length <= MaxLength || extension.Length > MaxLength / 2 ? name.Substring(0, System.Math.Min(name.Length, MaxLength))
                : name.Substring(0, MaxLength - extension.Length) + extension;
        }

        /// <summary>По этому обозначению получатель поймёт, чем открыть файл.</summary>
        public static string MimeTypeOf(string fileName)
        {
            switch (Path.GetExtension(fileName).ToLowerInvariant())
            {
                case ".jpg":
                case ".jpeg":
                    return "image/jpeg";
                case ".png":
                    return "image/png";
                case ".gif":
                    return "image/gif";
                case ".mp4":
                    return "video/mp4";
                case ".mp3":
                    return "audio/mpeg";
                case ".pdf":
                    return "application/pdf";
                case ".txt":
                    return "text/plain";
                case ".zip":
                    return "application/zip";
                default:
                    return "application/octet-stream";
            }
        }

        private static string ExtensionOf(string mimeType)
        {
            switch (mimeType)
            {
                case "image/jpeg":
                    return ".jpg";
                case "video/mp4":
                    return ".mp4";
                case "audio/ogg":
                    return ".ogg";
                default:
                    return "";
            }
        }
    }
}
