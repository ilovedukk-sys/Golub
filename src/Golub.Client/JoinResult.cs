namespace Golub.Client
{
    /// <summary>Чем закончилась попытка вступить в канал или группу.</summary>
    public enum JoinResult
    {
        Joined,

        /// <summary>Отправлена заявка: решать будет администратор.</summary>
        Requested,

        /// <summary>Сначала нужно пройти проверку бота в мини-приложении, а показать его здесь негде.</summary>
        NeedsCheck,
    }
}
