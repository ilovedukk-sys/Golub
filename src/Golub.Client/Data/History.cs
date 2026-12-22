using System;
using System.Collections.Generic;
using System.Linq;
using Golub.TL;
using Golub.TL.Api;

namespace Golub.Client
{
    /// <summary>
    /// Последние сообщения каждого чата. Хранится непрерывный хвост: между первым и последним сохранённым
    /// сообщением нет пропусков, а после последнего ничего нового не было. Такой хвост можно показать без сети.
    /// Непрерывность держится на счётчиках обновлений: если они потеряны, хвост нужно сбросить (<see cref="Reset"/>).
    /// Вызывается под общей блокировкой.
    /// </summary>
    internal sealed class History
    {
        /// <summary>Сколько сообщений хранить для одного чата. Остальное загружается по мере прокрутки.</summary>
        internal const int MaxCached = 50;

        private readonly Database _database;
        private readonly Dictionary<PeerId, Tail> _tails = new Dictionary<PeerId, Tail>();

        // В обычных группах и личных чатах нумерация общая, и сервер сообщает об удалении без указания чата.
        private readonly Dictionary<int, PeerId> _chatOf = new Dictionary<int, PeerId>();

        public History(Database database)
        {
            _database = database;
            foreach (var pair in database.All(Table.Message))
            {
                var chat = new PeerId(pair.Key.Id);
                TailOf(chat).Ids.Add(pair.Key.SubId);
                if (!chat.IsChannel)
                    _chatOf[pair.Key.SubId] = chat;
            }
            foreach (var tail in _tails)
            {
                tail.Value.Ids.Sort();
                tail.Value.HasStart = database.Get(new DbKey(Table.History, tail.Key.Value)) != null;
            }
        }

        public MessageBase Get(PeerId chat, int id)
        {
            var stored = _database.Get(Key(chat, id));
            return stored == null ? null : MessageBase.Read(new TLReader(stored));
        }

        /// <returns>Пустой адрес, если такого сообщения в кэше нет.</returns>
        public PeerId ChatOf(int id)
        {
            PeerId chat;
            _chatOf.TryGetValue(id, out chat);
            return chat;
        }

        /// <returns>Номер последнего сообщения или 0, если хвоста нет.</returns>
        public int LastId(PeerId chat)
        {
            Tail tail;
            return _tails.TryGetValue(chat, out tail) && tail.Ids.Count > 0 ? tail.Ids[tail.Ids.Count - 1] : 0;
        }

        /// <summary>Добавляет сообщение, о котором сообщил сервер. Вызывать в порядке обновлений.</summary>
        /// <returns>false, если такое сообщение уже есть.</returns>
        public bool Add(PeerId chat, MessageBase message)
        {
            var tail = TailOf(chat);
            var id = message.Id();
            var index = tail.Ids.BinarySearch(id);
            var isNew = index < 0;
            // Старше хвоста: такое сообщение загрузится вместе с остальной историей.
            if (isNew && ~index == 0 && tail.Ids.Count > 0 && !tail.HasStart)
                return true;
            if (isNew)
                tail.Ids.Insert(~index, id);
            Store(chat, message);
            Trim(chat, tail);
            return isNew;
        }

        /// <summary>Заменяет сообщение, если оно есть в кэше: его изменили.</summary>
        public bool Replace(PeerId chat, MessageBase message)
        {
            var tail = TailOf(chat);
            if (tail.Loading > 0)
                tail.ChangedWhileLoading[message.Id()] = message;
            if (_database.Get(Key(chat, message.Id())) == null)
                return false;
            Store(chat, message);
            return true;
        }

        /// <returns>Удалённое сообщение или null, если в кэше его не было.</returns>
        public MessageBase Remove(PeerId chat, int id)
        {
            Tail tail;
            if (_tails.TryGetValue(chat, out tail) && tail.Loading > 0)
                tail.ChangedWhileLoading[id] = null;
            var message = Get(chat, id);
            if (message == null)
                return null;
            tail.Ids.Remove(id);
            Delete(chat, id);
            return message;
        }

