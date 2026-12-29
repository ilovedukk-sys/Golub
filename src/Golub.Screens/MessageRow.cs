using System;
using System.Linq;
using Golub.Client;
using Golub.TL.Api;

namespace Golub.Screens
{
    public enum MessageState
    {
        /// <summary>Чужое сообщение: отметок у него нет.</summary>
        Received,

        /// <summary>В очереди на отправку.</summary>
        Sending,
        Failed,
        Sent,

        /// <summary>Собеседник прочитал.</summary>
        Read,
    }

    /// <summary>Одно сообщение на экране переписки.</summary>
    public sealed class MessageRow : Observable
    {
        // Картинка вписывается в этот прямоугольник. Размер известен до загрузки, поэтому список при прокрутке не дёргается.
        private const double MaxPictureWidth = 280;
        private const double MaxPictureHeight = 340;
        private const double MinPictureSide = 80;
        private const double MaxStickerSide = 180;

        private const double RoundSide = 200;

        // К такой высоте стремятся ряды картинок в альбоме.
        private const double IdealTileHeight = 130;

        // Уменьшенное изображение, которого хватит и плотным экранам: 280 точек разметки — это до 670 точек экрана.
        private const int PreviewSide = 700;

        private MessageBase _message;
        private string _author;
        private string _time;
        private string _day;
        private bool _startsUnread;
        private MessageState _state;
        private string _error;
        private TextPart[] _text = new TextPart[0];
        private string _replyTitle;
        private string _replyText;
        private RemoteFile _picture;
        private string _fileName;
        private string _fileInfo;
        private double _progress;
        private byte[] _voice;
        private bool _isUnheard;
        private bool _isPlaying;
        private double _played;
        private ReactionRow[] _reactions;
        private BotButton[][] _buttons;
        private PollRow _poll;
        private MessageRow _leader;
        private byte[] _markup;

        internal MessageRow(MessageBase message)
        {
            _message = message;
            Date = message.Date();
            IsOutgoing = message.IsOutgoing();
            IsService = message is MessageService;
        }

        internal MessageRow(OutgoingMessage outgoing)
        {
            Outgoing = outgoing;
            Date = outgoing.Date;
            IsOutgoing = true;
        }

        #region Для разметки

        /// <summary>Событие: «Анна в группе по ссылке». Показывается посередине.</summary>
        public bool IsService { get; }
        public bool IsOutgoing { get; private set; }

        /// <summary>Автор, если его нужно показать: в группах, над первым из его сообщений подряд.</summary>
        public string Author
        {
            get { return _author; }
            internal set { Set(ref _author, value); }
        }

        /// <summary>Время, а перед ним — отметка о правке и число просмотров.</summary>
        public string Time
        {
            get { return _time; }
            internal set { Set(ref _time, value); }
        }

        /// <summary>Дата над первым сообщением дня; для остальных null.</summary>
        public string Day
        {
            get { return _day; }
            internal set { Set(ref _day, value); }
        }

        /// <summary>Над этим сообщением — черта «новые сообщения».</summary>
        public bool StartsUnread
        {
            get { return _startsUnread; }
            internal set { Set(ref _startsUnread, value); }
        }

        public MessageState State
        {
            get { return _state; }
            internal set { Set(ref _state, value); }
        }

        /// <summary>Почему сообщение не отправилось; null — ошибки нет.</summary>
        public string Error
        {
            get { return _error; }
            internal set { Set(ref _error, value); }
        }

        public TextPart[] Text
        {
            get { return _text; }
            internal set { Set(ref _text, value); }
        }

        /// <summary>От кого переслано; null — не переслано.</summary>
        public string Forwarded { get; internal set; }

        /// <summary>Автор сообщения, на которое это отвечает; null — не ответ.</summary>
        public string ReplyTitle
        {
            get { return _replyTitle; }
            internal set { Set(ref _replyTitle, value); }
        }

        public string ReplyText
        {
            get { return _replyText; }
            internal set { Set(ref _replyText, value); }
        }

        /// <summary>Картинка, которую нужно загрузить и показать, или null.</summary>
        public RemoteFile Picture
        {
            get { return _picture; }
            private set { Set(ref _picture, value); }
        }

        /// <summary>Картинка — стикер: у неё прозрачный фон, и показывать её нужно без рамки.</summary>
        public bool IsSticker { get; private set; }

        /// <summary>Видеосообщение-кружок: показывается круглым и играет прямо в переписке.</summary>
        public bool IsRound { get; private set; }

        /// <summary>Сколько длится кружок, в секундах.</summary>
        public double RoundSeconds { get; private set; }

        /// <summary>Сколько осталось кружку, например «0:15».</summary>
        public string RoundLeft
        {
            get { return Texts.Length(RoundSeconds * (1 - Played)); }
        }

