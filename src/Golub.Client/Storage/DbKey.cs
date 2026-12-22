using System;

namespace Golub.Client
{
    /// <summary>Номера записаны в файл: менять их нельзя, можно только добавлять новые.</summary>
    internal enum Table
    {
        Common = 1,
        ChannelPts = 2,
        User = 3,
        Group = 4,
        Dialog = 5,
        Message = 6,
        History = 7,
        SeenIn = 8,
        Outgoing = 9,
        Folder = 10,
        DialogNeeded = 11,
        PendingRead = 12,
        File = 13,
        NotifyDefaults = 14,
    }

    internal struct DbKey : IEquatable<DbKey>
    {
        public readonly Table Table;
        public readonly long Id;

        /// <summary>Номер сообщения; для остальных таблиц — 0.</summary>
        public readonly int SubId;

        public DbKey(Table table, long id, int subId = 0)
        {
            Table = table;
            Id = id;
            SubId = subId;
        }

        public bool Equals(DbKey other)
        {
            return Table == other.Table && Id == other.Id && SubId == other.SubId;
        }

        public override bool Equals(object obj)
        {
            return obj is DbKey && Equals((DbKey)obj);
        }

        public override int GetHashCode()
        {
            return ((int)Table * 397 ^ Id.GetHashCode()) * 397 ^ SubId;
        }
    }
}
