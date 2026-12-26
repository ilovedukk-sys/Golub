using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Strizh.Media;

namespace Strizh.YouTube
{
    /// <summary>Запросы к YouTube без аккаунта: лента, поиск, видео и сообщения о просмотре.</summary>
    public sealed class YouTubeClient
    {
        private const string Api = "https://www.youtube.com/youtubei/v1/";
        private const string WebVersion = "2.20261222.00.00";

        // Слово gzip здесь не для красоты: без него сервер незнакомым программам ответ не сжимает.
        private const string UserAgent = "Mozilla/5.0 (Windows Phone 8.1; ARM; Trident/7.0) Strizh/0.1 gzip";

        private const string GridFields = "(richItemRenderer.content(" + FeedReader.NewCard + "," + FeedReader.OldCard + ")," + FeedReader.Continuation + ")";
        private const string HomeFields = "responseContext.visitorData,contents.twoColumnBrowseResultsRenderer.tabs.tabRenderer.content.richGridRenderer.contents" + GridFields
            + ",onResponseReceivedActions.appendContinuationItemsAction.continuationItems" + GridFields;
        private const string SectionFields = "(itemSectionRenderer.contents." + FeedReader.OldCard + "," + FeedReader.Continuation + ")";
        private const string SearchFields = "responseContext.visitorData,contents.twoColumnSearchResultsRenderer.primaryContents.sectionListRenderer.contents" + SectionFields
            + ",onResponseReceivedCommands.appendContinuationItemsAction.continuationItems" + SectionFields;
        private const string PlayerFields = "playabilityStatus(status,reason),videoDetails(videoId,title,author,lengthSeconds,isLive),"
            + "playbackTracking(videostatsPlaybackUrl.baseUrl,videostatsWatchtimeUrl.baseUrl),streamingData.adaptiveFormats"
            + "(itag,url,mimeType,width,height,fps,bitrate,contentLength,lastModified,indexRange,audioTrack.audioIsDefault,isDrc)";

        private readonly HttpClient _http;
        private readonly string _language;
        private readonly string _region;
        private volatile string _refused; // чьи ссылки не сработали в последний раз

        public YouTubeClient(HttpClient http, YouTubeSession session, string language, string region)
        {
            _http = http;
            Session = session;
            _language = language;
            _region = region;
        }

        public YouTubeSession Session { get; }

        #region Списки

        /// <summary>Персональная лента. В новом сеансе она пустая, пока что-нибудь не посмотрят.</summary>
        /// <param name="next">Продолжение из прошлого ответа или null.</param>
        public async Task<Feed> GetHomeAsync(string next, CancellationToken cancellation)
        {
            var answer = await AskAsync("browse", next == null ? "browseId" : "continuation", next ?? "FEwhat_to_watch", HomeFields, cancellation).ConfigureAwait(false);
            var lists = new List<Json>();
            foreach (var tab in answer["contents"]["twoColumnBrowseResultsRenderer"]["tabs"].Items)
                lists.Add(tab["tabRenderer"]["content"]["richGridRenderer"]["contents"]);
            foreach (var action in answer["onResponseReceivedActions"].Items)
                lists.Add(action["appendContinuationItemsAction"]["continuationItems"]);
            return FeedReader.Read(lists.ToArray());
        }

        public async Task<Feed> SearchAsync(string query, string next, CancellationToken cancellation)
        {
            var answer = await AskAsync("search", next == null ? "query" : "continuation", next ?? query, SearchFields, cancellation).ConfigureAwait(false);
            var sections = new List<Json> { answer["contents"]["twoColumnSearchResultsRenderer"]["primaryContents"]["sectionListRenderer"]["contents"] };
            foreach (var command in answer["onResponseReceivedCommands"].Items)
                sections.Add(command["appendContinuationItemsAction"]["continuationItems"]);
            var lists = new List<Json>();
            foreach (var section in sections)
            {
                lists.Add(section); // здесь продолжение
                foreach (var part in section.Items)
                    lists.Add(part["itemSectionRenderer"]["contents"]);
            }
            return FeedReader.Read(lists.ToArray());
        }

        private async Task<Json> AskAsync(string method, string name, string value, string fields, CancellationToken cancellation)
        {
            var client = Json.Map("clientName", "WEB", "clientVersion", WebVersion, "hl", _language, "gl", _region, "visitorData", Session.Visitor);
            var answer = await PostAsync(method, Json.Map("context", Json.Map("client", client), name, value), 1, WebVersion, UserAgent, fields, Session, cancellation).ConfigureAwait(false);
            Session.Visitor = Session.Visitor ?? answer["responseContext"]["visitorData"].Text;
            return answer;
        }

        #endregion

        #region Видео

