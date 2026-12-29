using System;
using System.Collections.Generic;
using System.Linq;
using Golub.TL;
using Golub.TL.Api;

namespace Golub.Client
{
    /// <summary>Голосовое сообщение: его длина и рисунок громкости.</summary>
    public sealed class VoiceInfo
    {
        /// <param name="waveform">До ста чисел от 0 до 31, по пять бит на число.</param>
        public VoiceInfo(int seconds, byte[] waveform)
        {
            Seconds = seconds;
            Waveform = waveform;
        }

        public int Seconds { get; }
        public byte[] Waveform { get; }
    }

    /// <summary>Видеосообщение-кружок: длина и сторона квадрата в точках.</summary>
    public sealed class RoundInfo
    {
        public RoundInfo(double seconds, int side)
        {
            Seconds = seconds;
            Side = side;
        }

        public double Seconds { get; }
        public int Side { get; }
    }

    /// <summary>
    /// Вложение неотправленного сообщения. Его копия лежит в папке файлов, пока сообщение не доставлено: оригинал
    /// могли удалить, а приложение — закрыть.
    /// </summary>
    public sealed class OutgoingFile
    {
        // Требования сервера: https://core.telegram.org/api/files#uploading-files
        private const int MinPartSize = 1 << 16;
        private const int MaxPartSize = 1 << 19;
        private const int MaxParts = 4000;
        private const long MaxSmallSize = 10 << 20;

        private const int PhotoKind = 1;
        private const int VoiceKind = 2;
        private const int RoundKind = 3;

        internal OutgoingFile(string name, string mimeType, long size, bool isPhoto, VoiceInfo voice = null, RoundInfo round = null)
        {
            Voice = voice;
            Round = round;
            Name = name;
            MimeType = mimeType;
            Size = size;
            IsPhoto = isPhoto;
            PartSize = MinPartSize;
            while (PartSize < MaxPartSize && CountParts(size, PartSize) > MaxParts)
                PartSize *= 2;
        }

        public string Name { get; }
        public string MimeType { get; }
        public long Size { get; }

        /// <summary>Отправить как фото: сервер уменьшит и пережмёт его. Иначе файл дойдёт без изменений.</summary>
        public bool IsPhoto { get; }

        /// <summary>Это запись голоса; null — обычный файл.</summary>
        public VoiceInfo Voice { get; }

        /// <summary>Это кружок; null — обычный файл.</summary>
        public RoundInfo Round { get; }

        /// <summary>Сколько байт уже на сервере.</summary>
        public long Uploaded
        {
            get { return Math.Min(Size, (long)UploadedParts * PartSize); }
        }

        public bool IsUploaded
        {
            get { return UploadedParts == Parts; }
        }

        /// <summary>Под этим номером сервер собирает части.</summary>
        internal long FileId { get; private set; }

        internal int PartSize { get; }

        /// <summary>Части загружаются по порядку, поэтому достаточно их числа.</summary>
        internal int UploadedParts { get; set; }

        /// <summary>Сколько раз загрузку пришлось начинать заново.</summary>
        internal int Restarts { get; set; }

        internal int Parts
        {
            get { return CountParts(Size, PartSize); }
        }

        /// <summary>Большие файлы загружаются другим методом и иначе называются в сообщении.</summary>
        internal bool IsBig
        {
            get { return Size > MaxSmallSize; }
        }

        /// <summary>Начинает загрузку с первой части: сервер хранит части недолго.</summary>
        internal void Start(long fileId)
        {
            if (FileId != 0)
                Restarts++;
            FileId = fileId;
            UploadedParts = 0;
        }

        internal static OutgoingFile Read(TLReader r)
        {
            var name = r.ReadString();
            var mimeType = r.ReadString();
            var size = r.ReadInt64();
            var kind = r.ReadInt32();
            var voice = kind == VoiceKind ? new VoiceInfo(r.ReadInt32(), r.ReadBytes()) : null;
            var round = kind == RoundKind ? new RoundInfo(r.ReadInt32() / 1000.0, r.ReadInt32()) : null;
            return new OutgoingFile(name, mimeType, size, kind == PhotoKind, voice, round)
            {
                FileId = r.ReadInt64(),
                UploadedParts = r.ReadInt32(),
            };
        }