        /// <summary>Размытая картинка в формате JPEG, пока не загрузится настоящая, или null.</summary>
        public byte[] Placeholder { get; private set; }

        public double PictureWidth { get; private set; }
        public double PictureHeight { get; private set; }

        /// <summary>Название файла, песни или вид записи; null — файла нет, а фото показывается само.</summary>
        public string FileName
        {
            get { return _fileName; }
            private set { Set(ref _fileName, value); }
        }

        /// <summary>Размер файла или ход загрузки.</summary>
        public string FileInfo
        {
            get { return _fileInfo; }
            internal set { Set(ref _fileInfo, value); }
        }

        /// <summary>Доля загруженного от 0 до 1; 0 — загрузка не идёт.</summary>
        public double Progress
        {
            get { return _progress; }
            internal set { Set(ref _progress, value); }
        }

        /// <summary>Громкость голосового по времени, от 0 до 31; null — это не голосовое.</summary>
        public byte[] Voice
        {
            get { return _voice; }
            private set { Set(ref _voice, value); }
        }

        public int VoiceSeconds { get; private set; }

        /// <summary>Сколько оно длится, например «0:15».</summary>
        public string VoiceLength { get; private set; }

        /// <summary>Чужое голосовое ещё не прослушано или своё не прослушал собеседник.</summary>
        public bool IsUnheard
        {
            get { return _isUnheard; }
            internal set { Set(ref _isUnheard, value); }
        }

        public bool IsPlaying
        {
            get { return _isPlaying; }
            set { Set(ref _isPlaying, value); }
        }

        /// <summary>Доля прослушанного, от 0 до 1.</summary>
        public double Played
        {
            get { return _played; }
            set { Set(ref _played, value); }
        }

        /// <summary>Реакции или null.</summary>
        public ReactionRow[] Reactions
        {
            get { return _reactions; }
            private set { Set(ref _reactions, value); }
        }

        #region Альбом

        // Альбом — это несколько сообщений подряд. Их строки остаются на своих местах, но показывает все картинки последняя из них,
        // а остальные скрыты: так и прокрутка, и отметка о прочтении работают как с обычными сообщениями.

        /// <summary>Картинки альбома и их места, если эта строка показывает альбом; иначе null.</summary>
        public AlbumTile[] Album { get; private set; }

        /// <summary>Высота альбома на экране.</summary>
        public double AlbumHeight { get; private set; }

        /// <summary>Сообщение показано в альбоме, а сама строка пуста.</summary>
        public bool IsHidden
        {
            get { return _leader != null; }
        }

        /// <summary>Первое сообщение альбома: у него реакции. Без альбома — сама строка.</summary>
        internal MessageRow First
        {
            get { return Album == null ? this : Album[0].Row; }
        }

        /// <summary>Строка, в которой это сообщение видно.</summary>
        internal MessageRow Shown
        {
            get { return _leader ?? this; }
        }

        internal MessageRow[] Parts
        {
            get { return Album == null ? new[] { this } : Album.Select(tile => tile.Row).ToArray(); }
        }

        /// <summary>Сообщение, в котором подпись альбома: её пишут под одной из картинок.</summary>
        internal MessageRow Captioned
        {
            get { return Parts.FirstOrDefault(part => part.PlainText != "") ?? First; }
        }

        /// <summary>Текст сообщения или подписи альбома.</summary>
        public TextPart[] Caption
        {
            get
            {
                if (Album == null)
                    return Text;
                var captions = Parts.Select(part => part.Text).Where(text => text.Length > 0).ToArray();
                return captions.SelectMany((text, i) => i == 0 ? text : Plain("\n").Concat(text)).ToArray();
            }
        }

        /// <summary>То же без оформления.</summary>
        public string CaptionText
        {
            get { return Album == null ? PlainText : string.Join("\n", Parts.Select(part => part.PlainText).Where(text => text != "")); }
        }

        public ReactionRow[] ShownReactions
        {
            get { return First.Reactions; }
        }

        /// <summary>«0:12» на видео в альбоме; null — это фото.</summary>
        public string VideoLength { get; private set; }

        internal bool IsTogetherWith(MessageRow next)
        {
            return IsTile && next.IsTile && ((Message)_message).GroupedId == ((Message)next._message).GroupedId;
        }

        // Файлы и песни тоже присылают альбомом, но их удобнее видеть по отдельности.
        private bool IsTile
        {
            get { return (_message as Message)?.GroupedId != null && Picture != null && (((Message)_message).Media is MessageMediaPhoto || VideoLength != null); }
        }

