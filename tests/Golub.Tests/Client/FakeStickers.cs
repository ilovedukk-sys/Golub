using Golub.Client;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

// Наборы стикеров и их отправка.
sealed partial class FakeTelegram
{
    readonly Dictionary<long, (StickerSet Set, List<(StoredFile File, string Emoji, bool IsMoving)> Items)> _stickers = [];

    public List<long> RecentStickers { get; } = [];

    /// <param name="stickers">Эмодзи и содержимое; у движущихся картинка хранится отдельно от самого стикера.</param>
    public StickerSet AddStickers(long id, string title, params (string Emoji, byte[] Content, bool IsMoving)[] stickers) => _server.Locked(() =>
    {
        var set = new StickerSet { Id = id, AccessHash = id * 17, Title = title, ShortName = "set" + id, Count = stickers.Length, InstalledDate = Now };
        _stickers[id] = (set, [.. stickers.Select(s => (Store(HomeDc, s.IsMoving ? new() { [""] = [1, 2, 3], ["m"] = s.Content } : new() { [""] = s.Content }), s.Emoji, s.IsMoving))]);
        return set;
    });

    public Message ReceiveSticker(PeerId id, long set, int index) => _server.Locked(() =>
        ReceiveMedia(id, new MessageMediaDocument { Document = StickerDocument(set, index) }));

    Document StickerDocument(long set, int index)
    {
        var (file, emoji, isMoving) = _stickers[set].Items[index];
        return new Document
        {
            Id = file.Id, AccessHash = file.AccessHash, FileReference = file.ReferenceBytes, DcId = file.Dc, Size = file.Variants[""].Length,
            MimeType = isMoving ? "application/x-tgsticker" : "image/webp",
            Thumbs = isMoving ? [new PhotoSize { Type = "m", W = 128, H = 100, Size = file.Variants["m"].Length }] : null,
            Attributes =
            [
                new DocumentAttributeImageSize { W = 512, H = 256 },
                new DocumentAttributeSticker { Alt = emoji, Stickerset = new InputStickerSetID { Id = set, AccessHash = set * 17 } },
            ],
        };
    }

    IEnumerable<Document> AllStickers => _stickers.SelectMany(s => s.Value.Items.Select((_, i) => StickerDocument(s.Key, i)));

    TLObject AnswerStickers(ServerCall call)
    {
        switch (call.Method)
        {
            case MessagesGetAllStickers.TLId:
                return new MessagesAllStickers { Hash = 1, Sets = [.. _stickers.Values.Select(s => s.Set)] };
            case MessagesGetRecentStickers.TLId:
                return new MessagesRecentStickers { Hash = 1, Packs = [], Dates = [], Stickers = [.. RecentStickers.Select(id => AllStickers.First(d => d.Id == id))] };
            case MessagesGetStickerSet.TLId:
                var wanted = (InputStickerSetID)MessagesGetStickerSet.ReadBody(call.Body).Stickerset;
                if (!_stickers.TryGetValue(wanted.Id, out var found) || wanted.AccessHash != wanted.Id * 17)
                    return Error(400, "STICKERSET_INVALID");
                return new MessagesStickerSet { Set = found.Set, Packs = [], Keywords = [], Documents = [.. found.Items.Select((_, i) => StickerDocument(wanted.Id, i))] };
            default:
                return null;
        }
    }

    TLObject SendSticker(MessagesSendMedia request)
    {
        var input = (InputDocument)((InputMediaDocument)request.Media).Id;
        var file = _files.GetValueOrDefault(input.Id);
        if (file == null || file.AccessHash != input.AccessHash)
            return Error(400, "MEDIA_INVALID");
        if (!file.ReferenceBytes.SequenceEqual(input.FileReference))
            return Error(400, "FILE_REFERENCE_EXPIRED");
        RecentStickers.Remove(input.Id);
        RecentStickers.Insert(0, input.Id);
        return Send(request.Peer, "", request.RandomId, request.ReplyTo, new MessageMediaDocument { Document = AllStickers.First(d => d.Id == input.Id) });
    }
}