        internal void Write(TLWriter w)
        {
            w.WriteString(Name, "name");
            w.WriteString(MimeType, "mimeType");
            w.WriteInt64(Size);
            w.WriteInt32(IsPhoto ? PhotoKind : Voice != null ? VoiceKind : Round != null ? RoundKind : 0);
            if (Voice != null)
            {
                w.WriteInt32(Voice.Seconds);
                w.WriteBytes(Voice.Waveform, "waveform");
            }
            if (Round != null)
            {
                w.WriteInt32((int)Math.Round(Round.Seconds * 1000));
                w.WriteInt32(Round.Side);
            }
            w.WriteInt64(FileId);
            w.WriteInt32(UploadedParts);
        }

        private static int CountParts(long size, int partSize)
        {
            return (int)Math.Min(int.MaxValue, (size + partSize - 1) / partSize);
        }
    }

    /// <summary>Сообщение, которое пользователь отправил, а сервер ещё не подтвердил.</summary>
    public sealed class OutgoingMessage
    {
        private const int VersionWithoutFiles = 1;
        private const int VersionWithoutStickers = 2;
        private const int VersionWithoutAlbums = 3;
        private const int Version = 4;

        internal OutgoingMessage(long randomId, int number, PeerId chat, string text, OutgoingFile file, Sticker sticker, int? replyTo, int date, long albumId = 0)
        {
            AlbumId = albumId;
            RandomId = randomId;
            Number = number;
            Chat = chat;
            Text = text;
            File = file;
            Sticker = sticker;
            ReplyTo = replyTo;
            Date = date;
        }

        /// <summary>
        /// По этому числу сервер узнаёт повторную отправку и не создаёт вторую копию. Пока сообщение не доставлено,
        /// менять его нельзя.
        /// </summary>
        public long RandomId { get; }

        public PeerId Chat { get; }

        /// <summary>Текст сообщения или подпись к файлу.</summary>
        public string Text { get; }

        /// <summary>Вложение или null.</summary>
        public OutgoingFile File { get; }

        /// <summary>Стикер или null. Загружать его не нужно: он уже на сервере.</summary>
        public Sticker Sticker { get; }

        /// <summary>На какое сообщение отвечает.</summary>
        public int? ReplyTo { get; }

        /// <summary>Когда написано, по часам сервера.</summary>
        public int Date { get; }

        /// <summary>Почему не отправлено, например CHAT_WRITE_FORBIDDEN; null — отправляется.</summary>
        public string Error { get; internal set; }

        /// <summary>Одинаков у фото, которые отправлены вместе; 0 — сообщение само по себе.</summary>
        public long AlbumId { get; }

        /// <summary>Фото альбома, уже сохранённое сервером: осталось отправить их все одним запросом. null — ещё нет.</summary>
        internal InputMediaBase Prepared { get; set; }

        /// <summary>Порядок отправки.</summary>
        internal int Number { get; }

        /// <summary>Номер, который присвоил сервер. Само сообщение придёт обновлением.</summary>
        internal int SentId { get; set; }

        /// <summary>Имя копии вложения в папке файлов.</summary>
        internal string FileName
        {
            get { return FileNameOf(RandomId); }
        }

        /// <summary>Ждёт отправки, и сервер её пока не запрещал.</summary>
        internal bool IsWaiting
        {
            get { return Error == null && SentId == 0; }
        }

        internal static string FileNameOf(long randomId)
        {
            return "o" + randomId.ToString("x");
        }

        internal static OutgoingMessage Read(TLReader r, long randomId)
        {
            var version = r.ReadInt32();
            if (version < VersionWithoutFiles || version > Version)
                throw new TLException("Неизвестная версия неотправленного сообщения: " + version);
            var number = r.ReadInt32();
            var chat = new PeerId(r.ReadInt64());
            var replyTo = r.ReadInt32();
            var date = r.ReadInt32();
            var sentId = r.ReadInt32();
            var error = r.ReadString();
            var text = r.ReadString();
            var file = version > VersionWithoutFiles && r.ReadInt32() != 0 ? OutgoingFile.Read(r) : null;
            var sticker = version > VersionWithoutStickers && r.ReadInt32() != 0 ? Sticker.Read(r) : null;
            var albumId = version > VersionWithoutAlbums ? r.ReadInt64() : 0;
            return new OutgoingMessage(randomId, number, chat, text, file, sticker, replyTo == 0 ? (int?)null : replyTo, date, albumId)
            {
                SentId = sentId,
                Error = error == "" ? null : error,
            };
        }

