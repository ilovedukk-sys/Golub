using System;
using System.Linq;
using Golub.Client;
using Golub.MTProto;
using Golub.TL.Api;

namespace Golub.Screens
{
    // Надписи, которые ставит разметка приложения.
    public static partial class Texts
    {
        public static string AppName { get { return T("Голубь", "Golub"); } }
        public static string Chats { get { return T("чаты", "chats"); } }
        public static string AllChats { get { return T("все", "all"); } }
        public static string Archive { get { return T("архив", "archive"); } }
        public static string Contacts { get { return T("контакты", "contacts"); } }
        public static string Search { get { return T("поиск", "search"); } }
        public static string SearchHint { get { return T("имя или слово из сообщения", "a name or a word from a message"); } }
        public static string Settings { get { return T("настройки", "settings"); } }
        public static string Next { get { return T("далее", "next"); } }
        public static string PhoneSpeed { get { return T("скорость телефона", "phone speed"); } }
        public static string Name(SpeedTestKind test)
        {
            switch (test)
            {
                case SpeedTestKind.Messages:
                    return T("Сообщения и файлы, 1 МБ (AES-IGE)", "Messages and files, 1 MB (AES-IGE)");
                case SpeedTestKind.Obfuscation:
                    return T("Маскировка потока, 1 МБ (AES-CTR)", "Traffic obfuscation, 1 MB (AES-CTR)");
                case SpeedTestKind.Hash:
                    return T("Проверка данных, 1 МБ (SHA-256)", "Data checks, 1 MB (SHA-256)");
                case SpeedTestKind.KeyExchange:
                    return T("Создание ключа (Диффи — Хеллман)", "Key exchange (Diffie–Hellman)");
                default:
                    return T("Облачный пароль (PBKDF2)", "Cloud password (PBKDF2)");
            }
        }
        public static string AppMemory { get { return T("Память приложения", "App memory"); } }

        public static string WriteHint { get { return T("сообщение", "message"); } }
        public static string CannotWrite { get { return T("Писать в этот чат нельзя.", "You cannot write in this chat."); } }

        internal static string Join(Channel channel)
        {
            return channel.JoinRequest ? T("подать заявку", "request to join") : channel.Broadcast ? T("подписаться", "subscribe") : T("вступить", "join");
        }

        internal static string Join(ChatInvite invite)
        {
            return invite.RequestNeeded ? T("подать заявку", "request to join") : invite.Broadcast ? T("подписаться", "subscribe") : T("вступить", "join");
        }

        /// <summary>Куда зовут: число участников, описание и предупреждение.</summary>
        internal static string InviteText(ChatInvite invite)
        {
            var lines = new[]
            {
                (invite.Broadcast ? T("Канал", "Channel") : T("Группа", "Group")) + (invite.ParticipantsCount == 0 ? "" : ", " + Members(invite.ParticipantsCount, invite.Broadcast)),
                invite.Scam || invite.Fake ? T("Осторожно: Telegram пометил этот чат как мошеннический.", "Be careful: Telegram has marked this chat as a scam.") : null,
                invite.About,
                invite.RequestNeeded ? T("Вступление одобряет администратор.", "An admin has to approve new members.") : null,
            };
            return string.Join("\n\n", lines.Where(line => !string.IsNullOrWhiteSpace(line)));
        }

        internal static string InviteIsPaid { get { return T("Это платная подписка. Оформить её здесь нельзя, сделайте это с другого устройства.", "This is a paid subscription. You cannot buy it here, use another device."); } }

        internal static string Pin { get { return T("закрепить", "pin"); } }
        internal static string Unpin { get { return T("открепить", "unpin"); } }
        internal static string MarkRead { get { return T("прочитано", "mark as read"); } }
        internal static string MarkUnread { get { return T("не прочитано", "mark as unread"); } }
        internal static string Mute { get { return T("выключить уведомления", "mute"); } }
        internal static string Unmute { get { return T("включить уведомления", "unmute"); } }
        internal static string ToArchive { get { return T("в архив", "archive"); } }
        internal static string FromArchive { get { return T("из архива", "unarchive"); } }
        internal static string DeleteChat { get { return T("удалить чат", "delete chat"); } }
        internal static string DeleteChatForMe { get { return T("удалить только у меня", "delete just for me"); } }
        internal static string DeleteChatForBoth { get { return T("удалить и у собеседника", "delete for both of us"); } }
        internal static string DeleteChatExplanation { get { return T("Вся переписка исчезнет с ваших устройств. Вернуть её нельзя.", "All messages will disappear from your devices. This cannot be undone."); } }