        /// <param name="parts">Сообщения альбома, если эта строка его показывает; иначе null.</param>
        /// <param name="leader">Строка, которая показывает это сообщение; null — показывает сама.</param>
        internal void SetAlbum(MessageRow[] parts, MessageRow leader)
        {
            if (leader == _leader && (parts == null ? Album == null : Album != null && parts.SequenceEqual(Parts)))
                return;
            _leader = leader;
            Album = parts?.Select(part => new AlbumTile(part)).ToArray();
            if (parts != null)
            {
                var places = AlbumLayout.Place(parts.Select(part => (double)part.Picture.Width / part.Picture.Height).ToArray(), MaxPictureWidth, IdealTileHeight);
                for (var i = 0; i < places.Length; i++)
                {
                    Album[i].X = places[i][0];
                    Album[i].Y = places[i][1];
                    Album[i].Width = places[i][2];
                    Album[i].Height = places[i][3];
                }
                AlbumHeight = places.Max(place => place[1] + place[3]);
            }
            Raise(nameof(Album));
        }

        // Изменилось одно из сообщений альбома, а видно его в другой строке.
        private void RaiseInAlbum()
        {
            _leader?.Raise(nameof(Album));
        }

        #endregion

        /// <summary>Опрос или null.</summary>
        public PollRow Poll
        {
            get { return _poll; }
            private set { Set(ref _poll, value); }
        }

        /// <summary>Кнопки бота под сообщением, по рядам, или null.</summary>
        public BotButton[][] Buttons
        {
            get { return _buttons; }
            private set { Set(ref _buttons, value); }
        }

        /// <summary>Название страницы, на которую ведёт ссылка в тексте, или null.</summary>
        public string PageTitle { get; private set; }
        public string PageText { get; private set; }

        #endregion

        /// <summary>Фото или файл целиком; null — скачивать нечего.</summary>
        public RemoteFile File { get; private set; }

        /// <summary>Номер сообщения; 0 — ещё не отправлено.</summary>
        public int Id
        {
            get { return _message?.Id() ?? 0; }
        }

        /// <summary>Сообщение, на которое это отвечает; 0 — не ответ.</summary>
        public int ReplyToId { get; private set; }

        /// <summary>Просто текст, без оформления: для копирования и правки.</summary>
        public string PlainText
        {
            get { return Outgoing != null ? Outgoing.Text : (_message as Message)?.MessageValue ?? ""; }
        }

        internal OutgoingMessage Outgoing { get; private set; }
        internal int Date { get; private set; }
        internal PeerId AuthorId { get; private set; }

        internal MessageBase Message
        {
            get { return _message; }
        }

        /// <summary>Заполняет строку заново: сообщение новое, изменилось или дошло до сервера.</summary>
        internal void Show(TelegramClient client, MessageBase message)
        {
            _message = message;
            Outgoing = null;
            Error = null;
            Progress = 0;
            Date = message.Date();
            IsOutgoing = message.IsOutgoing();
            AuthorId = message.Author(client.Self?.Id ?? 0);
            if (IsService)
            {
                Text = Plain(Texts.Describe(client, message));
                Time = "";
                return;
            }
            var ordinary = message as Message;
            if (ordinary == null)
                return;

            ReplyToId = (ordinary.ReplyTo as MessageReplyHeader)?.ReplyToMsgId ?? 0;
            Forwarded = ForwardedFrom(client, ordinary.FwdFrom);
            Time = (ordinary.Views == null ? "" : "👁 " + ordinary.Views + "  ") + (ordinary.EditDate != null && !ordinary.EditHide ? Texts.Edited : "") + Texts.Clock(Date);

            var page = (ordinary.Media as MessageMediaWebPage)?.Webpage as WebPage;
            PageTitle = page == null ? null : page.Title ?? page.SiteName;
            PageText = page?.Description;
            ShowMedia(ordinary);
            ShowReactions(client, ordinary.Reactions);
            ShowButtons(ordinary.ReplyMarkup as ReplyInlineMarkup);
            ShowPoll();
            // У вложения, которое показать нельзя, хотя бы видно, что оно было.
            var note = Picture == null && FileName == null && Voice == null && Poll == null && !IsRound ? Texts.Describe(ordinary.Media) : null;
            var parts = TextPart.Split(ordinary.MessageValue, ordinary.Entities);
            Text = note == null ? parts : Plain(note + (parts.Length == 0 ? "" : "\n")).Concat(parts).ToArray();
            RaiseInAlbum();
        }

        internal void ShowReactions(TelegramClient client, MessageReactions reactions)
        {
            ((Message)_message).Reactions = reactions;
            Reactions = ReactionRow.Of(client.IsLoggedIn ? client.Reactions : null, reactions);
            RaiseInAlbum();
        }

        internal void ShowPoll()
        {
            Poll = PollRow.Of(Polls.Of(_message), Poll);
        }

