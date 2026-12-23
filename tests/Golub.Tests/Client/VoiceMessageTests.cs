using Golub.Client;
using Golub.Media;
using Golub.Screens;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

[Collection(nameof(LanguageCollection))]
public sealed class VoiceMessageTests : TelegramFixture
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    readonly UiThread _ui = new();
    readonly PeerId _anna, _channel;

    public VoiceMessageTests()
    {
        _anna = Telegram.AddUser(101, "Анна");
        _channel = Telegram.AddChannel(301, "Супергруппа");
    }

    ChatScreen Open(TelegramClient client, PeerId chat) => _ui.Run(() =>
    {
        var screen = new ChatScreen(client, chat);
        _ = screen.OpenAsync();
        return screen;
    });

    [Theory, InlineData(false), InlineData(true)]
    public async Task Listened_mark_reaches_the_sender(bool isChannel)
    {
        var chat = isChannel ? _channel : _anna;
        var message = Telegram.ReceiveVoice(chat, [1, 2, 3], 75, Waveform.Pack([0, 15, 31]));
        var client = await LogInAsync();
        var screen = Open(client, chat);
        await Until(() => _ui.Run(() => !screen.IsLoading));
        var row = _ui.Run(() => screen.Rows[0]);
        Assert.Equal(("1:15", true, null, false), (row.VoiceLength, row.IsUnheard, row.FileName, row.IsSticker));
        Assert.Equal([0, 15, 31], row.Voice);
        Assert.NotNull(row.File);
        Assert.Empty(row.Text);

        await client.SuspendAsync();
        _ui.Run(() => screen.Listened(row));
        Assert.False(row.IsUnheard);
        client = await ReopenAsync(client); // отметка ждёт связи и переживает перезапуск
        await Until(() => !((Message)Telegram[chat].Messages[message.Id]).MediaUnread);
        await Synced(client);
        Assert.False(((Message)client.GetCachedHistory(chat, 10).Messages[0]).MediaUnread);
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Own_voice_is_sent_as_a_voice_message()
    {
        Telegram.Receive(_anna, "привет");
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        await Until(() => _ui.Run(() => !screen.IsLoading));
        await client.SuspendAsync();
        var recording = new VoiceRecording([9, 8, 7], 12, Waveform.Pack([1, 2, 3]));
        Assert.True(await _ui.Run(() => screen.SendVoiceAsync(recording)));
        await Until(() => _ui.Run(() => screen.Rows[^1].FileName == "голосовое 0:12"));
        var changes = new List<string>();
        _ui.Run(() => screen.Rows[^1].PropertyChanged += (_, e) => changes.Add(e.PropertyName));
        client.Resume();
        await Until(() => client.GetOutgoing(_anna).Count == 0 && _ui.Run(() => screen.Rows[^1].Voice != null));
        Assert.Contains("Voice", changes); // строка та же, и по этому событию она превращается из файла в голосовое
        Assert.Null(screen.Rows[^1].FileName);
        await client.SuspendAsync();
        Assert.True(await _ui.Run(() => screen.SendVoiceAsync(recording)));
        client = await ReopenAsync(client);
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        await Synced(client);
        var document = (Document)((MessageMediaDocument)((Message)Telegram[_anna].Top).Media).Document;
        var audio = Assert.IsType<DocumentAttributeAudio>(Assert.Single(document.Attributes));
        Assert.Equal((true, 12, "audio/ogg"), (audio.Voice, audio.Duration, document.MimeType));
        Assert.Equal([1, 2, 3], Waveform.Unpack(audio.Waveform));
        Assert.Equal([9, 8, 7], Telegram.ContentOf(_anna, Telegram[_anna].Top.Id()));

        screen = Open(client, _anna);
        await Until(() => _ui.Run(() => screen.Rows.LastOrDefault()?.Voice != null));
        var row = _ui.Run(() => screen.Rows[^1]);
        _ui.Run(() => screen.Listened(row)); // своё слушать можно, но отмечать нечего
        Assert.Equal(0, Server.Locked(() => Telegram.Methods.Count(m => m == MessagesReadMessageContents.TLId)));
        Assert.Empty(_ui.Errors);
    }

    [Fact]
    public async Task Voice_is_sent_even_if_the_chat_was_closed_while_it_was_prepared()
    {
        Telegram.Receive(_anna, "привет");
        var client = await LogInAsync();
        var screen = Open(client, _anna);
        await Until(() => _ui.Run(() => !screen.IsLoading));
        _ui.Run(screen.Dispose); // запись ещё кодируется, а пользователь уже вышел из чата
        Assert.True(await _ui.Run(() => screen.SendVoiceAsync(new VoiceRecording([9, 8, 7], 12, Waveform.Pack([1, 2, 3])))));
        Assert.True(await _ui.Run(() => screen.SendFileAsync(new MemoryStream([5]), "заметка.txt", "text/plain", false, "")));
        await Until(() => client.GetOutgoing(_anna).Count == 0);
        Assert.Equal([5], Telegram.ContentOf(_anna, Telegram[_anna].Top.Id()));
        Assert.Equal([9, 8, 7], Telegram.ContentOf(_anna, Telegram[_anna].Top.Id() - 1));
        Assert.Empty(_ui.Errors);
    }

    public override void Dispose()
    {
        base.Dispose();
        _ui.Dispose();
    }
}
