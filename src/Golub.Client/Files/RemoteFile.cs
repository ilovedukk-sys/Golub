using System;
using System.Collections.Generic;
using System.Linq;
using Golub.TL.Api;

namespace Golub.Client
{
    internal enum RemoteFileKind
    {
        Photo = 1,
        Document = 2,
        PeerPhoto = 3,
    }

    /// <summary>Файл на сервере: фото, документ, его миниатюра или фото профиля.</summary>
    public sealed class RemoteFile
    {
        // Размеры, которые можно скачать. Остальные лежат прямо в сообщении и служат только заглушками.
        private sealed class Variant
        {
            public string Type;
            public int Width;
            public int Height;
            public long Size;
            public byte[] Content;
        }

        internal RemoteFileKind Kind;
        internal long Id;
        internal long AccessHash;

        /// <summary>Пропуск к файлу. Он устаревает, и тогда его берут заново из сообщения.</summary>
        internal byte[] Reference;

        /// <summary>Обозначение размера; "" — сам документ.</summary>
        internal string Type = "";

        internal int Dc;

        /// <summary>Сообщение с файлом, а для фото профиля — чей это профиль.</summary>
        internal PeerId Chat;
        internal int MessageId;

        /// <summary>Маленький файл, который сервер прислал вместе с сообщением.</summary>
        internal byte[] Content;

        private RemoteFile()
        {
        }

        /// <summary>Размер в байтах; 0 — неизвестен.</summary>
        public long Size { get; private set; }

        /// <summary>Имя, которое дал отправитель, или null.</summary>
        public string Name { get; private set; }

        public string MimeType { get; private set; }

        /// <summary>Размеры изображения; 0 — неизвестны.</summary>
        public int Width { get; private set; }
        public int Height { get; private set; }

        /// <summary>Одинаково у одного и того же файла, в каком бы сообщении он ни встретился.</summary>
        public string Identity
        {
            get { return Key.Name; }
        }

        internal FileKey Key
        {
            get { return new FileKey(Id, (int)Kind << 16 | (Type == "" ? 0 : Type[0])); }
        }

        /// <summary>Файл из сообщения: фото в наибольшем размере или документ.</summary>
        /// <returns>null, если файла в сообщении нет.</returns>
        public static RemoteFile Of(MessageBase message)
        {
            var photo = PhotoIn(message);
            if (photo != null)
                return OfPhoto(message, photo, Variants(photo.Sizes).OrderByDescending(v => v.Width * v.Height).FirstOrDefault());
            var document = DocumentIn(message);
            if (document == null)
                return null;
            var file = OfDocument(message, document);
            file.Size = document.Size;
            file.MimeType = document.MimeType;
            foreach (var attribute in document.Attributes)
            {
                var name = attribute as DocumentAttributeFilename;
                if (name != null)
                    file.Name = name.FileName;
                var image = attribute as DocumentAttributeImageSize;
                if (image != null)
                    file.SetSize(image.W, image.H);
                var video = attribute as DocumentAttributeVideo;
                if (video != null)
                    file.SetSize(video.W, video.H);
            }
            return file;
        }

        /// <summary>
        /// Уменьшенное изображение: наименьшее из тех, у которых длинная сторона не короче указанной, а если таких нет — наибольшее.
        /// </summary>
        /// <returns>null, если изображения нет.</returns>
        public static RemoteFile PreviewOf(MessageBase message, int side)
        {
            var photo = PhotoIn(message);
            var document = photo == null ? DocumentIn(message) : null;
            var variants = Variants(photo != null ? photo.Sizes : document?.Thumbs).OrderBy(v => Math.Max(v.Width, v.Height)).ToList();
            var variant = variants.FirstOrDefault(v => Math.Max(v.Width, v.Height) >= side) ?? variants.LastOrDefault();
            if (variant == null)
                return null;
            return photo != null ? OfPhoto(message, photo, variant) : OfDocument(message, document).With(variant);
        }

        /// <summary>Неподвижная картинка стикера: он сам, если это WebP, а у движущегося — его уменьшенная копия, тоже WebP.</summary>
        /// <remarks>Эмодзи и реакции устроены так же.</remarks>
        /// <returns>null, если в сообщении не стикер или картинки у него нет.</returns>
        public static RemoteFile OfSticker(MessageBase message)
        {
            var document = ((message as Message)?.Media as MessageMediaDocument)?.Document as Document;
            if (document == null || !document.Attributes.Any(attribute => attribute is DocumentAttributeSticker || attribute is DocumentAttributeCustomEmoji))
                return null;
            return document.MimeType == "image/webp" ? Of(message) : PreviewOf(message, int.MaxValue);
        }

        /// <summary>Крошечное размытое изображение, которое можно показать сразу, пока загружается настоящее.</summary>
        /// <returns>JPEG или null.</returns>
        public static byte[] PlaceholderOf(MessageBase message)
        {
            var sizes = PhotoIn(message)?.Sizes ?? DocumentIn(message)?.Thumbs;
            return StrippedJpeg.Restore(sizes?.OfType<PhotoStrippedSize>().FirstOrDefault()?.Bytes);
        }