        /// <summary>
        /// Удалено сообщение личного чата или обычной группы, которого в кэше нет. Чат неизвестен, но страница
        /// с этим сообщением уже может идти с сервера.
        /// </summary>
        public void RemoveUnknown(int id)
        {
            foreach (var tail in _tails.Where(t => !t.Key.IsChannel && t.Value.Loading > 0))
                tail.Value.ChangedWhileLoading[id] = null;
        }

        /// <summary>Забывает хвост: после него могли быть сообщения, о которых клиент не узнал.</summary>
        public void Reset(PeerId chat)
        {
            Tail tail;
            if (!_tails.TryGetValue(chat, out tail))
                return;
            foreach (var id in tail.Ids)
                Delete(chat, id);
            tail.Ids.Clear();
            SetStart(chat, tail, false);
        }

        public List<PeerId> Chats()
        {
            return _tails.Keys.ToList();
        }

        public int[] Ids(PeerId chat)
        {
            Tail tail;
            return _tails.TryGetValue(chat, out tail) ? tail.Ids.ToArray() : new int[0];
        }

        /// <summary>Номера сохранённых сообщений новее указанного, по возрастанию.</summary>
        /// <returns>null, если хвост начинается позже и ответ был бы неполным.</returns>
        public List<int> After(PeerId chat, int id)
        {
            Tail tail;
            if (!_tails.TryGetValue(chat, out tail) || tail.Ids.Count == 0 || tail.Ids[0] > id && !tail.HasStart)
                return null;
            return tail.Ids.Where(i => i > id).ToList();
        }

        /// <summary>Страница из кэша: сообщения старше <paramref name="before"/> (0 — самые новые), от новых к старым.</summary>
        public HistoryPage Read(PeerId chat, int before, int limit)
        {
            Tail tail;
            if (!_tails.TryGetValue(chat, out tail))
                return new HistoryPage(new MessageBase[0], false, false);
            var end = tail.Ids.Count;
            if (before != 0 && (end = tail.Ids.BinarySearch(before)) < 0)
                end = ~end;
            var start = Math.Max(0, end - limit);
            var messages = new MessageBase[end - start];
            for (var i = 0; i < messages.Length; i++)
                messages[i] = Get(chat, tail.Ids[end - 1 - i]);
            var hasStart = start == 0 && tail.HasStart;
            // Если before старше хвоста, между ними могут быть сообщения, которых в кэше нет.
            return new HistoryPage(messages, hasStart, messages.Length == limit || hasStart);
        }

        #region Загрузка с сервера

        /// <summary>С этого момента запоминаются изменения и удаления: ответ сервера может быть старее их.</summary>
        public void BeginLoading(PeerId chat)
        {
            TailOf(chat).Loading++;
        }

        /// <summary>Содержимое сообщения просмотрели, но в кэше его нет: оно может быть в ответе, который ещё идёт.</summary>
        public void ReadWhileLoading(PeerId chat, int id)
        {
            Tail tail;
            if (_tails.TryGetValue(chat, out tail) && tail.Loading > 0)
                tail.ReadWhileLoading.Add(id);
        }

        /// <summary>Сообщение удалили, пока шёл ответ, в котором оно ещё есть.</summary>
        public bool IsDeletedWhileLoading(PeerId chat, int id)
        {
            Tail tail;
            MessageBase changed;
            return _tails.TryGetValue(chat, out tail) && tail.ChangedWhileLoading.TryGetValue(id, out changed) && changed == null;
        }

        public void EndLoading(PeerId chat)
        {
            var tail = TailOf(chat);
            if (--tail.Loading > 0)
                return;
            tail.ChangedWhileLoading.Clear();
            tail.ReadWhileLoading.Clear();
        }

