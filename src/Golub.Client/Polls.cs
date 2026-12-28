using System.Linq;
using Golub.TL.Api;

namespace Golub.Client
{
    /// <summary>Опросы: как новые результаты ложатся на известные.</summary>
    public static class Polls
    {
        /// <returns>null, если в сообщении нет опроса.</returns>
        public static MessageMediaPoll Of(MessageBase message)
        {
            return (message as Message)?.Media as MessageMediaPoll;
        }

        /// <summary>Применяет обновление к сообщению с этим опросом.</summary>
        public static void Merge(Message message, UpdateMessagePoll update)
        {
            var known = Of(message);
            if (known == null || known.Poll.Id != update.PollId)
                return;
            // Сообщение могло уже попасть на экран, поэтому прежние объекты не меняются.
            message.Media = new MessageMediaPoll
            {
                Poll = update.Poll ?? known.Poll, Results = Merge(known.Results, update.Results), AttachedMedia = known.AttachedMedia,
            };
        }

        // Урезанные результаты (min) сервер рассылает всем одинаковые: за что голосовал сам пользователь и какой ответ верный, в них не сказано.
        private static PollResults Merge(PollResults known, PollResults fresh)
        {
            if (!fresh.Min || known?.Results == null)
                return fresh;
            if (fresh.Results == null)
                return known;
            return new PollResults
            {
                Results = fresh.Results.Select(item =>
                {
                    var old = known.Results.FirstOrDefault(other => other.Option.SequenceEqual(item.Option));
                    return new PollAnswerVoters { Option = item.Option, Voters = item.Voters, RecentVoters = item.RecentVoters, Chosen = old?.Chosen == true, Correct = old?.Correct == true };
                }).ToArray(),
                TotalVoters = fresh.TotalVoters ?? known.TotalVoters, RecentVoters = fresh.RecentVoters ?? known.RecentVoters,
                Solution = fresh.Solution ?? known.Solution, SolutionEntities = fresh.Solution == null ? known.SolutionEntities : fresh.SolutionEntities,
            };
        }
    }
}
