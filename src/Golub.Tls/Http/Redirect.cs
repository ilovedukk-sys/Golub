using System;
using System.Net.Http;

namespace Golub.Tls
{
    /// <summary>Переходы: куда отправляет сервер и что при этом меняется в запросе.</summary>
    internal static class Redirect
    {
        /// <returns>null — переходить некуда или нельзя: ответ нужно отдать как есть.</returns>
        public static Uri TargetOf(HttpRequestMessage request, HttpResponseMessage response)
        {
            switch ((int)response.StatusCode)
            {
                case 301:
                case 302:
                case 303:
                case 307:
                case 308:
                    break;
                default:
                    return null;
            }
            var location = response.Headers.Location;
            if (location == null)
                return null;
            var target = location.IsAbsoluteUri ? location : new Uri(request.RequestUri, location);
            // Переход на http лишил бы запрос защиты, о которой просили.
            if (target.Scheme != "https")
                return null;
            // Часть адреса после «#» серверу не отправляется, но при переходе сохраняется.
            if (target.Fragment.Length == 0 && request.RequestUri.Fragment.Length > 0)
                target = new Uri(target.GetComponents(UriComponents.AbsoluteUri & ~UriComponents.Fragment, UriFormat.UriEscaped) + request.RequestUri.Fragment);
            return target;
        }

        public static void Apply(HttpRequestMessage request, HttpResponseMessage response, Uri target)
        {
            var status = (int)response.StatusCode;
            var isPost = request.Method == HttpMethod.Post;
            if ((status == 303 && request.Method != HttpMethod.Get && request.Method != HttpMethod.Head) || ((status == 301 || status == 302) && isPost))
            {
                request.Method = HttpMethod.Get;
                request.Content = null;
                request.Headers.TransferEncodingChunked = null;
            }
            var old = request.RequestUri;
            if (!string.Equals(old.Host, target.Host, StringComparison.OrdinalIgnoreCase) || old.Port != target.Port)
            {
                // Пропуск к одному серверу не должен достаться другому.
                request.Headers.Authorization = null;
                request.Headers.Remove("Cookie");
                request.Headers.Host = null;
            }
            request.RequestUri = target;
        }
    }
}
