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

    /// <summary>Что бот рассказывает о себе: описание и команды.</summary>
    public Dictionary<long, BotInfo> BotInfos { get; } = [];

    public void Describe(long bot, string description, params (string Command, string Description)[] commands) => _server.Locked(() =>
        BotInfos[bot] = new() { UserId = bot, Description = description, Commands = [.. commands.Select(c => new BotCommand { Command = c.Command, Description = c.Description })] });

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

    /// <summary>Бот меняет своё сообщение: и текст, и кнопки.</summary>
    public void ChangeOffer(PeerId chat, int id, string text, ReplyMarkupBase markup) => _server.Locked(() =>
    {
        var message = Copy((Message)_chats[chat].Messages[id]);
        (message.MessageValue, message.ReplyMarkup, message.EditDate) = (text, markup, Now);
        _chats[chat].Messages[id] = message;
        Publish(_chats[chat], new UpdateEditMessage { Message = message });
    });

    /// <summary>Сообщение, в котором есть команда: её можно нажать.</summary>
    public Message Command(PeerId chat, string text, int offset, int length, long? from = null) => _server.Locked(() =>
    {
        var message = NewMessage(_chats[chat], text, from ?? (chat.IsUser ? chat.Id : 101));
        message.Entities = [new MessageEntityBotCommand { Offset = offset, Length = length }];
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
