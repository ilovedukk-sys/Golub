using System.Text;
using Golub.Client;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

/// <summary>Боты: кнопки под сообщениями и вместо клавиатуры.</summary>
sealed partial class FakeTelegram
{
    /// <summary>Что бот отвечает на нажатие.</summary>
    public Func<string, TLObject> OnPress = _ => new MessagesBotCallbackAnswer();

    /// <summary>Нажатия, которые дошли до сервера: номер сообщения и что записано в кнопке.</summary>
    public List<string> Presses { get; } = [];

    public PeerId AddBot(long id, string name, string username = null) => _server.Locked(() =>
    {
        var bot = AddUser(id, name);
        (Users[id].Bot, Users[id].BotInfoVersion, Users[id].Username) = (true, 1, username);
        return bot;
    });

    /// <summary>Сообщение с кнопками.</summary>
    public Message Offer(PeerId chat, string text, ReplyMarkupBase markup, long? from = null, bool mentioned = false) => _server.Locked(() =>
    {
        var message = NewMessage(_chats[chat], text, from ?? chat.Id);
        message.ReplyMarkup = markup;
        message.Mentioned = message.MediaUnread = mentioned;
        Publish(_chats[chat], new UpdateNewMessage { Message = message });
        return message;
    });

    public static ReplyInlineMarkup Inline(params (string Text, InlineButtonTypeBase Type)[] buttons) =>
        new() { Rows = [new() { Buttons = [.. buttons.Select(b => new KeyboardInlineButton { Text = b.Text, Type = b.Type })] }] };

    public static InlineButtonTypeCallback Callback(string data) => new() { Data = Encoding.UTF8.GetBytes(data) };

    public static ReplyKeyboardMarkup Keys(params string[] texts) =>
        new() { Rows = [new() { Buttons = [.. texts.Select(text => new KeyboardButton { Text = text, Type = new ButtonTypeDefault() })] }] };

    TLObject AnswerBots(ServerCall call)
    {
        switch (call.Method)
        {
            case MessagesGetBotCallbackAnswer.TLId:
                var press = MessagesGetBotCallbackAnswer.ReadBody(call.Body);
                Assert.True(ChatOf(press.Peer).Messages.ContainsKey(press.MsgId));
                var data = Encoding.UTF8.GetString(press.Data);
                Presses.Add(data);
                return OnPress(data);
            case MessagesStartBot.TLId:
                var start = MessagesStartBot.ReadBody(call.Body);
                Assert.True(Users[((InputUser)start.Bot).UserId].Bot);
                return Send(start.Peer, "/start " + start.StartParam, start.RandomId, null, null);
            default:
                return null;
        }
    }
}
