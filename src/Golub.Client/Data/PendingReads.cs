using System.Collections.Generic;
using System.Linq;
using Golub.TL;

namespace Golub.Client
{
    /// <summary>
    /// Прочитанное на этом телефоне, о чём сервер ещё не знает. Хранится на диске: пользователь может прочитать чат
    /// без связи и закрыть приложение. Вызывается под общей блокировкой.
    /// </summary>
    internal sealed class PendingReads
    {
        private readonly Database _database;
        private readonly Dictionary<PeerId, Item> _items = new Dictionary<PeerId, Item>();

        public PendingReads(Database database)
        {
            _database = database;
            foreach (var pair in database.All(Table.PendingRead))
            {
                var r = new TLReader(pair.Value);
                _items.Add(new PeerId(pair.Key.Id), new Item(r.ReadInt32(), r.ReadVector(TLReader.ReadInt32), true));
            }
        }

        public List<PeerId> Chats()
        {
            return _items.Keys.ToList();
        }

        /// <returns>null, если сервер знает всё.</returns>
        public Item Of(PeerId chat)
        {
            Item item;
            _items.TryGetValue(chat, out item);
            return item;
        }

        /// <param name="maxId">До какого сообщения прочитан чат; 0 — прочитаны только упоминания.</param>
        public void Add(PeerId chat, int maxId, int[] mentions, bool isCountUnsure)
        {
            var known = Of(chat);
            if (known != null)
            {
                maxId = System.Math.Max(maxId, known.MaxId);
                mentions = known.Mentions.Union(mentions).ToArray();
                isCountUnsure |= known.IsCountUnsure;
            }
            _items[chat] = new Item(maxId, mentions, isCountUnsure);
            var w = new TLWriter();
            w.WriteInt32(maxId);
            w.WriteVector(mentions, "mentions");
            _database.Put(new DbKey(Table.PendingRead, chat.Value), w.ToArray());
        }

        public void Remove(PeerId chat)
        {
            _items.Remove(chat);
            _database.Remove(new DbKey(Table.PendingRead, chat.Value));
        }

        public sealed class Item
        {
            public readonly int MaxId;
            public readonly int[] Mentions;

            /// <summary>Сколько непрочитанных осталось, нужно спросить у сервера, когда он узнает о прочтении.</summary>
            public readonly bool IsCountUnsure;

            public Item(int maxId, int[] mentions, bool isCountUnsure)
            {
                MaxId = maxId;
                Mentions = mentions;
                IsCountUnsure = isCountUnsure;
            }
        }
    }
}
