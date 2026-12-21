using System.IO;
using System.IO.Compression;
using Golub.TL;

namespace Golub.MTProto
{
    internal static class Gzip
    {
        // Небольшой архив может распаковаться в гигабайты.
        private const int MaxSize = 1 << 24;

        public static byte[] Unpack(byte[] packed)
        {
            try
            {
                using (var input = new GZipStream(new MemoryStream(packed), CompressionMode.Decompress))
                using (var output = new MemoryStream())
                {
                    var buffer = new byte[8192];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (output.Length + read > MaxSize)
                            throw new TLException("Распакованный ответ больше 16 МБ");
                        output.Write(buffer, 0, read);
                    }
                    return output.ToArray();
                }
            }
            catch (InvalidDataException e)
            {
                throw new TLException("Повреждённые данные gzip: " + e.Message);
            }
        }
    }
}
