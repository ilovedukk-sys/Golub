using System;
using System.Linq;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>Ответ в опросе.</summary>
    public sealed class PollOption : Observable
    {
        private bool _isSelected;

        internal PollOption(byte[] id, string text)
        {
            Id = id;
            Text = text;
        }

        public string Text { get; }

        /// <summary>Доля голосов от 0 до 1; null — результатов ещё не видно.</summary>
        public double? Share { get; internal set; }

        /// <summary>Доля словами: «45 %»; пусто — результатов ещё не видно.</summary>
        public string Percent
        {
            get { return Share == null ? "" : Math.Round(Share.Value * 100) + " %"; }
        }

        /// <summary>За этот ответ пользователь уже проголосовал.</summary>
        public bool IsChosen { get; internal set; }

        /// <summary>Верный ответ викторины. Известен, только когда ответ уже дан.</summary>
        public bool IsCorrect { get; internal set; }

        /// <summary>Отмечен, но голос ещё не отправлен: в опросе с несколькими ответами.</summary>
        public bool IsSelected
        {
            get { return _isSelected; }
            internal set { Set(ref _isSelected, value); }
        }

        internal byte[] Id { get; }
    }

    /// <summary>Опрос или викторина. При новых результатах создаётся заново.</summary>
    public sealed class PollRow
    {
        private readonly Poll _poll;

        private PollRow(Poll poll, PollResults results, PollRow old)
        {
            _poll = poll;
            var voters = results?.Results ?? new PollAnswerVoters[0];
            IsVoted = voters.Any(item => item.Chosen);
            Options = poll.Answers.OfType<PollAnswer>().Select(answer =>
            {
                var result = voters.FirstOrDefault(item => item.Option.SequenceEqual(answer.Option));
                return new PollOption(answer.Option, answer.Text.Text)
                {
                    IsChosen = result?.Chosen == true, IsCorrect = result?.Correct == true,
                    // Число голосов сервер присылает не всегда: автор мог скрыть результаты до конца опроса.
                    Share = (IsVoted || poll.Closed) && result?.Voters != null ? (double)result.Voters.Value / Math.Max(1, results.TotalVoters ?? 0) : (double?)null,
                    IsSelected = !IsVoted && !poll.Closed && old?.Options.FirstOrDefault(option => option.Id.SequenceEqual(answer.Option))?.IsSelected == true,
                };
            }).ToArray();
            Total = results?.TotalVoters > 0 ? Texts.Votes(results.TotalVoters.Value) : Texts.NoVotes;
            Explanation = IsVoted || poll.Closed ? results?.Solution : null;
        }

        public string Question
        {
            get { return _poll.Question.Text; }
        }

        /// <summary>Вид: анонимный, открытый, викторина или завершённый.</summary>
        public string Kind
        {
            get { return Texts.PollKind(_poll); }
        }

        public PollOption[] Options { get; }

        /// <summary>«15 голосов».</summary>
        public string Total { get; }

        /// <summary>Пояснение к верному ответу викторины или null.</summary>
        public string Explanation { get; }

        public bool IsVoted { get; }

        public bool CanVote
        {
            get { return !IsVoted && !_poll.Closed; }
        }

        /// <summary>Можно выбрать несколько ответов: тогда голос отправляет отдельная кнопка.</summary>
        public bool IsMultiple
        {
            get { return _poll.MultipleChoice; }
        }

        internal bool CanRetract
        {
            get { return IsVoted && !_poll.Closed && !_poll.Quiz && !_poll.RevotingDisabled; }
        }

        internal bool IsClosed
        {
            get { return _poll.Closed; }
        }

        internal long Id
        {
            get { return _poll.Id; }
        }

        internal long Hash
        {
            get { return _poll.Hash; }
        }

        /// <param name="old">Что было на экране: отмеченные, но ещё не отправленные ответы сохраняются.</param>
        /// <returns>null, если в сообщении нет опроса.</returns>
        internal static PollRow Of(MessageMediaPoll media, PollRow old)
        {
            return media == null ? null : new PollRow(media.Poll, media.Results, old?.Id == media.Poll.Id ? old : null);
        }
    }
}
