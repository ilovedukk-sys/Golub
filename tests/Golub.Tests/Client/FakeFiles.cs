using System.Security.Cryptography;
using Golub.Client;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

/// <summary>Файлы имитации. Правила — из https://core.telegram.org/api/files.</summary>
sealed partial class FakeTelegram
{
    const int MaxPart = 512 * 1024, MaxParts = 4000, Chunk = 1024 * 1024, SmallFile = 10 * 1024 * 1024;

    sealed class StoredFile
    {
        public long Id, AccessHash;
        public int Dc, Reference;

        /// <summary>Содержимое по обозначению размера; "" — сам документ.</summary>
        public Dictionary<string, byte[]> Variants = [];

        public byte[] ReferenceBytes => [.. BitConverter.GetBytes(Id), .. BitConverter.GetBytes(Reference)];
    }

    readonly Dictionary<long, StoredFile> _files = [];
    readonly Dictionary<long, SortedDictionary<int, byte[]>> _uploads = [];
    readonly Dictionary<long, int> _bigUploads = []; // сколько частей обещал клиент
    readonly Dictionary<string, int> _exported = [];
    readonly HashSet<int> _importedDcs = [];
    readonly HashSet<long> _fileSessions = [], _otherSessions = [];

    /// <summary>Сколько байт отдано клиентам.</summary>
    public long Downloaded { get; private set; }

    /// <summary>В каких чужих дата-центрах аккаунт уже вошёл.</summary>
    public int LoginCount { get; private set; }

    public bool RedirectToCdn;

    public Message ReceiveDocument(PeerId id, byte[] content, string name, int dc = 2) => _server.Locked(() =>
        ReceiveMedia(id, Media(Store(dc, new() { [""] = content }), name)));

    public Message ReceiveVoice(PeerId id, byte[] content, int seconds, byte[] waveform) => _server.Locked(() =>
    {
        var media = (MessageMediaDocument)Media(Store(HomeDc, new() { [""] = content }), "voice");
        media.Voice = true;
        var document = (Document)media.Document;
        (document.MimeType, document.Attributes) = ("audio/ogg", [new DocumentAttributeAudio { Voice = true, Duration = seconds, Waveform = waveform }]);
        return ReceiveMedia(id, media, isUnread: true);
    });

    /// <param name="sizes">Содержимое по обозначениям размеров: m, x, y…</param>
    public Message ReceivePhoto(PeerId id, Dictionary<string, byte[]> sizes, int dc = 2) => _server.Locked(() =>
        ReceiveMedia(id, Media(Store(dc, sizes), null)));

    /// <summary>Несколько фото и видео одним альбомом. Приходят они отдельными сообщениями, как и на самом деле.</summary>
    /// <param name="seconds">Длина видео; 0 — это фото.</param>
    public Message[] ReceiveAlbum(PeerId id, params (int Width, int Height, int Seconds, string Caption)[] items) => _server.Locked(() =>
    {
        var group = 9000L + _files.Count;
        return items.Select(item => Receive(id, ItemOf(item.Width, item.Height, item.Seconds), group, item.Caption)).ToArray();
    });

    /// <summary>Несколько файлов одним альбомом.</summary>
    public Message[] ReceiveFiles(PeerId id, params string[] names) => _server.Locked(() =>
    {
        var group = 9000L + _files.Count;
        return names.Select(name => Receive(id, Media(Store(HomeDc, new() { [""] = [1, 2, 3] }), name), group, "")).ToArray();
    });

    /// <summary>Видеосообщение-кружок.</summary>
    public Message ReceiveRound(PeerId id, byte[] content, int seconds) => _server.Locked(() =>
    {
        var media = (MessageMediaDocument)ItemOf(384, 384, seconds, content);
        media.Round = true;
        ((DocumentAttributeVideo)((Document)media.Document).Attributes[0]).RoundMessage = true;
        return ReceiveMedia(id, media, isUnread: true);
    });

