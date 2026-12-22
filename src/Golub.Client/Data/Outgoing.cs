using System.Collections.Generic;
using System.Linq;
using Golub.TL;

namespace Golub.Client
{
    /// <summary>Сообщение, которое пользователь отправил, а сервер ещё не подтвердил.</summary>
    public sealed class OutgoingMessage
    {
        internal OutgoingMessage(long randomId, int number, PeerId chat, string text, int? replyTo, int date)
        {
            RandomId = randomId;
            Number = number;
            Chat = chat;
            Text = text;
            ReplyTo = replyTo;
            Date = date;
        }

        /// <summary>
        /// По этому числу сервер узнаёт повторную отправку и не создаёт вторую копию. Пока сообщение не доставлено,
        /// менять его нельзя.
        /// </summary>
        public long RandomId { get; }

        public PeerId Chat { get; }
        public string Text { get; }

        /// <summary>На какое сообщение отвечает.</summary>
        public int? ReplyTo { get; }

        /// <summary>Когда написано, по часам сервера.</summary>
        public int Date { get; }

        /// <summary>Почему не отправлено, например CHAT_WRITE_FORBIDDEN; null — отправляется.</summary>
        public string Error { get; internal set; }

        /// <summary>Порядок отправки.</summary>
        internal int Number { get; }

        /// <summary>Номер, который присвоил сервер. Само сообщение придёт обновлением.</summary>
        internal int SentId { get; set; }

        internal static OutgoingMessage Read(TLReader r, long randomId)
        {
            var version = r.ReadInt32();
            if (version != 1)
                throw new TLException("Неизвестная версия неотправленного сообщения: " + version);
            var number = r.ReadInt32();
            var chat = new PeerId(r.ReadInt64());
            var replyTo = r.ReadInt32();
            var date = r.ReadInt32();
            var sentId = r.ReadInt32();
            var error = r.ReadString();
            return new OutgoingMessage(randomId, number, chat, r.ReadString(), replyTo == 0 ? (int?)null : replyTo, date)
            {
                SentId = sentId,
                Error = error == "" ? null : error,
            };
        }

        internal byte[] ToBytes()
        {
            var w = new TLWriter();
            w.WriteInt32(1);
            w.WriteInt32(Number);
            w.WriteInt64(Chat.Value);
            w.WriteInt32(ReplyTo ?? 0);
            w.WriteInt32(Date);
            w.WriteInt32(SentId);
            w.WriteString(Error ?? "", "error");
            w.WriteString(Text, "text");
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

        public OutgoingMessage Add(long randomId, PeerId chat, string text, int? replyTo, int date)
        {
            var number = _messages.Count == 0 ? 1 : _messages.Values.Max(m => m.Number) + 1;
            var message = new OutgoingMessage(randomId, number, chat, text, replyTo, date);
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

        public List<PeerId> Chats()
        {
            return _messages.Values.Select(m => m.Chat).Distinct().ToList();
        }

        public void Save(OutgoingMessage message)
        {
            _database.Put(new DbKey(Table.Outgoing, message.RandomId), message.ToBytes());
        }

        public void Remove(OutgoingMessage message)
        {
            _messages.Remove(message.RandomId);
            _database.Remove(new DbKey(Table.Outgoing, message.RandomId));
        }
    }
}
