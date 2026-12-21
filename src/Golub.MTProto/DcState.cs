namespace Golub.MTProto
{
    /// <summary>То, что нужно сохранить между запусками для одного дата-центра.</summary>
    public sealed class DcState
    {
        public int DcId;

        /// <summary>Секрет: даёт полный доступ к аккаунту. Хранить только в защищённом виде.</summary>
        public byte[] AuthKey;

        public long Salt;

        /// <summary>На сколько секунд часы сервера опережают часы телефона.</summary>
        public int TimeOffset;
    }

    /// <summary>Хранилище ключей. Методы вызываются из фоновых потоков.</summary>
    public interface IDcStateStore
    {
        /// <returns>null, если ключа для этого дата-центра ещё нет.</returns>
        DcState Load(int dcId);

        void Save(DcState state);

        /// <summary>Дата-центр, где находится аккаунт; 0 — ещё неизвестен.</summary>
        int MainDc { get; set; }
    }
}