        internal byte[] ToBytes()
        {
            var w = new TLWriter();
            w.WriteInt32(Version);
            w.WriteInt32(Number);
            w.WriteInt64(Chat.Value);
            w.WriteInt32(ReplyTo ?? 0);
            w.WriteInt32(Date);
            w.WriteInt32(SentId);
            w.WriteString(Error ?? "", "error");
            w.WriteString(Text, "text");
            w.WriteInt32(File == null ? 0 : 1);
            File?.Write(w);
            w.WriteInt32(Sticker == null ? 0 : 1);
            Sticker?.Write(w);
            w.WriteInt64(AlbumId);
            return w.ToArray();
        }
    }

    /// <summary>
    /// Неотправленные сообщения. Они переживают перезапуск и даже обновление схемы, поэтому записаны
    /// в собственном формате, а не в TL. Вызывается под общей блокировкой.
    /// </summary>
    internal sealed class Outgoing
    {
        private readonly Database _database;
        private readonly Dictionary<long, OutgoingMessage> _messages = new Dictionary<long, OutgoingMessage>();

        public Outgoing(Database database)
        {
            _database = database;
            foreach (var pair in database.All(Table.Outgoing))
                _messages.Add(pair.Key.Id, OutgoingMessage.Read(new TLReader(pair.Value), pair.Key.Id));
        }

        /// <summary>Сообщение убрано из очереди; второй аргумент — доставленное сообщение или null.</summary>
        public event Action<OutgoingMessage, MessageBase> Removed;

        public OutgoingMessage Add(long randomId, PeerId chat, string text, OutgoingFile file, Sticker sticker, int? replyTo, int date, long albumId = 0)
        {
            var number = _messages.Count == 0 ? 1 : _messages.Values.Max(m => m.Number) + 1;
            var message = new OutgoingMessage(randomId, number, chat, text, file, sticker, replyTo, date, albumId);
            _messages.Add(randomId, message);
            Save(message);
            return message;
        }

        public OutgoingMessage Find(long randomId)
        {
            OutgoingMessage message;
            _messages.TryGetValue(randomId, out message);
            return message;
        }

        public OutgoingMessage FindSent(PeerId chat, int id)
        {
            return _messages.Values.FirstOrDefault(m => m.SentId == id && m.Chat == chat);
        }

        /// <summary>То же, когда чат неизвестен: в личных чатах и обычных группах нумерация общая.</summary>
        public OutgoingMessage FindSent(int id)
        {
            return _messages.Values.FirstOrDefault(m => m.SentId == id && !m.Chat.IsChannel);
        }

        /// <summary>Очередь чата по порядку отправки.</summary>
        public List<OutgoingMessage> Of(PeerId chat)
        {
            return _messages.Values.Where(m => m.Chat == chat).OrderBy(m => m.Number).ToList();
        }

        /// <summary>
        /// Что отправлять следующим. Пока файл загружается, написанный после него текст уходит вперёд,
        /// но сами файлы идут по порядку.
        /// </summary>
        public OutgoingMessage Next(PeerId chat)
        {
            var isFileAhead = false;
            foreach (var message in Of(chat).Where(m => m.IsWaiting))
            {
                if (message.File == null || !isFileAhead && AlbumOf(message).TrueForAll(m => m.File.IsUploaded))
                    return message;
                isFileAhead = true;
            }
            return null;
        }

        /// <summary>Ещё не отправленные фото того же альбома по порядку, а без альбома — само сообщение.</summary>
        public List<OutgoingMessage> AlbumOf(OutgoingMessage message)
        {
            return message.AlbumId == 0 ? new List<OutgoingMessage> { message } : Of(message.Chat).Where(m => m.IsWaiting && m.AlbumId == message.AlbumId).ToList();
        }

        public List<OutgoingMessage> WithFiles()
        {
            return _messages.Values.Where(m => m.File != null).OrderBy(m => m.Number).ToList();
        }

        public List<PeerId> Chats()
        {
            return _messages.Values.Select(m => m.Chat).Distinct().ToList();
        }

        public void Save(OutgoingMessage message)
        {
            if (Find(message.RandomId) != message)
                return; // пока шла загрузка, сообщение убрали из очереди
            _database.Put(new DbKey(Table.Outgoing, message.RandomId), message.ToBytes());
        }

        public void Remove(OutgoingMessage message, MessageBase sent = null)
        {
            _messages.Remove(message.RandomId);
            _database.Remove(new DbKey(Table.Outgoing, message.RandomId));
            Removed?.Invoke(message, sent);
        }
    }
}
