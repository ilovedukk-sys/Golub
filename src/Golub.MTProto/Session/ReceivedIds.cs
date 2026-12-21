using System.Collections.Generic;

namespace Golub.MTProto
{
    /// <summary>
    /// Помнит последние полученные сообщения, чтобы повтор не был обработан дважды.
    /// Проверка возраста не нужна: у каждой сессии свой случайный номер, чужой повтор в неё не попадёт.
    /// </summary>
    internal sealed class ReceivedIds
    {
        private const int Capacity = 1000;

        private readonly SortedSet<long> _ids = new SortedSet<long>();

        /// <returns>false, если сообщение уже было или старше всех, о которых есть память.</returns>
        public bool Add(long id)
        {
            if (_ids.Count == Capacity)
            {
                if (id < _ids.Min)
                    return false;
                if (_ids.Add(id))
                    return _ids.Remove(_ids.Min);
                return false;
            }
            return _ids.Add(id);
        }

        public bool Contains(long id)
        {
            return _ids.Contains(id);
        }

        /// <summary>Состояние сообщения для msgs_state_info.</summary>
        public byte StateOf(long id)
        {
            if (_ids.Contains(id))
                return 4; // получено
            if (_ids.Count == 0 || id > _ids.Max)
                return 3; // не получено, номер больше всех известных
            return (byte)(id < _ids.Min ? 1 : 2); // забыто или не получено
        }

        public void Clear()
        {
            _ids.Clear();
        }
    }
}
