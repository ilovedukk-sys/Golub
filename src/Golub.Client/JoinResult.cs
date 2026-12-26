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

    /// <summary>Ответ на вступление по приглашению.</summary>
    public sealed class InviteAnswer
    {
        internal InviteAnswer(JoinResult result, PeerId chat)
        {
            Result = result;
            Chat = chat;
        }

        public JoinResult Result { get; }

        /// <summary>Чат, в который вступили; пустой, если пока не вступили.</summary>
        public PeerId Chat { get; }
    }
}