    MessageMediaBase ItemOf(int width, int height, int seconds, byte[] content = null)
    {
        if (seconds == 0)
        {
            var photo = (MessageMediaPhoto)Media(Store(HomeDc, new() { ["x"] = [1, 2, 3, 4] }), null);
            ((Photo)photo.Photo).Sizes = [new PhotoSize { Type = "x", W = width, H = height, Size = 4 }];
            return photo;
        }
        content ??= [5, 6, 7];
        var video = (MessageMediaDocument)Media(Store(HomeDc, new() { [""] = content, ["m"] = [1, 2] }), "video");
        video.Video = true;
        var document = (Document)video.Document;
        (document.MimeType, document.Attributes) = ("video/mp4", [new DocumentAttributeVideo { Duration = seconds, W = width, H = height }]);
        document.Thumbs = [new PhotoSize { Type = "m", W = width, H = height, Size = 2 }];
        return video;
    }

    Message Receive(PeerId id, MessageMediaBase media, long group, string caption)
    {
        var message = NewMessage(_chats[id], caption ?? "", id.IsUser ? id.Id : 101);
        (message.Media, message.GroupedId) = (media, group);
        Publish(_chats[id], new UpdateNewMessage { Message = message });
        return message;
    }

    /// <summary>Ставит собеседнику фото профиля.</summary>
    public void SetPhoto(PeerId id, byte[] small, byte[] big, int dc = 2) => _server.Locked(() =>
    {
        var file = Store(dc, new() { ["s"] = small, ["b"] = big });
        if (id.IsUser)
            Users[id.Id].Photo = new UserProfilePhoto { PhotoId = file.Id, DcId = dc };
        else if (Groups[id] is Channel channel)
            channel.Photo = new ChatPhoto { PhotoId = file.Id, DcId = dc };
        else
            ((Chat)Groups[id]).Photo = new ChatPhoto { PhotoId = file.Id, DcId = dc };
    });

    /// <summary>Все выданные пропуска к файлам устарели; новые можно получить вместе с сообщениями.</summary>
    public void ExpireReferences() => _server.Locked(() =>
    {
        foreach (var file in _files.Values)
            file.Reference++;
        foreach (var chat in _chats.Values)
            foreach (var (messageId, message) in chat.Messages.ToList())
                if (message is Message { Media: MessageMediaDocument or MessageMediaPhoto } known)
                {
                    var copy = Copy(known);
                    if (copy.Media is MessageMediaDocument { Document: Document document })
                        document.FileReference = _files[document.Id].ReferenceBytes;
                    if (copy.Media is MessageMediaPhoto { Photo: Photo photo })
                        photo.FileReference = _files[photo.Id].ReferenceBytes;
                    chat.Messages[messageId] = copy;
                }
    });

    /// <summary>Сервер убрал части, из которых ещё не собрали файл.</summary>
    public void ForgetUploads() => _server.Locked(() =>
    {
        _uploads.Clear();
        _bigUploads.Clear();
    });

    public void ForgetImportedLogins() => _server.Locked(_importedDcs.Clear);

    /// <summary>Файл переехал, а в сообщениях остался старый дата-центр.</summary>
    public void MoveFiles(int dc) => _server.Locked(() =>
    {
        foreach (var file in _files.Values)
            file.Dc = dc;
    });

    /// <summary>То, что сервер хранит для сообщения: сам документ или наибольший размер фото.</summary>
    public byte[] ContentOf(PeerId id, int messageId) => _server.Locked(() => ((Message)_chats[id].Messages[messageId]).Media switch
    {
        MessageMediaDocument { Document: Document d } => _files[d.Id].Variants[""],
        MessageMediaPhoto { Photo: Photo p } => _files[p.Id].Variants.Values.MaxBy(v => v.Length),
        _ => null,
    });

    Message ReceiveMedia(PeerId id, MessageMediaBase media, bool isUnread = false)
    {
        var chat = _chats[id];
        var message = NewMessage(chat, "", id.IsUser ? id.Id : 101);
        (message.Media, message.MediaUnread) = (media, isUnread);
        Publish(chat, new UpdateNewMessage { Message = message });
        return message;
    }