        /// <summary>Открывает видео. Если один клиент получил отказ, пробует других.</summary>
        /// <param name="refused">
        /// Клиент, ссылки которого только что не сработали, или null. Его очередь теперь последняя и для следующих видео: чаще всего
        /// отказ касается всего сеанса, и каждое видео начиналось бы с лишнего запроса.
        /// </param>
        /// <exception cref="YouTubeException">Видео закрыто для всех.</exception>
        public async Task<Video> OpenAsync(string id, string refused, CancellationToken cancellation)
        {
            if (Session.Visitor == null)
                Session.Visitor = await CreateVisitorAsync(Session, cancellation).ConfigureAwait(false);
            _refused = refused ?? _refused;
            string reason = null;
            Video tracked = null; // просмотры засчитываются только нашему сеансу
            // Второй круг идёт от имени нового посетителя: проверка «вы не бот» часто относится к сеансу, а не к видео.
            for (var round = 0; round < 2; round++)
            {
                var session = round == 0 ? Session : new YouTubeSession();
                if (round > 0)
                    session.Visitor = await CreateVisitorAsync(session, cancellation).ConfigureAwait(false);
                foreach (var client in Order(_refused))
                {
                    var answer = await AskPlayerAsync(id, client, session, cancellation).ConfigureAwait(false);
                    var video = Read(id, client, answer);
                    if (round == 0 && video.PlaybackUrl != null)
                        tracked = tracked ?? video;
                    if (video.Formats.Count > 0 || video.IsLive)
                    {
                        video.PlaybackUrl = tracked?.PlaybackUrl;
                        video.WatchtimeUrl = tracked?.WatchtimeUrl;
                        return video;
                    }
                    reason = answer["playabilityStatus"]["reason"].Text ?? reason;
                }
            }
            throw new YouTubeException(reason ?? "YouTube не дал ссылок на это видео");
        }

        private static IEnumerable<PlayerClient> Order(string refused)
        {
            foreach (var client in PlayerClient.All)
                if (client.Name != refused)
                    yield return client;
            foreach (var client in PlayerClient.All)
                if (client.Name == refused)
                    yield return client;
        }

        private async Task<Json> AskPlayerAsync(string id, PlayerClient client, YouTubeSession session, CancellationToken cancellation)
        {
            var body = Json.Map("context", Json.Map("client", client.Describe(_language, _region, session.Visitor)), "videoId", id, "contentCheckOk", true, "racyCheckOk", true);
            return await PostAsync("player", body, client.Number, client.Version, client.UserAgent, PlayerFields, session, cancellation).ConfigureAwait(false);
        }

        private static Video Read(string id, PlayerClient client, Json answer)
        {
            var details = answer["videoDetails"];
            var formats = new List<MediaFormat>();
            if (answer["playabilityStatus"]["status"].Text == "OK")
                foreach (var item in answer["streamingData"]["adaptiveFormats"].Items)
                {
                    var type = item["mimeType"].Text ?? "";
                    var isVideo = type.Contains("avc1");
                    var format = new MediaFormat
                    {
                        Itag = (int)item["itag"].Number,
                        Url = item["url"].Text,
                        UserAgent = client.UserAgent,
                        Size = item["contentLength"].Number,
                        HeaderSize = (int)item["indexRange"]["end"].Number + 1,
                        Bitrate = (int)item["bitrate"].Number,
                        IsVideo = isVideo,
                        Width = (int)item["width"].Number,
                        Height = (int)item["height"].Number,
                        FramesPerSecond = (int)item["fps"].Number,
                        Version = item["lastModified"].Text,
                        IsMain = !item["isDrc"].IsTrue && (!item["audioTrack"].Exists || item["audioTrack"]["audioIsDefault"].IsTrue),
                    };
                    // Звук нужен в AAC LC: HE-AAC (mp4a.40.5) телефон может и не сыграть. Длина и оглавление есть у всех готовых видео.
                    if (format.Url != null && format.Size > 0 && format.HeaderSize > 1 && (isVideo || type.Contains("mp4a.40.2")))
                        formats.Add(format);
                }
            return new Video
            {
                Id = id,
                Title = details["title"].Text ?? "",
                Author = details["author"].Text ?? "",
                Length = TimeSpan.FromSeconds(details["lengthSeconds"].Number),
                IsLive = details["isLive"].IsTrue,
                Client = client.Name,
                Formats = formats,
                PlaybackUrl = answer["playbackTracking"]["videostatsPlaybackUrl"]["baseUrl"].Text,
                WatchtimeUrl = answer["playbackTracking"]["videostatsWatchtimeUrl"]["baseUrl"].Text,
            };
        }

        #endregion

        /// <summary>Сообщает YouTube о просмотре.</summary>
        internal async Task ReportAsync(string address, CancellationToken cancellation)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, address))
            {
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                Session.AddTo(request);
                using (var response = await _http.SendAsync(request, cancellation).ConfigureAwait(false))
                    response.EnsureSuccessStatusCode();
            }
        }

        private async Task<string> CreateVisitorAsync(YouTubeSession session, CancellationToken cancellation)
        {
            var client = Json.Map("clientName", "WEB", "clientVersion", WebVersion, "hl", _language, "gl", _region);
            var answer = await PostAsync("visitor_id", Json.Map("context", Json.Map("client", client)), 1, WebVersion, UserAgent, "responseContext.visitorData", session, cancellation)
                .ConfigureAwait(false);
            return answer["responseContext"]["visitorData"].Text;
        }

        private async Task<Json> PostAsync(string method, object body, int client, string version, string userAgent, string fields, YouTubeSession session, CancellationToken cancellation)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, Api + method + "?prettyPrint=false"))
            {
                request.Content = new StringContent(Json.Write(body), Encoding.UTF8, "application/json");
                request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                request.Headers.TryAddWithoutValidation("X-YouTube-Client-Name", client.ToString());
                request.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", version);
                request.Headers.TryAddWithoutValidation("X-Goog-FieldMask", fields);
                session.AddTo(request);
                using (var response = await _http.SendAsync(request, cancellation).ConfigureAwait(false))
                {
                    session.ReadFrom(response);
                    if (!response.IsSuccessStatusCode)
                        throw new HttpRequestException("YouTube ответил " + (int)response.StatusCode + " на запрос " + method);
                    try
                    {
                        return Json.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    }
                    catch (FormatException e)
                    {
                        throw new HttpRequestException("YouTube прислал непонятный ответ на запрос " + method, e);
                    }
                }
            }
        }
    }
}