        /// <returns>null, если фото нет.</returns>
        public static RemoteFile PhotoOf(UserBase user, bool isBig)
        {
            var known = user as User;
            var photo = known?.Photo as UserProfilePhoto;
            return photo == null ? null : OfPeer(PeerId.User(known.Id), photo.PhotoId, photo.DcId, isBig);
        }

        /// <returns>null, если фото нет.</returns>
        public static RemoteFile PhotoOf(ChatBase group, bool isBig)
        {
            var channel = group as Channel;
            var basic = group as Chat;
            var photo = (channel != null ? channel.Photo : basic?.Photo) as ChatPhoto;
            return photo == null ? null : OfPeer(channel != null ? PeerId.Channel(channel.Id) : PeerId.Group(basic.Id), photo.PhotoId, photo.DcId, isBig);
        }

        internal InputFileLocationBase Location(InputPeerBase peer)
        {
            switch (Kind)
            {
                case RemoteFileKind.Photo:
                    return new InputPhotoFileLocation { Id = Id, AccessHash = AccessHash, FileReference = Reference, ThumbSize = Type };
                case RemoteFileKind.Document:
                    return new InputDocumentFileLocation { Id = Id, AccessHash = AccessHash, FileReference = Reference, ThumbSize = Type };
                default:
                    return new InputPeerPhotoFileLocation { Peer = peer, PhotoId = Id, Big = Type == "b" };
            }
        }

        /// <summary>Берёт свежий пропуск из заново полученного сообщения.</summary>
        /// <returns>false, если этого файла в сообщении больше нет.</returns>
        internal bool Refresh(MessageBase message)
        {
            var photo = PhotoIn(message);
            var document = DocumentIn(message);
            if (Kind == RemoteFileKind.Photo && photo?.Id == Id)
            {
                AccessHash = photo.AccessHash;
                Reference = photo.FileReference;
                return true;
            }
            if (Kind != RemoteFileKind.Document || document?.Id != Id)
                return false;
            AccessHash = document.AccessHash;
            Reference = document.FileReference;
            return true;
        }

        internal static bool HaveSameFile(MessageBase first, MessageBase second)
        {
            return PhotoIn(first)?.Id == PhotoIn(second)?.Id && DocumentIn(first)?.Id == DocumentIn(second)?.Id;
        }

        private static Photo PhotoIn(MessageBase message)
        {
            var media = (message as Message)?.Media;
            return ((media as MessageMediaPhoto)?.Photo ?? PageIn(media)?.Photo) as Photo;
        }

        private static Document DocumentIn(MessageBase message)
        {
            var media = (message as Message)?.Media;
            return ((media as MessageMediaDocument)?.Document ?? PageIn(media)?.Document) as Document;
        }

        private static WebPage PageIn(MessageMediaBase media)
        {
            return (media as MessageMediaWebPage)?.Webpage as WebPage;
        }

        private static IEnumerable<Variant> Variants(PhotoSizeBase[] sizes)
        {
            foreach (var size in sizes ?? new PhotoSizeBase[0])
            {
                var plain = size as PhotoSize;
                if (plain != null)
                    yield return new Variant { Type = plain.Type, Width = plain.W, Height = plain.H, Size = plain.Size };
                var progressive = size as PhotoSizeProgressive;
                if (progressive != null && progressive.Sizes.Length > 0)
                    yield return new Variant { Type = progressive.Type, Width = progressive.W, Height = progressive.H, Size = progressive.Sizes.Max() };
                var cached = size as PhotoCachedSize;
                if (cached != null)
                    yield return new Variant { Type = cached.Type, Width = cached.W, Height = cached.H, Size = cached.Bytes.Length, Content = cached.Bytes };
            }
        }

        private static RemoteFile OfPhoto(MessageBase message, Photo photo, Variant variant)
        {
            if (variant == null)
                return null;
            return new RemoteFile
            {
                Kind = RemoteFileKind.Photo,
                Id = photo.Id,
                AccessHash = photo.AccessHash,
                Reference = photo.FileReference,
                Dc = photo.DcId,
                Chat = PeerId.Of(message),
                MessageId = message.Id(),
            }.With(variant);
        }

        private static RemoteFile OfDocument(MessageBase message, Document document)
        {
            return new RemoteFile
            {
                Kind = RemoteFileKind.Document,
                Id = document.Id,
                AccessHash = document.AccessHash,
                Reference = document.FileReference,
                Dc = document.DcId,
                Chat = PeerId.Of(message),
                MessageId = message.Id(),
            };
        }

        private static RemoteFile OfPeer(PeerId peer, long photoId, int dc, bool isBig)
        {
            return new RemoteFile { Kind = RemoteFileKind.PeerPhoto, Id = photoId, Dc = dc, Chat = peer, Type = isBig ? "b" : "s", MimeType = "image/jpeg" };
        }

        private RemoteFile With(Variant variant)
        {
            Type = variant.Type;
            Size = variant.Size;
            Content = variant.Content;
            MimeType = "image/jpeg";
            SetSize(variant.Width, variant.Height);
            return this;
        }

        private void SetSize(int width, int height)
        {
            Width = width;
            Height = height;
        }
    }
}
