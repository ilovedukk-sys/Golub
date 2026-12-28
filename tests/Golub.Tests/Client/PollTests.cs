using Golub.Client;
using Golub.Screens;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

/// <summary>Опросы: голосование и результаты.</summary>
public class PollTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly UiThread _ui = new();
    readonly PeerId _channel, _group;

    public PollTests()
    {
        Telegram.Receive(Telegram.AddUser(101, "Анна"), "привет");
        _group = Telegram.AddGroup(201, "Группа");
        _channel = Telegram.AddChannel(301, "Супергруппа");
    }

    ChatScreen Open(TelegramClient client, PeerId chat)
    {
        var screen = _ui.Run(() => new ChatScreen(client, chat));
        _ui.Run(screen.OpenAsync).GetAwaiter().GetResult();
        return screen;
    }

    /// <summary>Опрос так, как его увидит человек.</summary>
    string Show(ChatScreen screen, int index = 0) => _ui.Run(() =>
    {
        var poll = screen.Rows[index].Poll;
        return string.Join(", ", poll.Options.Select(o => (o.IsSelected ? "●" : "") + (o.IsChosen ? "*" : "") + (o.IsCorrect ? "!" : "") + o.Text + (o.Percent == "" ? "" : " " + o.Percent))) + "; " + poll.Total;
    });

    async Task Expect(ChatScreen screen, string poll, int index = 0)
    {
        for (var i = 0; i < 300 && Show(screen, index) != poll; i++)
            await Task.Delay(10, Token);
        Assert.Equal(poll, Show(screen, index));
        Assert.Null(screen.Error);
        Assert.Empty(_ui.Errors);
    }

    Task Choose(ChatScreen screen, int option, int index = 0) => _ui.Run(() => screen.ChooseAsync(screen.Rows[index], screen.Rows[index].Poll.Options[option]));

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Vote_is_counted_and_survives_the_votes_of_others(bool namesMessage)
    {
        Telegram.NamesPollMessage = namesMessage;
        var message = Telegram.Ask(_channel, 900, "Чай или кофе?", ["Чай", "Кофе"], [1, 2]);
        var client = await LogInAsync();
        var screen = Open(client, _channel);
        Assert.Equal(("Чай или кофе?", "анонимный опрос"), (screen.Rows[0].Poll.Question, screen.Rows[0].Poll.Kind));
        Assert.Empty(screen.Rows[0].Text); // вопрос не повторяется ещё и текстом
        await Expect(screen, "Чай, Кофе; 3 голоса");
        await Choose(screen, 0);
        await Expect(screen, "*Чай 50 %, Кофе 50 %; 4 голоса");
        Telegram.Vote(_channel, message.Id, 900, 1); // урезанные результаты: о своём голосе в них ни слова
        await Expect(screen, "*Чай 40 %, Кофе 60 %; 5 голосов");
        await Choose(screen, 1); // второй раз голосовать нельзя
        Assert.Equal(1, Telegram.Methods.Count(m => m == MessagesSendVote.TLId));

        await Synced(client);
        client = await ReopenAsync(client);
        screen = Open(client, _channel);
        await Expect(screen, "*Чай 40 %, Кофе 60 %; 5 голосов");
        Assert.True(screen.CanRetract(screen.Rows[0]));
        await _ui.Run(() => screen.RetractAsync(screen.Rows[0]));
        await Expect(screen, "Чай, Кофе; 4 голоса");
        Assert.False(screen.CanRetract(screen.Rows[0]));
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Vote_is_not_erased_by_older_results(bool isOwn)
    {
        var message = Telegram.Ask(_group, 900, "Чай?", ["Да", "Нет"], [1, 0]);
        var client = await LogInAsync();
        await client.GetHistoryAsync(_group, 0, 10, Token);
        // Результаты собраны до голоса, а дойдут после него.
        var stale = Telegram.PollNow(_group, message.Id, 900);
        var isAsked = false;
        Telegram.Override = call =>
        {
            if (call.Method != MessagesGetPollResults.TLId)
                return null;
            isAsked = true;
            return new RpcErrorObject(500, "INTERNAL");
        };
        var refresh = client.RefreshPollAsync(_group, message.Id, 0, Token);
        await Until(() => isAsked);
        PollResults Results() => Polls.Of(client.GetChat(_group).LastMessage).Results;
        if (isOwn)
            await client.VoteAsync(_group, message.Id, [[0]], Token);
        else
            Telegram.Vote(_group, message.Id, 900, 0);
        await Until(() => Results().TotalVoters == 2);
        Telegram.Override = call => call.Method == MessagesGetPollResults.TLId ? stale : null;
        await refresh;
        Assert.Equal((2, isOwn), (Results().TotalVoters, Results().Results[0].Chosen));

        // А ответ, новее которого ничего нет, применяется.
        Telegram.Override = _ => null;
        Telegram.HoldUpdates = true;
        Telegram.Vote(_group, message.Id, 900, 1);
        await client.RefreshPollAsync(_group, message.Id, 0, Token);
        Assert.Equal(3, Results().TotalVoters);
    }

    [Fact]
    public async Task Several_answers_are_sent_together()
    {
        var message = Telegram.Ask(_group, 900, "Что взять?", ["Хлеб", "Сыр", "Соль"], [0, 0, 0], poll => (poll.MultipleChoice, poll.PublicVoters) = (true, true));
        var client = await LogInAsync();
        var screen = Open(client, _group);
        Assert.Equal("открытый опрос: видно, кто как голосовал, несколько ответов", screen.Rows[0].Poll.Kind);
        await _ui.Run(() => screen.VoteAsync(screen.Rows[0])); // ничего не отмечено
        await Choose(screen, 0);
        await Choose(screen, 1);
        await Choose(screen, 1);
        await Choose(screen, 2);
        await Expect(screen, "●Хлеб, Сыр, ●Соль; голосов пока нет");
        Telegram.Vote(_group, message.Id, 900, 1);
        await Expect(screen, "●Хлеб, Сыр, ●Соль; 1 голос"); // отмеченное не пропало
        Assert.DoesNotContain(MessagesSendVote.TLId, Telegram.Methods);
        await _ui.Run(() => screen.VoteAsync(screen.Rows[0]));
        await Until(() => screen.Rows[0].Poll.IsVoted);
        Assert.Equal([true, false, true], screen.Rows[0].Poll.Options.Select(o => o.IsChosen));
    }

    [Fact]
    public async Task Quiz_shows_the_right_answer_afterwards()
    {
        Telegram.Ask(_group, 900, "2 + 2?", ["4", "5"], [3, 0], correct: 0, solution: "Посчитайте на пальцах");
        var client = await LogInAsync();
        var screen = Open(client, _group);
        Assert.Equal("викторина, анонимная", screen.Rows[0].Poll.Kind);
        Assert.Null(screen.Rows[0].Poll.Explanation);
        await Choose(screen, 1);
        await Expect(screen, "!4 75 %, *5 25 %; 4 голоса");
        Assert.Equal("Посчитайте на пальцах", screen.Rows[0].Poll.Explanation);
        Assert.False(screen.CanRetract(screen.Rows[0])); // ответ уже показан
    }

    [Fact]
    public async Task Hidden_and_final_results()
    {
        var message = Telegram.Ask(_group, 900, "Тайна", ["Да", "Нет"], [1, 1], poll => poll.HideResultsUntilClose = true);
        var client = await LogInAsync();
        var screen = Open(client, _group);
        await Choose(screen, 0);
        await Expect(screen, "*Да, Нет; 3 голоса"); // проголосовал, а проценты автор пока скрыл
        Telegram.ClosePoll(_group, message.Id, 900);
        await Until(() => screen.Rows[0].Poll.Kind == "опрос завершён");
        Assert.StartsWith("*Да 67 %, Нет 33 %", Show(screen));
        Assert.False(screen.CanRetract(screen.Rows[0]));

        // Опрос закрыли, а на экране он ещё открыт.
        Telegram.Ask(_group, 901, "Поздно", ["Да", "Нет"], [0, 0]);
        await Until(() => screen.Rows.Count == 2);
        Telegram.Override = call => call.Method == MessagesSendVote.TLId ? new RpcErrorObject(400, "MESSAGE_POLL_CLOSED") : null;
        await Choose(screen, 0, 1);
        Assert.Equal("Опрос уже завершён.", screen.Error);
        Assert.False(screen.Rows[1].Poll.IsVoted);
    }

    [Fact]
    public async Task Old_results_are_refreshed_and_copies_change_together()
    {
        Telegram.Ask(_channel, 900, "Чай или кофе?", ["Чай", "Кофе"], [1, 0]);
        Telegram.Repost(_channel, 900);
        var client = await LogInAsync();
        var screen = Open(client, _channel);
        await Expect(screen, "Чай, Кофе; 1 голос", 1);
        _ui.Run(screen.Dispose);
        await client.CloseAsync();
        Telegram.HoldUpdates = true; // об этом голосе сервер не сообщит
        Telegram.Vote(_channel, 1, 900, 1);
        Telegram.Release(_ => []);
        client = await OpenAsync();
        screen = Open(client, _channel);
        await Expect(screen, "Чай, Кофе; 2 голоса");
        await Expect(screen, "Чай, Кофе; 2 голоса", 1);
        await Choose(screen, 0, 1);
        await Expect(screen, "*Чай 67 %, Кофе 33 %; 3 голоса"); // проголосовал в одном сообщении, а видно в обоих
        await Expect(screen, "*Чай 67 %, Кофе 33 %; 3 голоса", 1);
    }
}