    StoredFile Store(int dc, Dictionary<string, byte[]> variants)
    {
        var id = 7000 + _files.Count;
        return _files[id] = new StoredFile { Id = id, AccessHash = id * 13, Dc = dc, Variants = variants };
    }

    static MessageMediaBase Media(StoredFile file, string name)
    {
        if (file.Variants.TryGetValue("", out var content))
            return new MessageMediaDocument
            {
                Document = new Document
                {
                    Id = file.Id, AccessHash = file.AccessHash, FileReference = file.ReferenceBytes, DcId = file.Dc, Size = content.Length,
                    MimeType = "application/octet-stream", Attributes = [new DocumentAttributeFilename { FileName = name }],
                },
            };
        var side = 100;
        PhotoSizeBase[] sizes = [.. file.Variants.OrderBy(v => v.Value.Length)
            .Select(v => new PhotoSize { Type = v.Key, W = side *= 2, H = side / 2, Size = v.Value.Length })];
        return new MessageMediaPhoto
        {
            Photo = new Photo
            {
                Id = file.Id, AccessHash = file.AccessHash, FileReference = file.ReferenceBytes, DcId = file.Dc,
                Sizes = [new PhotoStrippedSize { Type = "i", Bytes = [1, 30, 40, 5, 6, 7] }, .. sizes],
            },
        };
    }

    /// <returns>null, если запрос не о файлах.</returns>
    TLObject AnswerFiles(ServerCall call)
    {
        var isFileCall = call.Method is UploadGetFile.TLId or UploadSaveFilePart.TLId or UploadSaveBigFilePart.TLId or AuthImportAuthorization.TLId;
        (isFileCall ? _fileSessions : _otherSessions).Add(call.Session);
        if (_fileSessions.Overlaps(_otherSessions))
            _server.Violations.Add("Файлы должны идти по отдельному соединению");
        if (call.Method == AuthImportAuthorization.TLId)
        {
            var import = AuthImportAuthorization.ReadBody(call.Body);
            if (import.Id != SelfId || !_exported.Remove(Convert.ToHexString(import.Bytes), out var dc) || dc != call.Dc)
                return Error(400, "AUTH_BYTES_INVALID");
            _importedDcs.Add(call.Dc);
            LoginCount++;
            return new AuthAuthorization { User = Users[SelfId] };
        }
        if (!isFileCall)
            return null;
        if (!IsAuthorized || call.Dc != HomeDc && !_importedDcs.Contains(call.Dc))
            return Error(401, "AUTH_KEY_UNREGISTERED");
        switch (call.Method)
        {
            case UploadGetFile.TLId:
                return GetFile(call.Dc, UploadGetFile.ReadBody(call.Body));
            case UploadSaveFilePart.TLId:
                var small = UploadSaveFilePart.ReadBody(call.Body);
                return SavePart(call.Dc, small.FileId, small.FilePart, small.Bytes);
            default:
                var big = UploadSaveBigFilePart.ReadBody(call.Body);
                if (_bigUploads.TryGetValue(big.FileId, out var total) && total != big.FileTotalParts)
                    return Error(400, "FILE_PARTS_INVALID");
                _bigUploads[big.FileId] = big.FileTotalParts;
                return SavePart(call.Dc, big.FileId, big.FilePart, big.Bytes);
        }
    }

