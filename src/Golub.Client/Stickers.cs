using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Client
{
    /// <summary>Стикер, который можно отправить.</summary>
    public sealed class Sticker
    {
        private readonly InputStickerSetBase _set;

        internal Sticker(Document document)
        {
            var attribute = document.Attributes.OfType<DocumentAttributeSticker>().FirstOrDefault();
            _set = attribute?.Stickerset ?? new InputStickerSetEmpty();
            Emoji = attribute?.Alt ?? "";
            Picture = RemoteFile.OfSticker(new Message { PeerId = new PeerUser(), MessageValue = "", Media = new MessageMediaDocument { Document = document } });
            Address = AddressOf(document);
        }

        private Sticker(InputStickerSetBase set, string emoji, InputDocument address)
        {
            _set = set;
            Emoji = emoji;
            Address = address;
        }

        /// <summary>Какому эмодзи он соответствует.</summary>
        public string Emoji { get; }

        /// <summary>Неподвижная картинка. У движущихся стикеров это их уменьшенный первый кадр; null — картинки нет.</summary>
        public RemoteFile Picture { get; }

        internal InputDocument Address { get; private set; }

        /// <summary>Пропуск к стикеру устарел, и его уже брали заново: второй раз пробовать незачем.</summary>
        internal bool IsRefreshed { get; private set; }

        internal InputStickerSetBase Set
        {
            get { return _set; }
        }

        internal void Refresh(IEnumerable<Document> documents)
        {
            IsRefreshed = true;
            var fresh = documents.FirstOrDefault(document => document.Id == Address.Id);
            if (fresh != null)
                Address = AddressOf(fresh);
        }

        internal static Sticker Read(TLReader r)
        {
            return new Sticker(InputStickerSetBase.Read(r), r.ReadString(), (InputDocument)InputDocumentBase.Read(r));
        }

        internal void Write(TLWriter w)
        {
            w.WriteObject(_set, "set");
            w.WriteString(Emoji, "emoji");
            w.WriteObject(Address, "address");
        }

        private static InputDocument AddressOf(Document document)
        {
            return new InputDocument { Id = document.Id, AccessHash = document.AccessHash, FileReference = document.FileReference };
        }
    }

    /// <summary>Наборы стикеров аккаунта.</summary>
    internal sealed class StickerSets
    {
        // Пропуска к файлам живут несколько часов: старее этого список лучше запросить заново.
        private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

        private readonly ApiConnection _api;
        private readonly Dictionary<string, Entry> _known = new Dictionary<string, Entry>();

        public StickerSets(ApiConnection api)
        {
            _api = api;
        }

        /// <summary>Установленные наборы по порядку; архив и маски сюда не входят.</summary>
        public Task<StickerSet[]> GetSetsAsync(CancellationToken cancellation)
        {
            return RememberAsync("sets", async () =>
            {
                var answer = await _api.CallAsync(new MessagesGetAllStickers()).ConfigureAwait(false) as MessagesAllStickers;
                return answer?.Sets.Where(set => !set.Masks && !set.Emojis && !set.Archived).ToArray() ?? new StickerSet[0];
            }, cancellation);
        }

        public Task<Sticker[]> GetRecentAsync(CancellationToken cancellation)
        {
            return RememberAsync("recent", async () =>
            {
                var answer = await _api.CallAsync(new MessagesGetRecentStickers()).ConfigureAwait(false) as MessagesRecentStickers;
                return answer?.Stickers.OfType<Document>().Select(document => new Sticker(document)).ToArray() ?? new Sticker[0];
            }, cancellation);
        }

        public Task<Sticker[]> GetAsync(StickerSet set, CancellationToken cancellation)
        {
            return RememberAsync(set.Id.ToString(), async () =>
            {
                var documents = await LoadAsync(new InputStickerSetID { Id = set.Id, AccessHash = set.AccessHash }).ConfigureAwait(false);
                return documents.Select(document => new Sticker(document)).ToArray();
            }, cancellation);
        }

        /// <summary>Убирает набор из установленных.</summary>
        public async Task RemoveAsync(StickerSet set, CancellationToken cancellation)
        {
            await _api.CallAsync(new MessagesUninstallStickerSet { Stickerset = new InputStickerSetID { Id = set.Id, AccessHash = set.AccessHash } }, cancellation).ConfigureAwait(false);
            ForgetSets();
        }

        public async Task OrderAsync(long[] ids, CancellationToken cancellation)
        {
            await _api.CallAsync(new MessagesReorderStickerSets { Order = ids }, cancellation).ConfigureAwait(false);
            ForgetSets();
        }

        private void ForgetSets()
        {
            lock (_known)
                _known.Remove("sets");
        }

        /// <summary>Берёт свежий пропуск к стикеру из его набора.</summary>
        public async Task RefreshAsync(Sticker sticker)
        {
            sticker.Refresh(sticker.Set is InputStickerSetEmpty ? new Document[0] : await LoadAsync(sticker.Set).ConfigureAwait(false));
        }

        /// <summary>Стикер отправлен: список недавних стал другим.</summary>
        public void ForgetRecent()
        {
            lock (_known)
                _known.Remove("recent");
        }

        private async Task<IEnumerable<Document>> LoadAsync(InputStickerSetBase set)
        {
            var answer = await _api.CallAsync(new MessagesGetStickerSet { Stickerset = set }).ConfigureAwait(false) as MessagesStickerSet;
            return answer?.Documents.OfType<Document>() ?? new Document[0];
        }

        private async Task<T[]> RememberAsync<T>(string key, Func<Task<T[]>> load, CancellationToken cancellation)
        {
            Entry entry;
            lock (_known)
                if (!_known.TryGetValue(key, out entry) || DateTime.UtcNow - entry.Asked > Lifetime || entry.Loading.IsFaulted || entry.Loading.IsCanceled)
                    _known[key] = entry = new Entry { Asked = DateTime.UtcNow, Loading = load() };
            var loading = (Task<T[]>)entry.Loading;
            await Task.WhenAny(loading, Task.Delay(Timeout.Infinite, cancellation)).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            return await loading.ConfigureAwait(false);
        }

        private sealed class Entry
        {
            public DateTime Asked;
            public Task Loading;
        }
    }
}