        internal static string DeleteChatTitle(string name)
        {
            return T("Удалить чат «" + name + "»?", "Delete the chat “" + name + "”?");
        }

        public static string RecordRound { get { return T("записать кружок", "record a video message"); } }
        public static string StartRecording { get { return T("записать", "record"); } }
        public static string SwitchCamera { get { return T("другая камера", "switch camera"); } }
        public static string RoundHint { get { return T("Нажмите «записать». Кружок длится не дольше минуты.", "Press “record”. A video message lasts up to a minute."); } }
        public static string RoundCancelHint { get { return T("Чтобы не отправлять, нажмите на телефоне «назад».", "Press the back button to cancel."); } }
        public static string NoCamera { get { return T("Камера не включилась. Проверьте, не занята ли она другой программой и разрешена ли «Голубю» в настройках телефона.", "The camera did not start. Check that no other app is using it and that Golub may use it in the phone settings."); } }
        public static string PreparingPhotos { get { return T("готовлю фото…", "preparing photos…"); } }
        public static string PreviousPhoto { get { return T("назад", "previous"); } }
        public static string NextPhoto { get { return T("дальше", "next"); } }
        internal static string RoundMessage { get { return T("видеосообщение ", "video message "); } }
        public static string Vote { get { return T("голосовать", "vote"); } }
        public static string RetractVote { get { return T("отозвать голос", "retract vote"); } }
        internal static string NoVotes { get { return T("голосов пока нет", "no votes yet"); } }

        internal static string Votes(int count)
        {
            return Count(count, "голос", "голоса", "голосов", "vote", "votes");
        }

        internal static string PollKind(Poll poll)
        {
            return poll.Closed ? T("опрос завершён", "final results")
                : poll.Quiz ? T("викторина", "quiz") + (poll.PublicVoters ? "" : T(", анонимная", ", anonymous"))
                : (poll.PublicVoters ? T("открытый опрос: видно, кто как голосовал", "public poll: votes are visible") : T("анонимный опрос", "anonymous poll"))
                    + (poll.MultipleChoice ? T(", несколько ответов", ", multiple answers") : "");
        }

        internal static string StartBot { get { return T("запустить", "start"); } }
        internal static string ButtonIsUseless { get { return T("Эта кнопка здесь не работает: она открывает мини-приложение, оплату или другое, чего «Голубь» не умеет. Нажмите её с другого устройства.", "This button does not work here: it opens a mini app, a payment or something else Golub cannot do. Press it on another device."); } }
        internal static string ButtonNeedsPassword { get { return T("Для этой кнопки бот просит облачный пароль. Нажмите её с другого устройства.", "This button asks for your cloud password. Press it on another device."); } }
        internal static string BotIsSilent { get { return T("бот не отвечает", "the bot is not responding"); } }
        internal static string SharePhoneTitle { get { return T("Сообщить боту свой номер?", "Share your phone number with the bot?"); } }
        public static string BotCommands { get { return T("Команды бота", "Bot commands"); } }
        internal static string SharePlaceTitle { get { return T("Сообщить боту, где вы?", "Share your location with the bot?"); } }
        internal static string SharePlaceExplanation { get { return T("Бот получит точное место, где сейчас находится телефон.", "The bot will receive the exact current location of this phone."); } }
        internal static string NoPlace { get { return T("Телефон не смог определить место. Проверьте, включено ли определение местоположения в его настройках.", "The phone could not find its location. Check that location is on in its settings."); } }
        internal static string SharePhone { get { return T("сообщить", "share"); } }

        internal static string Leave(ChatBase group)
        {
            return (group as Channel)?.Broadcast == true ? T("отписаться", "unsubscribe") : T("выйти из группы", "leave group");
        }

        internal static string LeaveTitle(ChatBase group)
        {
            return (group as Channel)?.Broadcast == true ? T("Отписаться от канала?", "Unsubscribe from this channel?") : T("Выйти из группы?", "Leave this group?");
        }

        internal static string LeaveExplanation(Channel channel)
        {
            return channel.Username != null || channel.Usernames?.Length > 0
                ? T("Чат исчезнет из списка. Вернуться можно в любой момент: он открыт для всех.", "The chat will disappear from the list. It is public, so you can come back at any time.")
                : T("Чат исчезнет из списка. Он закрытый: вернуться можно будет только по приглашению.", "The chat will disappear from the list. It is private, so you will need an invitation to come back.");
        }

