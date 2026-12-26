using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Strizh.Google
{
    /// <summary>Google отказал. Текст можно показать на экране.</summary>
    public sealed class GoogleException : Exception
    {
        public GoogleException(string error, string message)
            : base(message)
        {
            Error = error;
        }

        /// <summary>Причина, как её назвал Google, например access_denied.</summary>
        public string Error { get; }
    }

    /// <summary>Код, который надо ввести на другом устройстве.</summary>
    public sealed class DeviceCode
    {
        /// <summary>Что ввести.</summary>
        public string UserCode { get; internal set; }

        /// <summary>Где ввести.</summary>
        public string Address { get; internal set; }

        /// <summary>Сколько код действует.</summary>
        public TimeSpan Lifetime { get; internal set; }

        internal string Code { get; set; }

        internal TimeSpan Interval { get; set; }
    }

    /// <summary>Канал, на который подписан пользователь.</summary>
    public sealed class Subscription
    {
        public string ChannelId { get; internal set; }

        public string Title { get; internal set; }

        public string Picture { get; internal set; }
    }

    /// <summary>
    /// Вход в аккаунт Google по коду и официальный YouTube Data API. Пароль сюда не попадает. Хранить нужно только RefreshToken, и
    /// хранить зашифрованным: он открывает YouTube этого человека.
    /// </summary>
    public sealed class GoogleAccount
    {
        private const string Scope = "https://www.googleapis.com/auth/youtube";
        private const string Api = "https://www.googleapis.com/youtube/v3/";

        private readonly HttpClient _http;
        private readonly string _clientId;
        private readonly string _clientSecret;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;
        private string _accessToken;
        private DateTime _expires;

        /// <param name="clientId">Ключ типа «TVs and Limited Input devices» из Google Cloud.</param>
        /// <param name="refreshToken">Сохранённый вход или null.</param>
        /// <param name="delay">Чем ждать; null — Task.Delay.</param>
        public GoogleAccount(HttpClient http, string clientId, string clientSecret, string refreshToken, Func<TimeSpan, CancellationToken, Task> delay = null)
        {
            _http = http;
            _clientId = clientId;
            _clientSecret = clientSecret;
            RefreshToken = refreshToken;
            _delay = delay ?? Task.Delay;
        }

        public string RefreshToken { get; private set; }

        public bool IsSignedIn
        {
            get { return RefreshToken != null; }
        }

        #region Вход

        public async Task<DeviceCode> StartAsync(CancellationToken cancellation)
        {
            var answer = await PostAsync("https://oauth2.googleapis.com/device/code", cancellation, "client_id", _clientId, "scope", Scope).ConfigureAwait(false);
            ThrowIfRefused(answer);
            return new DeviceCode
            {
                Code = answer["device_code"].Text,
                UserCode = answer["user_code"].Text,
                Address = answer["verification_url"].Text ?? "https://www.google.com/device",
                Lifetime = TimeSpan.FromSeconds(Math.Max(60, answer["expires_in"].Number)),
                Interval = TimeSpan.FromSeconds(Math.Max(5, answer["interval"].Number)),
            };
        }

        /// <summary>Ждёт, пока код введут на другом устройстве.</summary>
        /// <exception cref="GoogleException">Человек отказал, код устарел или ключ приложения не подошёл.</exception>
        public async Task FinishAsync(DeviceCode code, CancellationToken cancellation)
        {
            var interval = code.Interval;
            while (true)
            {
                await _delay(interval, cancellation).ConfigureAwait(false);
                Json answer;
                try
                {
                    answer = await PostAsync("https://oauth2.googleapis.com/token", cancellation, "client_id", _clientId, "client_secret", _clientSecret,
                        "device_code", code.Code, "grant_type", "urn:ietf:params:oauth:grant-type:device_code").ConfigureAwait(false);
                }
                catch (HttpRequestException)
                {
                    continue; // связь пропала; когда код устареет, об этом скажет сам Google
                }
                var error = answer["error"].Text;
                if (error == "slow_down")
                    interval += TimeSpan.FromSeconds(5);
                else if (error != "authorization_pending")
                {
                    ThrowIfRefused(answer);
                    if (answer["refresh_token"].Text == null)
                        throw new GoogleException("no_refresh_token", "Google не дал постоянного доступа");
                    RefreshToken = answer["refresh_token"].Text;
                    Remember(answer);
                    return;
                }
            }
        }

        /// <summary>Забывает вход и просит Google его отозвать.</summary>
        public async Task SignOutAsync(CancellationToken cancellation)
        {
            var token = RefreshToken;
            RefreshToken = _accessToken = null;
            if (token == null)
                return;
            try
            {
                await PostAsync("https://oauth2.googleapis.com/revoke", cancellation, "token", token).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                // На телефоне входа уже нет. Отозвать доступ можно и в настройках аккаунта Google.
            }
        }

        private async Task<string> GetAccessTokenAsync(CancellationToken cancellation)
        {
            if (_accessToken != null && DateTime.UtcNow < _expires)
                return _accessToken;
            if (RefreshToken == null)
                throw new GoogleException("signed_out", "Нужно войти в аккаунт Google");
            var answer = await PostAsync("https://oauth2.googleapis.com/token", cancellation, "client_id", _clientId, "client_secret", _clientSecret,
                "refresh_token", RefreshToken, "grant_type", "refresh_token").ConfigureAwait(false);
            if (answer["error"].Text == "invalid_grant")
                RefreshToken = null; // доступ отозван или истёк: войти придётся заново
            ThrowIfRefused(answer);
            Remember(answer);
            return _accessToken;
        }

        private void Remember(Json answer)
        {
            _accessToken = answer["access_token"].Text;
            _expires = DateTime.UtcNow.AddSeconds(answer["expires_in"].Number - 60);
        }

        #endregion

        /// <summary>Все подписки по алфавиту.</summary>
        public async Task<IReadOnlyList<Subscription>> GetSubscriptionsAsync(CancellationToken cancellation)
        {
            var result = new List<Subscription>();
            string page = null;
            do
            {
                var answer = await GetAsync("subscriptions?part=snippet&mine=true&maxResults=50&order=alphabetical"
                    + "&fields=nextPageToken,items(snippet(title,resourceId/channelId,thumbnails/default/url))" + (page == null ? "" : "&pageToken=" + Uri.EscapeDataString(page)), cancellation)
                    .ConfigureAwait(false);
                foreach (var item in answer["items"].Items)
                    result.Add(new Subscription
                    {
                        ChannelId = item["snippet"]["resourceId"]["channelId"].Text,
                        Title = item["snippet"]["title"].Text,
                        Picture = item["snippet"]["thumbnails"]["default"]["url"].Text,
                    });
                page = answer["nextPageToken"].Text;
            }
            while (page != null);
            return result;
        }

        private async Task<Json> GetAsync(string address, CancellationToken cancellation)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, Api + address))
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + await GetAccessTokenAsync(cancellation).ConfigureAwait(false));
                var answer = await SendAsync(request, cancellation).ConfigureAwait(false);
                if (answer["error"].Exists)
                {
                    var reason = answer["error"]["errors"][0]["reason"].Text;
                    throw new GoogleException(reason, reason == "quotaExceeded" ? "На сегодня лимит запросов к YouTube исчерпан"
                        : reason == "accessNotConfigured" ? "В проекте Google Cloud не включён YouTube Data API v3"
                        : answer["error"]["message"].Text ?? "Google отказал");
                }
                return answer;
            }
        }

        private async Task<Json> PostAsync(string address, CancellationToken cancellation, params string[] pairs)
        {
            var fields = new List<KeyValuePair<string, string>>();
            for (var i = 0; i < pairs.Length; i += 2)
                fields.Add(new KeyValuePair<string, string>(pairs[i], pairs[i + 1]));
            using (var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new FormUrlEncodedContent(fields) })
                return await SendAsync(request, cancellation).ConfigureAwait(false);
        }

        // Отказы Google описывает в самом ответе, поэтому он читается при любом коде.
        private async Task<Json> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            using (var response = await _http.SendAsync(request, cancellation).ConfigureAwait(false))
            {
                var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                try
                {
                    return Json.Parse(text.Length == 0 ? "{}" : text);
                }
                catch (FormatException e)
                {
                    throw new HttpRequestException("Google прислал непонятный ответ с кодом " + (int)response.StatusCode, e);
                }
            }
        }

        private static void ThrowIfRefused(Json answer)
        {
            var error = answer["error"].Text;
            if (error != null)
                throw new GoogleException(error, error == "access_denied" ? "Вы не дали приложению доступ"
                    : error == "expired_token" ? "Код устарел: запросите новый"
                    : error == "invalid_client" || error == "unauthorized_client" ? "Ключ Google не подошёл: нужен тип «TVs and Limited Input devices»"
                    : error == "invalid_grant" ? "Доступ отозван: войдите ещё раз"
                    : answer["error_description"].Text ?? error);
        }
    }
}
