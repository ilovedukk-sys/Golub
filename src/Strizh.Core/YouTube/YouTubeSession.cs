using System;
using System.Collections.Generic;
using System.Net.Http;

namespace Strizh.YouTube
{
    /// <summary>
    /// Сеанс, по которому YouTube узнаёт это приложение и подбирает ленту. К аккаунту Google он не относится. Его надо хранить:
    /// в новом сеансе лента пустая.
    /// </summary>
    public sealed class YouTubeSession
    {
        private readonly object _lock = new object();
        private readonly Dictionary<string, string> _cookies = new Dictionary<string, string>();
        private string _visitor;

        /// <summary>Сеанс изменился, и его пора сохранить. Приходит из любого потока.</summary>
        public event Action Changed;

        /// <summary>Номер посетителя; null, пока YouTube его не выдал.</summary>
        public string Visitor
        {
            get
            {
                lock (_lock)
                    return _visitor;
            }
            internal set
            {
                lock (_lock)
                {
                    if (string.IsNullOrEmpty(value) || value == _visitor)
                        return;
                    _visitor = value;
                }
                Changed?.Invoke();
            }
        }

        public static YouTubeSession Load(string text)
        {
            var session = new YouTubeSession();
            if (string.IsNullOrEmpty(text))
                return session;
            Json saved;
            try
            {
                saved = Json.Parse(text);
            }
            catch (FormatException)
            {
                return session; // файл испорчен: лента начнётся заново
            }
            session._visitor = saved["visitor"].Text;
            foreach (var cookie in saved["cookies"].Items)
                if (cookie["name"].Text != null && cookie["value"].Text != null)
                    session._cookies[cookie["name"].Text] = cookie["value"].Text;
            return session;
        }

        public string Save()
        {
            lock (_lock)
            {
                var cookies = new List<string>();
                foreach (var cookie in _cookies)
                    cookies.Add(Json.Write(Json.Map("name", cookie.Key, "value", cookie.Value)));
                return "{\"visitor\":" + (_visitor == null ? "null" : Json.Write(_visitor)) + ",\"cookies\":[" + string.Join(",", cookies) + "]}";
            }
        }

        internal void AddTo(HttpRequestMessage request)
        {
            string cookies;
            string visitor;
            lock (_lock)
            {
                var pairs = new List<string>();
                foreach (var cookie in _cookies)
                    pairs.Add(cookie.Key + "=" + cookie.Value);
                cookies = string.Join("; ", pairs);
                visitor = _visitor;
            }
            if (cookies.Length > 0)
                request.Headers.TryAddWithoutValidation("Cookie", cookies);
            if (visitor != null)
                request.Headers.TryAddWithoutValidation("X-Goog-Visitor-Id", visitor);
        }

        internal void ReadFrom(HttpResponseMessage response)
        {
            IEnumerable<string> values;
            if (!response.Headers.TryGetValues("Set-Cookie", out values))
                return;
            var isChanged = false;
            lock (_lock)
                foreach (var value in values)
                {
                    var end = value.IndexOf(';');
                    var pair = end < 0 ? value : value.Substring(0, end);
                    var equals = pair.IndexOf('=');
                    if (equals <= 0)
                        continue;
                    var name = pair.Substring(0, equals).Trim();
                    var text = pair.Substring(equals + 1).Trim();
                    string old;
                    if (_cookies.TryGetValue(name, out old) && old == text)
                        continue;
                    if (text.Length == 0)
                        _cookies.Remove(name); // так сервер их стирает
                    else
                        _cookies[name] = text;
                    isChanged = true;
                }
            if (isChanged)
                Changed?.Invoke();
        }
    }
}