        internal static string LeaveAndKeep { get { return T("выйти, а переписку оставить", "leave but keep the messages"); } }
        internal static string LeaveAndDelete { get { return T("выйти и удалить переписку у себя", "leave and delete the messages for me"); } }

        public static string JoinRequested { get { return T("Заявка отправлена. Осталось дождаться, когда её одобрят.", "Request sent. Now wait for an admin to approve it."); } }

        public static string JoinNeedsCheck
        {
            get
            {
                return T("Чтобы вступить, нужно пройти проверку бота. Показать её здесь нельзя: вступите с другого устройства.",
                    "You have to pass a bot check to join. It cannot be shown here, so join from another device.");
            }
        }

        public static string Send { get { return T("отправить", "send"); } }
        public static string Save { get { return T("сохранить", "save"); } }
        public static string Photo { get { return T("фото", "photo"); } }
        public static string ReactAction { get { return T("отреагировать", "react"); } }
        public static string WhoReacted { get { return T("кто отреагировал", "who reacted"); } }
        public static string NoReactions { get { return T("В этом чате реакции выключены.", "Reactions are off in this chat."); } }
        public static string RecordVoice { get { return T("записать", "record"); } }
        public static string Recording { get { return T("запись ", "recording "); } }
        public static string PreparingVoice { get { return T("подготовка голосового…", "preparing the voice message…"); } }
        public static string NoMicrophone
        {
            get { return T("Микрофон недоступен. Проверьте, разрешён ли он в настройках телефона.", "The microphone is not available. Check the phone settings."); }
        }
        public static string StickerLabel { get { return T("стикер", "sticker"); } }
        public static string File { get { return T("файл", "file"); } }
        public static string Info { get { return T("сведения", "info"); } }

        public static string ReplyAction { get { return T("ответить", "reply"); } }
        public static string EditAction { get { return T("изменить", "edit"); } }
        public static string CopyAction { get { return T("выделить текст", "select text"); } }
        public static string ForwardAction { get { return T("переслать", "forward"); } }
        public static string DeleteAction { get { return T("удалить", "delete"); } }
        public static string DeleteForMe { get { return T("удалить у меня", "delete for me"); } }
        public static string DeleteForAll { get { return T("удалить у всех", "delete for everyone"); } }
        public static string ResendAction { get { return T("отправить ещё раз", "send again"); } }

        public static string ForwardTo { get { return T("кому переслать", "forward to"); } }
        public static string MessageNotFound { get { return T("Это сообщение удалено или слишком далеко.", "This message was deleted or is too far away."); } }
        public static string NobodyFound { get { return T("Такого чата нет.", "There is no such chat."); } }
        public static string Open { get { return T("открыть", "open"); } }
        public static string Done { get { return T("готово", "done"); } }
        public static string Cancel { get { return T("отмена", "cancel"); } }
        public static string Close { get { return T("закрыть", "close"); } }
        public static string OpenLinkTitle { get { return T("Открыть ссылку?", "Open this link?"); } }
        public static string CannotOpenFile { get { return T("На телефоне нет программы для этого файла.", "There is no app on this phone for this file."); } }
        public static string PhotoSaved { get { return T("Фото сохранено в альбом.", "The photo was saved to your album."); } }

        public static string WriteAction { get { return T("написать", "write"); } }
        public static string Notifications { get { return T("уведомления", "notifications"); } }
        public static string On { get { return T("включены", "on"); } }
        public static string Off { get { return T("выключены", "off"); } }

        public static string DownloadedFiles { get { return T("скачанные файлы", "downloaded files"); } }
        public static string CheckSwitch { get { return T("проверять новое в фоне", "check for new messages"); } }
        public static string CheckNote
        {
            get
            {
                return T("Когда приложение закрыто, раз в полчаса: чаще телефон не разрешает. Новое появится на плитке и в центре уведомлений.",
                    "While the app is closed, every half hour: the phone allows no more. New messages appear on the tile and in the action center.");
            }
        }
        public static string CheckDenied
        {
            get { return T("Телефон не разрешил работать в фоне. Проверьте «Экономию заряда».", "The phone does not allow background work. Check Battery Saver."); }
        }
        public static string CheckCost { get { return T("Фоновая проверка", "Background check"); } }
        public static string Seconds { get { return T(" с", " s"); } }
        public static string NoConnection { get { return T("нет связи", "no connection"); } }

