using System.Linq;
using Golub.Client;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>Реакция под сообщением: картинка, число и отметка, что среди поставивших есть пользователь.</summary>
    public sealed class ReactionRow
    {
        private ReactionRow(ReactionCount source, ReactionIcon icon)
        {
            Reaction = source.Reaction;
            Emoji = icon?.Emoji ?? (source.Reaction as ReactionEmoji)?.Emoticon ?? (source.Reaction is ReactionPaid ? "⭐" : "");
            Picture = icon?.Picture;
            Count = Texts.Short(source.Count);
            IsChosen = source.ChosenOrder != null;
        }

        /// <summary>Чем заменить картинку, пока её нет.</summary>
        public string Emoji { get; }

        public RemoteFile Picture { get; }
        public string Count { get; }
        public bool IsChosen { get; }

        internal ReactionBase Reaction { get; }

        /// <summary>За звёзды здесь отреагировать нельзя.</summary>
        public bool CanToggle
        {
            get { return !(Reaction is ReactionPaid); }
        }

        /// <returns>null, если реакций нет.</returns>
        internal static ReactionRow[] Of(Reactions known, MessageReactions reactions)
        {
            // В «Избранном» это метки, а не реакции.
            if (reactions == null || reactions.ReactionsAsTags || reactions.Results.Length == 0)
                return null;
            return reactions.Results.Select(result => new ReactionRow(result, known?.Find(result.Reaction))).ToArray();
        }
    }
}
