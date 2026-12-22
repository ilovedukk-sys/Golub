namespace Golub.Client
{
    /// <summary>Имена людей, групп и каналов. Их знает и открытый клиент, и короткая фоновая проверка.</summary>
    public interface IPeerNames
    {
        /// <summary>Владелец аккаунта; 0 — вход не выполнен.</summary>
        long SelfId { get; }

        /// <returns>Имя или название; null, если о собеседнике ничего не известно.</returns>
        string GetTitle(PeerId id);
    }
}
