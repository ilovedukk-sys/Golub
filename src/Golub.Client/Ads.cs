using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Client
{
    /// <summary>Официальная реклама Telegram в канале. Показывать её там обязывает пункт 3.3 условий API, о чатах с ботами в нём не сказано.</summary>
    public sealed class ChatAd
    {
        internal ChatAd(PeerId chat, SponsoredMessage source)
        {
            Source = source;
            Content = new Message { PeerId = chat.ToPeer(), MessageValue = source.Message, Entities = source.Entities, Media = source.Media };
            Photo = source.Photo == null ? null
                : RemoteFile.PreviewOf(new Message { PeerId = chat.ToPeer(), MessageValue = "", Media = new MessageMediaPhoto { Photo = source.Photo } }, PhotoSide);
        }

        // Хватит для круга рядом с заголовком.
        private const int PhotoSide = 150;

        /// <summary>Заголовок, адрес, надпись на кнопке и пояснения — как их прислал сервер.</summary>
        public SponsoredMessage Source { get; }

        /// <summary>Текст и вложение в виде обычного сообщения. Номера у него нет.</summary>
        public Message Content { get; }

        /// <summary>Круглое фото рекламодателя или null.</summary>
        public RemoteFile Photo { get; }
    }

    /// <summary>
    /// Загружает рекламу и сообщает о показах и нажатиях. Показывать её обязывают условия API:
    /// https://core.telegram.org/api/sponsored-messages
    /// </summary>
    internal sealed class Ads
    {
        // Срок из правил: чаще спрашивать нельзя.
        private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

        private readonly object _sync;
        private readonly ApiConnection _api;
        private readonly Peers _peers;
        private readonly UpdateHandler _handler;
        private readonly Dictionary<PeerId, Entry> _known = new Dictionary<PeerId, Entry>();
        private readonly HashSet<string> _seen = new HashSet<string>();

        public Ads(object sync, ApiConnection api, Peers peers, UpdateHandler handler)
        {
            _sync = sync;
            _api = api;
            _peers = peers;
            _handler = handler;
        }

        /// <returns>null, если здесь рекламы не бывает или сейчас её нет.</returns>
        public async Task<ChatAd> GetAsync(PeerId chat, CancellationToken cancellation)
        {
            Entry entry;
            lock (_sync)
            {
                var hasAds = (_peers.Group(chat) as Channel)?.Broadcast == true;
                var peer = hasAds ? _peers.InputPeer(chat) : null;
                if (peer == null)
                    return null;
                if (!_known.TryGetValue(chat, out entry) || DateTime.UtcNow - entry.Asked > Lifetime || entry.Loading.IsFaulted || entry.Loading.IsCanceled)
                    _known[chat] = entry = new Entry { Asked = DateTime.UtcNow, Loading = LoadAsync(chat, peer) };
            }
            await Task.WhenAny(entry.Loading, Task.Delay(Timeout.Infinite, cancellation)).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            return await entry.Loading.ConfigureAwait(false);
        }

        private async Task<ChatAd> LoadAsync(PeerId chat, InputPeerBase peer)
        {
            var answer = await _api.CallAsync(new MessagesGetSponsoredMessages { Peer = peer }).ConfigureAwait(false) as MessagesSponsoredMessages;
            var first = answer?.Messages.FirstOrDefault();
            if (first == null)
                return null;
            lock (_sync)
            {
                _api.Closed.ThrowIfCancellationRequested();
                _handler.MergePeers(answer.Users, answer.Chats);
            }
            return new ChatAd(chat, first);
        }

        /// <summary>Весь текст рекламы побывал на экране. Повторные показы той же рекламы не считаются.</summary>
        public Task SeenAsync(ChatAd ad)
        {
            lock (_sync)
                if (!_seen.Add(Convert.ToBase64String(ad.Source.RandomId)))
                    return Task.FromResult(true);
            return _api.CallAsync(new MessagesViewSponsoredMessage { RandomId = ad.Source.RandomId });
        }

        /// <param name="isMedia">Нажали на вложение, а не на кнопку или ссылку.</param>
        public Task ClickedAsync(ChatAd ad, bool isMedia)
        {
            return _api.CallAsync(new MessagesClickSponsoredMessage { RandomId = ad.Source.RandomId, Media = isMedia });
        }

        /// <param name="option">Выбранная причина; пусто — сначала спросить, какие они бывают.</param>
        public async Task<ChannelsSponsoredMessageReportResultBase> ReportAsync(PeerId chat, ChatAd ad, byte[] option, CancellationToken cancellation)
        {
            var result = await _api.CallAsync(new MessagesReportSponsoredMessage { RandomId = ad.Source.RandomId, Option = option }, cancellation).ConfigureAwait(false);
            if (!(result is ChannelsSponsoredMessageReportResultChooseOption))
                lock (_sync)
                    _known[chat] = new Entry { Asked = DateTime.UtcNow, Loading = Task.FromResult<ChatAd>(null) }; // эту рекламу больше не показываем
            return result;
        }

        private sealed class Entry
        {
            public DateTime Asked;
            public Task<ChatAd> Loading;
        }
    }
}
