using System;
using System.Collections.Generic;

namespace Strizh.YouTube
{
    /// <summary>Видео в списке.</summary>
    public sealed class VideoItem
    {
        public string Id { get; internal set; }

        public string Title { get; internal set; }

        public string Author { get; internal set; }

        public string ChannelId { get; internal set; }

        /// <summary>Просмотры и когда вышло, на языке запроса.</summary>
        public string Details { get; internal set; }

        /// <summary>Длина, например «12:05»; у эфира — подпись вместо неё.</summary>
        public string Length { get; internal set; }

        /// <summary>Картинка 320×180. JPEG, поэтому телефон покажет её сам.</summary>
        public string Picture
        {
            get { return "https://i.ytimg.com/vi/" + Id + "/mqdefault.jpg"; }
        }
    }

    /// <summary>Часть списка видео.</summary>
    public sealed class Feed
    {
        public IReadOnlyList<VideoItem> Items { get; internal set; }

        /// <summary>Чем запросить продолжение; null, если это конец.</summary>
        public string Next { get; internal set; }
    }

    /// <summary>
    /// Достаёт видео из ответов YouTube. Сейчас карточек две: в поиске старая, в ленте и у похожих новая. Реклама, Shorts и всё
    /// незнакомое пропускаются.
    /// </summary>
    internal static class FeedReader
    {
        private const string TextFields = "(simpleText,runs(text,navigationEndpoint.browseEndpoint.browseId))";

        /// <summary>Поля старой карточки: остальное сервер не пришлёт, и ответ станет меньше в десятки раз.</summary>
        public const string OldCard = "videoRenderer(videoId,title" + TextFields + ",ownerText" + TextFields + ",lengthText" + TextFields
            + ",publishedTimeText" + TextFields + ",shortViewCountText" + TextFields + ",viewCountText" + TextFields + ")";

        /// <summary>Поля новой карточки.</summary>
        public const string NewCard = "lockupViewModel(contentId,contentType,"
            + "contentImage.thumbnailViewModel.overlays.thumbnailBottomOverlayViewModel.badges.thumbnailBadgeViewModel.text,"
            + "metadata.lockupMetadataViewModel(title.content,metadata.contentMetadataViewModel.metadataRows.metadataParts.text"
            + "(content,commandRuns.onTap.innertubeCommand.browseEndpoint.browseId)))";

        public const string Continuation = "continuationItemRenderer.continuationEndpoint.continuationCommand.token";

        /// <param name="items">Список, в котором лежат карточки и продолжение.</param>
        public static Feed Read(params Json[] items)
        {
            var videos = new List<VideoItem>();
            var known = new HashSet<string>();
            string next = null;
            foreach (var list in items)
                foreach (var item in list.Items)
                {
                    next = item["continuationItemRenderer"]["continuationEndpoint"]["continuationCommand"]["token"].Text ?? next;
                    var card = item["richItemRenderer"]["content"];
                    if (!card.Exists)
                        card = item;
                    var video = card["lockupViewModel"].Exists ? ReadNew(card["lockupViewModel"]) : card["videoRenderer"].Exists ? ReadOld(card["videoRenderer"]) : null;
                    if (video != null && known.Add(video.Id))
                        videos.Add(video);
                }
            return new Feed { Items = videos, Next = next };
        }

        private static VideoItem ReadNew(Json card)
        {
            var type = card["contentType"].Text;
            var data = card["metadata"]["lockupMetadataViewModel"];
            var video = new VideoItem { Id = card["contentId"].Text, Title = data["title"]["content"].Text };
            if (type != "LOCKUP_CONTENT_TYPE_VIDEO" || video.Id == null || video.Title == null)
                return null; // плейлист, канал или пустая карточка
            foreach (var overlay in card["contentImage"]["thumbnailViewModel"]["overlays"].Items)
                foreach (var badge in overlay["thumbnailBottomOverlayViewModel"]["badges"].Items)
                    video.Length = badge["thumbnailBadgeViewModel"]["text"].Text ?? video.Length;

            // Первая строка — канал, вторая — просмотры и дата. На странице самого канала первой строки нет.
            var details = new List<string>();
            var rows = data["metadata"]["contentMetadataViewModel"]["metadataRows"].Items;
            for (var i = 0; i < rows.Count; i++)
                foreach (var part in rows[i]["metadataParts"].Items)
                {
                    var text = part["text"]["content"].Text;
                    if (string.IsNullOrEmpty(text))
                        continue;
                    if (i == 0 && rows.Count > 1 && video.Author == null)
                    {
                        video.Author = text;
                        video.ChannelId = part["text"]["commandRuns"][0]["onTap"]["innertubeCommand"]["browseEndpoint"]["browseId"].Text;
                    }
                    else
                        details.Add(text);
                }
            video.Details = string.Join(" · ", details);
            return video;
        }

        private static VideoItem ReadOld(Json card)
        {
            var video = new VideoItem
            {
                Id = card["videoId"].Text,
                Title = TextOf(card["title"]),
                Author = TextOf(card["ownerText"]),
                ChannelId = card["ownerText"]["runs"][0]["navigationEndpoint"]["browseEndpoint"]["browseId"].Text,
                Length = TextOf(card["lengthText"]),
            };
            if (video.Id == null || video.Title == null)
                return null;
            var views = TextOf(card["shortViewCountText"]) ?? TextOf(card["viewCountText"]);
            var date = TextOf(card["publishedTimeText"]);
            video.Details = views != null && date != null ? views + " · " + date : views ?? date;
            return video;
        }

        private static string TextOf(Json text)
        {
            if (text["simpleText"].Text != null)
                return text["simpleText"].Text;
            var result = "";
            foreach (var run in text["runs"].Items)
                result += run["text"].Text;
            return result.Length == 0 ? null : result;
        }
    }
}