        /// <summary>
        /// Продолжает хвост в прошлое страницей, полученной от сервера. Пока она шла, сообщения из неё могли
        /// удалить или изменить: то, что известно из обновлений, новее.
        /// </summary>
        /// <param name="before">С какого сообщения запрашивалась страница; 0 — с самого нового.</param>
        /// <param name="hasStart">Страница доходит до начала переписки.</param>
        /// <returns>Страница без удалённых сообщений, от новых к старым.</returns>
        public MessageBase[] Extend(PeerId chat, int before, MessageBase[] page, bool hasStart, bool canCache)
        {
            var tail = TailOf(chat);
            var messages = page.Where(m => !(m is MessageEmpty)).Select(m => Newest(chat, tail, m)).Where(m => m != null).ToArray();
            var isAdjacent = before == 0 || tail.Ids.Count > 0 && before >= tail.Ids[0];
            if (!canCache || !isAdjacent)
                return messages;

            foreach (var message in messages)
            {
                var index = tail.Ids.BinarySearch(message.Id());
                if (index < 0)
                    tail.Ids.Insert(~index, message.Id());
                Store(chat, message);
            }
            if (hasStart)
                SetStart(chat, tail, true);
            Trim(chat, tail);
            return messages;
        }

        // null — сообщение уже удалено.
        private MessageBase Newest(PeerId chat, Tail tail, MessageBase loaded)
        {
            if (tail.ReadWhileLoading.Contains(loaded.Id()))
                loaded.SetContentRead();
            MessageBase known;
            if (tail.ChangedWhileLoading.TryGetValue(loaded.Id(), out known))
                return known;
            known = Get(chat, loaded.Id());
            return ((known as Message)?.EditDate ?? 0) > ((loaded as Message)?.EditDate ?? 0) ? known : loaded;
        }

        #endregion

        private Tail TailOf(PeerId chat)
        {
            Tail tail;
            if (!_tails.TryGetValue(chat, out tail))
                _tails.Add(chat, tail = new Tail());
            return tail;
        }

        private void Trim(PeerId chat, Tail tail)
        {
            var extra = tail.Ids.Count - MaxCached;
            if (extra <= 0)
                return;
            foreach (var id in tail.Ids.Take(extra))
                Delete(chat, id);
            tail.Ids.RemoveRange(0, extra);
            SetStart(chat, tail, false);
        }

        private void SetStart(PeerId chat, Tail tail, bool hasStart)
        {
            tail.HasStart = hasStart;
            var key = new DbKey(Table.History, chat.Value);
            if (hasStart)
                _database.Put(key, new byte[0]);
            else
                _database.Remove(key);
        }

        private void Store(PeerId chat, MessageBase message)
        {
            // Сервер мог собрать ответ раньше, чем узнал, что сообщение просмотрели здесь.
            if (Get(chat, message.Id()).IsContentRead())
                message.SetContentRead();
            _database.Put(Key(chat, message.Id()), message);
            if (!chat.IsChannel)
                _chatOf[message.Id()] = chat;
        }

        private void Delete(PeerId chat, int id)
        {
            _database.Remove(Key(chat, id));
            if (!chat.IsChannel)
                _chatOf.Remove(id);
        }

        private static DbKey Key(PeerId chat, int id)
        {
            return new DbKey(Table.Message, chat.Value, id);
        }

        private sealed class Tail
        {
            /// <summary>По возрастанию.</summary>
            public readonly List<int> Ids = new List<int>();

            /// <summary>Новое состояние сообщений; null — удалено.</summary>
            public readonly Dictionary<int, MessageBase> ChangedWhileLoading = new Dictionary<int, MessageBase>();

            public readonly HashSet<int> ReadWhileLoading = new HashSet<int>();

            /// <summary>Первое сообщение хвоста — первое во всей переписке.</summary>
            public bool HasStart;

            public int Loading;
        }
    }

    /// <summary>Часть переписки, от новых сообщений к старым.</summary>
    public sealed class HistoryPage
    {
        internal HistoryPage(MessageBase[] messages, bool hasStart, bool isComplete)
        {
            Messages = messages;
            HasStart = hasStart;
            IsComplete = isComplete;
        }

        public MessageBase[] Messages { get; }

        /// <summary>Старше этих сообщений в чате ничего нет.</summary>
        public bool HasStart { get; }

        /// <summary>false — страница взята из кэша и в ней может быть меньше сообщений, чем просили.</summary>
        public bool IsComplete { get; }
    }
}
