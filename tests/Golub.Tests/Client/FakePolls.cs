using System.Text;
using Golub.Client;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

/// <summary>Опросы и голоса в них.</summary>
sealed partial class FakeTelegram
{
    sealed class FakePoll
    {
        public Poll Poll;
        public int[] Votes;
        public HashSet<int> Own = [];
        public int Correct = -1;
        public string Solution;
        public bool HidesVotes;
    }

    readonly Dictionary<long, FakePoll> _polls = [];

    /// <summary>Сервер называет в обновлениях об опросе и само сообщение, а не только опрос.</summary>
    public bool NamesPollMessage = true;

    /// <param name="votes">Сколько уже проголосовало за каждый ответ.</param>
    public Message Ask(PeerId chat, long id, string question, string[] answers, int[] votes, Action<Poll> change = null, int correct = -1, string solution = null) => _server.Locked(() =>
    {
        var poll = new Poll
        {
            Id = id, Question = Plain(question), Hash = id * 3, Quiz = correct >= 0,
            Answers = [.. answers.Select((text, i) => new PollAnswer { Text = Plain(text), Option = [(byte)i] })],
        };
        change?.Invoke(poll);
        _polls[id] = new() { Poll = poll, Votes = votes, Correct = correct, Solution = solution, HidesVotes = poll.HideResultsUntilClose };
        return Repost(chat, id);
    });

    /// <summary>Ещё одно сообщение с тем же опросом: например, пересланное.</summary>
    public Message Repost(PeerId chat, long id) => _server.Locked(() =>
    {
        var message = NewMessage(_chats[chat], "", chat.IsUser ? chat.Id : 101);
        message.Media = new MessageMediaPoll { Poll = _polls[id].Poll, Results = ResultsOf(_polls[id]) };
        Publish(_chats[chat], new UpdateNewMessage { Message = message });
        return message;
    });

    /// <summary>Проголосовал кто-то другой. Такие результаты сервер рассылает урезанными.</summary>
    public void Vote(PeerId chat, int messageId, long id, int answer) => _server.Locked(() =>
    {
        _polls[id].Votes[answer]++;
        SendNow(Container([Changed(chat, messageId, id, isMin: true)]));
    });

    public void ClosePoll(PeerId chat, int messageId, long id) => _server.Locked(() =>
    {
        var poll = _polls[id];
        poll.Poll = new Poll { Id = id, Question = poll.Poll.Question, Answers = poll.Poll.Answers, Quiz = poll.Poll.Quiz, Hash = poll.Poll.Hash + 1, Closed = true };
        poll.HidesVotes = false;
        var changed = Changed(chat, messageId, id);
        changed.Poll = poll.Poll;
        SendNow(Container([changed]));
    });

    /// <summary>Что сервер ответил бы на вопрос о результатах прямо сейчас.</summary>
    public TLObject PollNow(PeerId chat, int messageId, long id) => _server.Locked(() => (TLObject)Container([Changed(chat, messageId, id)]));

    UpdateMessagePoll Changed(PeerId chat, int messageId, long id, bool isMin = false) => new()
    {
        PollId = id, Results = ResultsOf(_polls[id], isMin), Peer = NamesPollMessage ? chat.ToPeer() : null, MsgId = NamesPollMessage ? messageId : null,
    };

    static PollResults ResultsOf(FakePoll poll, bool isMin = false)
    {
        var isKnown = poll.Own.Count > 0 || poll.Poll.Closed;
        var results = poll.Votes.Select((votes, i) => new PollAnswerVoters
        {
            Option = [(byte)i], Chosen = !isMin && poll.Own.Contains(i), Correct = !isMin && isKnown && poll.Correct == i,
            Voters = poll.HidesVotes ? null : votes, RecentVoters = poll.HidesVotes ? null : [],
        }).ToArray();
        return new()
        {
            Min = isMin, Results = isKnown || isMin ? results : null, TotalVoters = poll.Votes.Sum(),
            Solution = !isMin && isKnown ? poll.Solution : null, SolutionEntities = !isMin && isKnown && poll.Solution != null ? [] : null,
        };
    }

    TLObject AnswerPolls(ServerCall call)
    {
        switch (call.Method)
        {
            case MessagesSendVote.TLId:
                var vote = MessagesSendVote.ReadBody(call.Body);
                var chat = ChatOf(vote.Peer);
                var id = ((MessageMediaPoll)((Message)chat.Messages[vote.MsgId]).Media).Poll.Id;
                var poll = _polls[id];
                if (poll.Poll.Closed)
                    return Error(400, "MESSAGE_POLL_CLOSED");
                if (vote.Options.Length > 1 && !poll.Poll.MultipleChoice)
                    return Error(400, "OPTIONS_TOO_MUCH");
                foreach (var own in poll.Own)
                    poll.Votes[own]--;
                poll.Own = [.. vote.Options.Select(option => (int)option[0])];
                foreach (var own in poll.Own)
                    poll.Votes[own]++;
                return Container([Changed(chat.Id, vote.MsgId, id)]);
            case MessagesGetPollResults.TLId:
                var ask = MessagesGetPollResults.ReadBody(call.Body);
                var asked = ChatOf(ask.Peer);
                return Container([Changed(asked.Id, ask.MsgId, ((MessageMediaPoll)((Message)asked.Messages[ask.MsgId]).Media).Poll.Id)]);
            default:
                return null;
        }
    }
}