        /// <param name="time">Когда была последняя фоновая проверка, секунды с 1970 года; 0 — ни разу.</param>
        /// <param name="error">null — всё получилось, пустая строка — система остановила её на полпути.</param>
        public static string LastCheck(int time, string error, DateTime now)
        {
            if (time == 0)
                return T("Проверок ещё не было.", "No checks yet.");
            return T("Последняя: ", "Last check: ") + Moment(time, now)
                + (error == null ? "" : T(", не удалась: ", ", failed: ") + (error == "" ? T("телефон остановил её", "the phone stopped it") : error));
        }

        public static string LogOut { get { return T("выйти из аккаунта", "log out"); } }
        public static string LogOutTitle { get { return T("Выйти из аккаунта?", "Log out?"); } }
        public static string LogOutExplanation
        {
            get { return T("Переписка и файлы сотрутся с телефона, но останутся в Telegram.", "Chats and files will be erased from this phone but will stay in Telegram."); }
        }

        public static string CallAction { get { return T("позвонить", "call"); } }
        public static string Answer { get { return T("ответить", "answer"); } }
        public static string Decline { get { return T("отклонить", "decline"); } }
        public static string HangUp { get { return T("завершить", "end call"); } }
        public static string Microphone { get { return T("микрофон", "microphone"); } }
        public static string Speaker { get { return T("громкая связь", "speaker"); } }
        public static string CompareEmoji
        {
            get { return T("Если у собеседника те же картинки, вас никто не подслушивает.", "If the other person sees the same pictures, nobody is listening in."); }
        }
        public static string NoSpeakerChoice { get { return T("Телефон не дал переключить динамик.", "The phone did not allow switching the speaker."); } }
        public static string NoCallAudio { get { return T("Не удалось включить микрофон или динамик.", "Could not turn on the microphone or the speaker."); } }
        public static string CallAudioLost { get { return T("Звук прервался.", "The sound was interrupted."); } }
        public static string CallFailed { get { return T("Соединиться не удалось.", "Could not connect."); } }
        internal static string RemoteMuted { get { return T(", у собеседника выключен микрофон", ", the other side is muted"); } }
        internal static string CallLost { get { return T("связь пропала, ждём…", "connection lost, waiting…"); } }
        internal static string CallConnecting { get { return T("соединение…", "connecting…"); } }

        internal static string Name(CallStage stage)
        {
            switch (stage)
            {
                case CallStage.Requesting:
                    return T("звоним…", "calling…");
                case CallStage.Ringing:
                    return T("ждём ответа…", "ringing…");
                case CallStage.Incoming:
                    return T("входящий звонок", "incoming call");
                case CallStage.Ended:
                    return T("звонок завершён", "call ended");
                default:
                    return T("обмен ключами…", "exchanging keys…");
            }
        }

        /// <param name="wasConnected">Поговорить успели.</param>
        internal static string Describe(CallEnd end, bool isOutgoing, bool wasConnected)
        {
            switch (end)
            {
                case CallEnd.Busy:
                    return isOutgoing ? T("занято или звонок отклонён", "busy or declined") : T("звонок отклонён", "declined");
                case CallEnd.Missed:
                    return isOutgoing ? T("нет ответа", "no answer") : T("пропущенный звонок", "missed call");
                case CallEnd.Disconnected:
                    return wasConnected ? T("связь прервалась", "connection lost") : T("звонок не удался", "call failed");
                default:
                    return Name(CallStage.Ended);
            }
        }

        public static string AdInfo { get { return T("о рекламодателе", "sponsor info"); } }
        public static string AdReport { get { return T("пожаловаться", "report"); } }

        /// <summary>Условия API требуют сказать об этом уже при первом запуске.</summary>
        public static string UsesTelegramApi
        {
            get
            {
                return T("«Голубь» — неофициальный клиент. Он работает через Telegram API и входит в экосистему Telegram.",
                    "Golub is an unofficial client. It uses the Telegram API and is part of the Telegram ecosystem.");
            }
        }
        public static string Unofficial { get { return T("Неофициальный клиент Telegram", "An unofficial Telegram client"); } }
        public static string AppError { get { return T("Ошибка в приложении", "App error"); } }
        public static string Milliseconds { get { return T(" мс", " ms"); } }
        public static string Megabytes { get { return T(" МБ", " MB"); } }
        public static string Of { get { return T(" из ", " of "); } }
    }
}