    AuthExportedAuthorization Export(AuthExportAuthorization request)
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        _exported.Add(Convert.ToHexString(bytes), request.DcId);
        return new() { Id = SelfId, Bytes = bytes };
    }

    TLObject GetFile(int dc, UploadGetFile request)
    {
        if (request.Limit <= 0 || request.Limit % 4096 != 0 || Chunk % request.Limit != 0)
            return Error(400, "LIMIT_INVALID");
        if (request.Offset < 0 || request.Offset % 4096 != 0 || request.Offset / Chunk != (request.Offset + request.Limit - 1) / Chunk)
            return Error(400, "OFFSET_INVALID");
        StoredFile file;
        string variant;
        switch (request.Location)
        {
            case InputDocumentFileLocation d:
                (file, variant) = Find(d.Id, d.AccessHash, d.FileReference, d.ThumbSize);
                break;
            case InputPhotoFileLocation p:
                (file, variant) = Find(p.Id, p.AccessHash, p.FileReference, p.ThumbSize);
                break;
            default:
                var peer = (InputPeerPhotoFileLocation)request.Location;
                ChatOf(peer.Peer);
                (file, variant) = (_files[peer.PhotoId], peer.Big ? "b" : "s");
                break;
        }
        if (file == null)
            return Error(400, "FILE_ID_INVALID");
        if (variant == null)
            return Error(400, "FILE_REFERENCE_EXPIRED");
        if (file.Dc != dc)
            return Error(303, "FILE_MIGRATE_" + file.Dc);
        if (RedirectToCdn)
            return new UploadFileCdnRedirect { DcId = 203, FileToken = [], EncryptionKey = [], EncryptionIv = [], FileHashes = [] };
        var content = file.Variants[variant];
        var start = (int)Math.Min(request.Offset, content.Length);
        var part = content[start..Math.Min(content.Length, start + request.Limit)];
        Downloaded += part.Length;
        return new UploadFile { Type = new StorageFilePartial(), Mtime = 1, Bytes = part };
    }

    // Размер null — пропуск устарел.
    (StoredFile File, string Variant) Find(long id, long accessHash, byte[] reference, string variant)
    {
        if (!_files.TryGetValue(id, out var file) || file.AccessHash != accessHash || !file.Variants.ContainsKey(variant))
            return (null, null);
        return (file, reference.SequenceEqual(file.ReferenceBytes) ? variant : null);
    }

    TLObject SavePart(int dc, long fileId, int part, byte[] bytes)
    {
        if (dc != HomeDc)
            return Error(400, "FILE_ID_INVALID"); // собрать файл можно только там, куда его загрузили
        if (part is < 0 or >= MaxParts)
            return Error(400, "FILE_PART_INVALID");
        if (bytes.Length == 0)
            return Error(400, "FILE_PART_EMPTY");
        if (bytes.Length > MaxPart)
            return Error(400, "FILE_PART_TOO_BIG");
        if (!_uploads.TryGetValue(fileId, out var parts))
            _uploads.Add(fileId, parts = []);
        parts[part] = bytes;
        return Bool(true);
    }

    TLObject SendMedia(MessagesSendMedia request)
    {
        if (_sentByRandomId.ContainsKey(request.RandomId))
            return Send(request.Peer, request.Message, request.RandomId, request.ReplyTo, null);
        if (request.Media is InputMediaDocument)
            return SendSticker(request);
        if (request.Media is InputMediaGeoPoint { GeoPoint: InputGeoPoint point })
            return Send(request.Peer, request.Message, request.RandomId, request.ReplyTo, new MessageMediaGeo { Geo = new GeoPoint { Lat = point.Lat, Long = point.Long, AccessHash = 1 } });
        if (request.Media is InputMediaContact card)
            return Send(request.Peer, request.Message, request.RandomId, request.ReplyTo,
                new MessageMediaContact { PhoneNumber = card.PhoneNumber, FirstName = card.FirstName, LastName = card.LastName, Vcard = card.Vcard, UserId = SelfId });
        return Accept(request.Media, out var error) is { } media ? Send(request.Peer, request.Message, request.RandomId, request.ReplyTo, media) : error;
    }

    /// <summary>Собирает загруженные части в файл.</summary>
    /// <returns>null, если с ними что-то не так.</returns>
    MessageMediaBase Accept(InputMediaBase uploaded, out TLObject error)
    {
        error = null;
        var document = uploaded as InputMediaUploadedDocument;
        var input = document?.File ?? ((InputMediaUploadedPhoto)uploaded).File;
        var (id, count, name) = input is InputFileBig big ? (big.Id, big.Parts, big.Name) : (((InputFile)input).Id, ((InputFile)input).Parts, ((InputFile)input).Name);
        var parts = _uploads.GetValueOrDefault(id) ?? [];
        for (var i = 0; i < count; i++)
            if (!parts.ContainsKey(i))
            {
                error = Error(400, $"FILE_PART_{i}_MISSING");
                return null;
            }
        var size = parts[0].Length;
        if (parts.Count != count || size % 1024 != 0 && count > 1 || MaxPart % size != 0 && count > 1 || parts.Any(p => p.Key < count - 1 && p.Value.Length != size)
            || parts[count - 1].Length > size)
        {
            error = Error(400, "FILE_PART_LENGTH_INVALID");
            return null;
        }
        byte[] content = [.. parts.Values.SelectMany(p => p)];
        if (input is InputFileBig != content.Length > SmallFile || input is InputFileBig != _bigUploads.ContainsKey(id)
            || document == null && content.Length > SmallFile)
        {
            error = Error(400, "FILE_PARTS_INVALID");
            return null;
        }
        _uploads.Remove(id);
        var stored = Store(HomeDc, document != null ? new() { [""] = content } : new() { ["m"] = content[..(content.Length / 10 + 1)], ["y"] = content });
        if (document?.Attributes is [DocumentAttributeAudio { Voice: true } voice])
        {
            var media = (MessageMediaDocument)Media(stored, name);
            media.Voice = true;
            var recorded = (Document)media.Document;
            (recorded.MimeType, recorded.Attributes) = (document.MimeType, [voice]);
            if (document.ForceFile)
                _server.Violations.Add("Голосовое отправлено как файл");
            return media;
        }
        if (document?.Attributes is [DocumentAttributeVideo { RoundMessage: true } round])
        {
            if (document.ForceFile || document.MimeType != "video/mp4" || round.W != round.H || round.Duration is <= 0 or > 60)
                _server.Violations.Add("Кружок отправлен неправильно");
            var video = (MessageMediaDocument)Media(stored, name);
            (video.Round, video.Video) = (true, true);
            var clip = (Document)video.Document;
            (clip.MimeType, clip.Attributes) = (document.MimeType, [round]);
            return video;
        }
        if (document != null && (!document.ForceFile || document.Attributes is not [DocumentAttributeFilename { FileName: var given }] || given != name))
            _server.Violations.Add("Документ отправлен без имени или force_file");
        return Media(stored, name);
    }

    /// <summary>Сервер сохраняет вложение, а сообщение с ним придёт потом.</summary>
    TLObject UploadMedia(MessagesUploadMedia request)
    {
        ChatOf(request.Peer);
        return Accept(request.Media, out var error) is { } media ? media : error;
    }

    TLObject SendAlbum(MessagesSendMultiMedia request)
    {
        if (request.MultiMedia.Length is < 2 or > 10)
            return Error(400, "MULTI_MEDIA_TOO_LONG");
        var group = 80000L + request.MultiMedia[0].RandomId % 1000;
        List<UpdateBase> updates = [];
        foreach (var item in request.MultiMedia)
        {
            var id = (InputPhoto)((InputMediaPhoto)item.Media).Id;
            if (!_files[id.Id].ReferenceBytes.SequenceEqual(id.FileReference))
                return Error(400, "FILE_REFERENCE_0_EXPIRED");
            var sent = (Updates)Send(request.Peer, item.Message, item.RandomId, request.ReplyTo, Media(_files[id.Id], null), group);
            updates.AddRange(sent.UpdatesValue);
        }
        return Container([.. updates]);
    }


    MessagesMessages FindMessages(FakeChat chat, InputMessageBase[] ids)
    {
        var wanted = ids.Cast<InputMessageID>().Select(i => i.Id).ToList();
        var chats = chat != null ? [chat] : _chats.Values.Where(c => !c.Id.IsChannel);
        return new()
        {
            Messages = [.. wanted.Select(id => chats.Select(c => c.Messages.GetValueOrDefault(id)).FirstOrDefault(m => m != null) ?? new MessageEmpty { Id = id })],
            Topics = [], Users = [.. Users.Values], Chats = [.. Groups.Values],
        };
    }
}
