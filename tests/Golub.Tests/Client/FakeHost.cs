using Golub.Client;
using Golub.Screens;

namespace Golub.Tests;

/// <summary>Приложение и его пользователь: отвечает на вопросы заранее заготовленными ответами.</summary>
sealed class FakeHost : ISettingsHost, IPhoneSettings
{
    readonly Queue<Func<object, object>> _answers = [];

    /// <summary>О чём спрашивали и что показывали.</summary>
    public List<string> Log { get; } = [];

    /// <summary>Что сказано в последнем вопросе «да или нет».</summary>
    public string Explanation { get; private set; }

    public SettingsSection Opened { get; private set; }
    public int Closings { get; private set; }

    public void Answer(params string[] texts)
    {
        foreach (var text in texts)
            _answers.Enqueue(_ => text);
    }

    /// <summary>Выбор варианта по его названию; null — передумал.</summary>
    public void Choose(string option) => _answers.Enqueue(options => option == null ? -1 : Array.IndexOf([.. (IEnumerable<string>)options], option));

    public void ChooseMany(params string[] names) => _answers.Enqueue(options =>
    {
        var all = ((IEnumerable<string>)options).ToList();
        Assert.All(names, name => Assert.Contains(name, all));
        return (IReadOnlyList<int>)[.. names.Select(name => all.IndexOf(name))];
    });

    public void Confirm(bool isYes = true) => _answers.Enqueue(_ => isYes);

    object Next(object question)
    {
        Assert.True(_answers.Count > 0, "Неожиданный вопрос: " + Log.Last());
        return _answers.Dequeue()(question);
    }

    public bool IsDone => _answers.Count == 0;

    public Task<string> AskTextAsync(TextQuestion question)
    {
        Log.Add($"{question.Title}|{question.Value}|{question.Note}");
        return Task.FromResult((string)Next(question));
    }

    public Task<int> ChooseAsync(string title, IReadOnlyList<string> options, int selected)
    {
        Log.Add($"{title}|{(selected < 0 ? "" : options[selected])}");
        return Task.FromResult((int)Next(options));
    }

    public Task<IReadOnlyList<int>> ChooseManyAsync(string title, IReadOnlyList<string> options, IReadOnlyList<int> selected)
    {
        Log.Add($"{title}|{string.Join(",", selected.Select(i => options[i]))}");
        return Task.FromResult((IReadOnlyList<int>)Next(options));
    }

    public Task<bool> ConfirmAsync(string title, string text, string action)
    {
        Log.Add($"{title}|{action}");
        Explanation = text;
        return Task.FromResult((bool)Next(null));
    }

    public Task TellAsync(string text)
    {
        Log.Add(text);
        return Task.CompletedTask;
    }

    public Place Place;

    public Task<Place> FindPlaceAsync() => Task.FromResult(Place);

    public Task ShowTextAsync(string text)
    {
        Log.Add("текст: " + text);
        return Task.CompletedTask;
    }

    public void Open(SettingsSection section) => Opened = section;
    public void Close() => Closings++;
    public void OpenLink(string address) => Log.Add(address);
    public void OpenChat(PeerId chat) => Log.Add("чат " + chat);
    public void PickPhoto() => Log.Add("фото");

    public IPhoneSettings Phone => this;
    public bool IsCheckOn { get; private set; } = true;
    public bool IsCheckAllowed = true;
    public Task<bool> SetCheckAsync(bool isOn)
    {
        IsCheckOn = isOn;
        return Task.FromResult(IsCheckAllowed);
    }

    public string CheckReport => "ok";
    public int TextSize { get; set; } = 1;
    public bool LoadsPhotosAnywhere { get; set; } = true;
    public string Language { get; set; }
    public string Version => "0.1.7";
    public void OpenSpeedTest() => Log.Add("speed");
}
