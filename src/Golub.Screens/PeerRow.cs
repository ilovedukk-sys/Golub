using System;
using System.Linq;
using Golub.Client;

namespace Golub.Screens
{
    /// <summary>Человек, группа или канал в любом списке: имя и круг с фото или первыми буквами имени.</summary>
    public class PeerRow : Observable
    {
        private const int Colors = 7;

        private string _title;
        private string _subtitle;
        private RemoteFile _photo;

        internal PeerRow(PeerId id)
        {
            Id = id;
        }

        public PeerId Id { get; }

        public string Title
        {
            get { return _title; }
            private set { Set(ref _title, value); }
        }

        /// <summary>Когда был в сети, сколько участников. Заполняется не во всех списках.</summary>
        public string Subtitle
        {
            get { return _subtitle; }
            internal set { Set(ref _subtitle, value); }
        }

        /// <summary>Маленькое фото или null.</summary>
        public RemoteFile Photo
        {
            get { return _photo; }
            private set { Set(ref _photo, value); }
        }

        /// <summary>Первые буквы имени: их видно, пока нет фото.</summary>
        public string Initials { get; private set; }

        /// <summary>Номер цвета круга, от 0 до 6. У одного собеседника он всегда один.</summary>
        public int Color
        {
            get { return (int)(Math.Abs(Id.Id) % Colors); }
        }

        internal static PeerRow Of(TelegramClient client, PeerId id)
        {
            var row = new PeerRow(id);
            row.Show(client);
            row.Subtitle = Texts.Status(client, id, DateTime.UtcNow);
            return row;
        }

        internal void Show(TelegramClient client)
        {
            var isSelf = Id.IsUser && Id.Id == client.Self?.Id;
            var title = isSelf ? Texts.SavedMessages : Texts.Title(client.GetTitle(Id));
            Initials = string.Concat(title.Split(' ').Where(word => word != "" && char.IsLetterOrDigit(word[0])).Take(2).Select(word => char.ToUpper(word[0])));
            Title = title;
            var photo = isSelf ? null : PhotoOf(client, Id, false);
            if (photo?.Identity != Photo?.Identity) // то же фото не загружаем и не перерисовываем
                Photo = photo;
        }

        /// <param name="chat">null — переписки с этим собеседником ещё нет.</param>
        internal static bool IsMuted(ChatItem chat)
        {
            return chat?.MuteUntil > (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        internal static RemoteFile PhotoOf(TelegramClient client, PeerId id, bool isBig)
        {
            return id.IsUser ? RemoteFile.PhotoOf(client.GetUser(id.Id), isBig) : RemoteFile.PhotoOf(client.GetGroup(id), isBig);
        }
    }
}
