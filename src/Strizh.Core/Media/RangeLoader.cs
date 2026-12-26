using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Strizh.Media
{
    /// <summary>YouTube больше не отдаёт файл по этой ссылке: она устарела или её сочли подозрительной.</summary>
    public sealed class LinkRefusedException : Exception
    {
        public LinkRefusedException(HttpStatusCode status)
            : base("YouTube не отдаёт видео: ответ " + (int)status)
        {
        }
    }

    /// <summary>Загружает часть файла.</summary>
    internal static class RangeLoader
    {
        private const int Step = 32 * 1024;

        /// <exception cref="LinkRefusedException">Нужна новая ссылка.</exception>
        /// <exception cref="HttpRequestException">Сбой сети: можно повторить.</exception>
        /// <exception cref="IOException">Связь оборвалась посреди загрузки.</exception>
        public static async Task<byte[]> LoadAsync(HttpClient http, MediaFormat format, long offset, int size, CancellationToken cancellation)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, format.Url))
            {
                request.Headers.TryAddWithoutValidation("Range", "bytes=" + offset + "-" + (offset + size - 1));
                if (format.UserAgent != null)
                    request.Headers.TryAddWithoutValidation("User-Agent", format.UserAgent);
                using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false))
                {
                    var status = response.StatusCode;
                    if (status == HttpStatusCode.Forbidden || status == HttpStatusCode.NotFound || status == HttpStatusCode.Gone)
                        throw new LinkRefusedException(status);
                    // Ответ 200 означал бы файл с самого начала, а не ту часть, о которой просили.
                    if (status != HttpStatusCode.PartialContent)
                        throw new HttpRequestException("Сервер видео ответил " + (int)status);

                    var data = new byte[size];
                    var count = 0;
                    using (var body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        while (count < size)
                        {
                            var read = await body.ReadAsync(data, count, Math.Min(Step, size - count), cancellation).ConfigureAwait(false);
                            if (read == 0)
                                throw new IOException("Сервер видео прислал меньше, чем обещал");
                            count += read;
                        }
                    return data;
                }
            }
        }
    }
}