        // Бот часто меняет текст, а кнопки оставляет. Тогда они остаются прежними: одна из них может ждать ответа.
        private void ShowButtons(ReplyInlineMarkup markup)
        {
            var bytes = markup?.ToBytes();
            if (bytes == null ? _markup == null : _markup != null && bytes.SequenceEqual(_markup))
                return;
            _markup = bytes;
            Buttons = markup == null ? null : BotButton.Of(markup);
        }

        /// <summary>Заполняет строку сообщением из очереди.</summary>
        internal void Show(OutgoingMessage outgoing)
        {
            Text = Plain(outgoing.Text);
            Time = Texts.Clock(Date);
            ReplyToId = outgoing.ReplyTo ?? 0;
            State = outgoing.Error == null ? MessageState.Sending : MessageState.Failed;
            Error = outgoing.Error == null ? null : Texts.Explain(new MTProto.RpcException(400, outgoing.Error));
            if (outgoing.Sticker != null)
                Text = Plain(Texts.Sticker(outgoing.Sticker.Emoji));
            var file = outgoing.File;
            if (file == null)
                return;
            FileName = file.IsPhoto ? Texts.Describe(new MessageMediaPhoto()) : file.Voice != null ? Texts.VoiceMessage + Texts.Length(file.Voice.Seconds)
                : file.Round != null ? Texts.RoundMessage + Texts.Length(file.Round.Seconds) : file.Name;
            Progress = file.IsUploaded || outgoing.Error != null ? 0 : Math.Max(0.01, (double)file.Uploaded / file.Size);
            FileInfo = (Progress == 0 ? "" : Texts.FileSize(file.Uploaded) + " / ") + Texts.FileSize(file.Size);
        }

        /// <summary>Заполняет только картинку и файл.</summary>
        internal void ShowMedia(Message message)
        {
            var isSticker = ((message.Media as MessageMediaDocument)?.Document as Document)?.Attributes.Any(a => a is DocumentAttributeSticker) == true;
            var picture = isSticker ? RemoteFile.OfSticker(message) : RemoteFile.PreviewOf(message, PreviewSide);
            IsSticker = isSticker && picture != null;
            Placeholder = isSticker ? null : RemoteFile.PlaceholderOf(message);
            if (picture != null && picture.Width > 0 && picture.Height > 0)
            {
                var scale = isSticker ? Math.Min(MaxStickerSide / picture.Width, MaxStickerSide / picture.Height)
                    : Math.Min(MaxPictureWidth / picture.Width, MaxPictureHeight / picture.Height);
                PictureWidth = Math.Max(MinPictureSide, Math.Round(picture.Width * scale));
                PictureHeight = Math.Max(MinPictureSide, Math.Round(picture.Height * scale));
            }
            else
            {
                PictureWidth = PictureHeight = isSticker ? MaxStickerSide : MaxPictureWidth;
            }
            var attributes = ((message.Media as MessageMediaDocument)?.Document as Document)?.Attributes ?? new DocumentAttributeBase[0];
            var video = attributes.OfType<DocumentAttributeVideo>().FirstOrDefault();
            IsRound = video != null && video.RoundMessage;
            if (IsRound)
            {
                PictureWidth = PictureHeight = RoundSide;
                RoundSeconds = video.Duration;
                IsUnheard = message.MediaUnread;
            }
            VideoLength = video == null || IsRound || attributes.Any(a => a is DocumentAttributeAnimated) ? null : Texts.Length(video.Duration);
            Picture = picture;
            File = isSticker || message.Media is MessageMediaWebPage ? null : RemoteFile.Of(message);
            var voice = File == null ? null : ((Document)((message.Media as MessageMediaDocument)?.Document))?.Attributes.OfType<DocumentAttributeAudio>().FirstOrDefault(audio => audio.Voice);
            if (voice != null)
            {
                VoiceSeconds = voice.Duration;
                VoiceLength = Texts.Length(voice.Duration);
                IsUnheard = message.MediaUnread;
                Voice = Waveform.Unpack(voice.Waveform);
            }
            var hasName = File != null && voice == null && !IsRound && !(message.Media is MessageMediaPhoto);
            FileName = hasName ? Texts.Describe(message.Media) : null;
            FileInfo = hasName ? Texts.FileSize(File.Size) : null;
        }

        private static string ForwardedFrom(TelegramClient client, MessageFwdHeader header)
        {
            if (header == null)
                return null;
            var from = PeerId.From(header.FromId);
            return Texts.ForwardedFrom(from.IsEmpty ? Texts.Title(header.FromName) : Texts.Title(client.GetTitle(from)));
        }

        private static TextPart[] Plain(string text)
        {
            return TextPart.Split(text, null);
        }
    }
}
