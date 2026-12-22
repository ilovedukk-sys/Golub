using System;

namespace Golub.Client
{
    /// <summary>
    /// Крошечные изображения из photoStrippedSize. Чтобы они занимали меньше места, сервер убирает из них одинаковое
    /// у всех начало файла JPEG: https://core.telegram.org/api/files#stripped-thumbnails
    /// </summary>
    internal static class StrippedJpeg
    {
        private const int HeightPosition = 164;
        private const int WidthPosition = 166;

        // Таблицы квантования и Хаффмана, размер изображения в них нулевой.
        private static readonly byte[] Header = Convert.FromBase64String(
            "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDACgcHiMeGSgjISMtKygwPGRBPDc3PHtYXUlkkYCZlo+AjIqgtObDoKrarYqMyP/L2u71////m8H////6/+b9" +
            "//j/2wBDASstLTw1PHZBQXb4pYyl+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj4+Pj/wAARCAAAAAADASIAAhEB" +
            "AxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS" +
            "0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKz" +
            "tLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgEC" +
            "BAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpj" +
            "ZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6" +
            "/9oADAMBAAIRAxEAPwA=");

        /// <returns>Файл JPEG или null, если формат незнаком.</returns>
        public static byte[] Restore(byte[] stripped)
        {
            if (stripped == null || stripped.Length < 3 || stripped[0] != 1)
                return null;
            var file = new byte[Header.Length + stripped.Length - 3 + 2];
            Buffer.BlockCopy(Header, 0, file, 0, Header.Length);
            file[HeightPosition] = stripped[1];
            file[WidthPosition] = stripped[2];
            Buffer.BlockCopy(stripped, 3, file, Header.Length, stripped.Length - 3);
            file[file.Length - 2] = 0xff;
            file[file.Length - 1] = 0xd9;
            return file;
        }
    }
}
