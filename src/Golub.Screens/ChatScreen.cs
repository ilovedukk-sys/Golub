using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.Client;
using Golub.MTProto;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>
    /// Переписка. На экране всегда непрерывный кусок истории до самого нового сообщения; при прокрутке вверх
    /// он растёт. После отправленных сообщений стоят те, что ещё ждут отправки.
    /// </summary>
    public sealed class ChatScreen : Screen
    {
        private const int FirstPage = 40;
        private const int NextPage = 60;
        private const int MaxPage = 100;
        private const int MaxPagesToFind = 20;

        // Столько последних сообщений следят за реакциями.
        private const int MaxFollowed = 40;

        private static readonly TimeSpan ReactionsRefresh = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan TypingShown = TimeSpan.FromSeconds(6);
        private static readonly TimeSpan TypingSent = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan NoticeShown = TimeSpan.FromSeconds(5);

        // Ответ бота длиннее этого под названием чата не поместится.
        private const int MaxNotice = 40;

        // У скольких последних опросов обновлять результаты, когда чат открыли.
        private const int MaxPolls = 5;

        private readonly TelegramClient _client;
        private readonly CancellationTokenSource _closing = new CancellationTokenSource();

        // Что случилось, пока грузилась страница: в ней этих изменений может ещё не быть.
        private readonly HashSet<int> _deletedWhileLoading = new HashSet<int>();
        private readonly Dictionary<int, MessageBase> _changedWhileLoading = new Dictionary<int, MessageBase>();
        private Task _loading;
        private readonly TaskCompletionSource<bool> _reachable = new TaskCompletionSource<bool>();

        // Часть истории прошла мимо, и после этого сообщения на экране возможен пропуск. null — пропусков нет.
        private int? _lostAfter;

        private readonly int _readAtStart;
        private int _seen;
        private int _readByOther;
        private DateTime _typingSentAt;
        private int _typingShown;
        private string _typing;
        private string _membersText;

        private string _title;
        private string _status;
        private string _error;
        private bool _isLoading;
        private bool _canWrite;
        private string _joinTitle;
        private string _leaveTitle;
        private string _note;
        private bool _isJoining;
        private bool _isJoinRequested;
        private bool _isLeaving;
        private bool _isInviting;
        private string _start;
        private string _botDescription;
        private IReadOnlyList<BotCommandRow> _commands = new BotCommandRow[0];
        private bool _isStarted;
        private BotButton[][] _keyboard;
        private int _keyboardId;
        private bool _isKeyboardUsed;
        private int _pressedKeyboardId;
        private readonly HashSet<int> _sentHere = new HashSet<int>();
        private bool _isVoting;
        private readonly HashSet<int> _refreshedPolls = new HashSet<int>();
        private bool _hasLeft;
        private MessageRow _target;
        private bool _isEditing;
        private AdRow _ad;
        private ReactionIcon[] _reactionChoice;

        /// <param name="start">Параметр из ссылки на бота или null.</param>
        public ChatScreen(TelegramClient client, PeerId chat, string start = null)
        {
            _client = client;
            Chat = chat;
            _start = start;
            Rows = new ObservableCollection<MessageRow>();
            HasMore = true;

            var item = client.GetChat(chat);
            _readAtStart = item?.ReadInboxMaxId ?? 0;
            _seen = _readAtStart;
            Draft = item?.Draft?.Message ?? "";

            client.Events.MessageAdded += OnMessage;
            client.Events.MessageChanged += OnChanged;
            client.Events.ReactionsChanged += OnReactions;
            client.Events.PollChanged += OnPoll;
            client.Events.MessagesDeleted += OnDeleted;
            client.Events.HistoryLost += OnHistoryLost;
            client.Events.OutgoingChanged += OnOutgoing;
            client.Events.OutgoingRemoved += OnOutgoingRemoved;
            client.Events.ChatChanged += OnPeerChanged;
            client.Events.PeerChanged += OnPeerChanged;
            client.Events.Typing += OnTyping;
            client.OpenChat(chat);

            RefreshHeader();
            foreach (var message in client.GetCachedHistory(chat, FirstPage).Messages)
                Put(message);
            foreach (var outgoing in client.GetOutgoing(chat))
                Put(outgoing);
            MarkUnread();
            RefreshKeyboard();
            LoadProfile();
            LoadAd();
            FollowReactions();
        }

        #region Для разметки

        public PeerId Chat { get; }

        /// <summary>Сообщения от старых к новым.</summary>
        public ObservableCollection<MessageRow> Rows { get; }

        /// <summary>Недописанное сообщение: его нужно вернуть в поле ввода.</summary>
        public string Draft { get; }

        public string Title
        {
            get { return _title; }
            private set { Set(ref _title, value); }
        }

        /// <summary>Реклама в канале; null — её нет.</summary>
        public AdRow Ad
        {
            get { return _ad; }
            private set { Set(ref _ad, value); }
        }

        /// <summary>Печатает, в сети, сколько участников.</summary>
        public string Status
        {
            get { return _status; }
            private set { Set(ref _status, value); }
        }

        public string Error
        {
            get { return _error; }
            private set { Set(ref _error, value); }
        }

        /// <summary>Загружаются сообщения старше тех, что на экране.</summary>
        public bool IsLoading
        {
            get { return _isLoading; }
            private set { Set(ref _isLoading, value); }
        }

        public bool CanWrite
        {
            get { return _canWrite; }
            private set { Set(ref _canWrite, value); }
        }

        /// <summary>Надпись на кнопке «подписаться»; null — аккаунт уже состоит в чате или вступить нельзя.</summary>
        public string JoinTitle
        {
            get { return _joinTitle; }
            private set { Set(ref _joinTitle, value); }
        }

        /// <summary>Надпись в меню чата «отписаться»; null — выйти нельзя.</summary>
        public string LeaveTitle
        {
            get { return _leaveTitle; }
            private set { Set(ref _leaveTitle, value); }
        }

        public bool IsJoining
        {
            get { return _isJoining; }
            private set { Set(ref _isJoining, value); }
        }

        /// <summary>Кнопки, которые бот предлагает вместо клавиатуры, по рядам, или null.</summary>
        public BotButton[][] Keyboard
        {
            get { return _keyboard; }
            private set { Set(ref _keyboard, value); }
        }

        /// <summary>Команды, которые понимает этот бот или боты группы.</summary>
        public IReadOnlyList<BotCommandRow> Commands
        {
            get { return _commands; }
            private set { Set(ref _commands, value); }
        }

        /// <summary>Пояснение вместо поля ввода или null.</summary>
        public string Note
        {
            get { return _note; }
            private set { Set(ref _note, value); }
        }

        /// <summary>Сообщение, на которое пользователь отвечает или которое правит; null — пишет новое.</summary>
        public MessageRow Target
        {
            get { return _target; }
            private set { Set(ref _target, value); }
        }

        /// <summary>«Ответ: Анна» или «правка сообщения».</summary>
        public string TargetTitle
        {
            get
            {
                if (IsEditing)
                    return Texts.Edit;
                return Texts.Reply + (Target.IsOutgoing ? Texts.You : Texts.Title(_client.GetTitle(Target.AuthorId)));
            }
        }

        /// <summary>Начало сообщения, о котором идёт речь.</summary>
        public string TargetText
        {
            get { return Texts.Describe(_client, Target.Message); }
        }

        public bool IsEditing
        {
            get { return _isEditing; }
            private set { Set(ref _isEditing, value); }
        }

        #endregion

        /// <summary>Позвонить можно человеку, но не боту и не себе.</summary>
        public bool CanCall
        {
            get { return Chat.IsUser && Chat.Id != _client.Self?.Id && _client.GetUser(Chat.Id)?.Bot == false; }
        }

        /// <summary>false — загружено всё до начала переписки.</summary>
        public bool HasMore { get; private set; }

        /// <summary>С этого сообщения начинается непрочитанное: сюда нужно прокрутить список. null — всё прочитано.</summary>
        public MessageRow FirstUnread { get; private set; }

        #region Загрузка

        /// <summary>Загружает новейшие сообщения, если в кэше не всё. Без связи ждёт её.</summary>
        public Task OpenAsync()
        {
            var unread = _client.GetChat(Chat)?.UnreadCount ?? 0;
            return LoadAsync(true, Math.Min(MaxPage, Math.Max(FirstPage, unread + FirstPage / 4)));
        }

        /// <summary>Список прокрутили почти до верха.</summary>
        public Task LoadOlderAsync()
        {
            return HasMore ? LoadAsync(false, NextPage) : Task.FromResult(true);
        }

        /// <summary>Находит сообщение, при необходимости долистывая до него.</summary>
        /// <returns>null, если его удалили или оно слишком далеко.</returns>
        public async Task<MessageRow> FindAsync(int id)
        {
            for (var i = 0; i < MaxPagesToFind && HasMore && !_closing.IsCancellationRequested; i++)
            {
                var first = Rows.FirstOrDefault(row => row.Id != 0);
                if (first != null && first.Id <= id)
                    break;
                await LoadOlderAsync();
                if (Error != null)
                    break;
            }
            return Find(id)?.Shown;
        }

        private Task LoadAsync(bool isNewest, int limit)
        {
            if (_loading == null || _loading.IsCompleted)
                _loading = RunLoadAsync(isNewest, limit);
            return _loading;
        }

        private async Task RunLoadAsync(bool isNewest, int limit)
        {
            IsLoading = true;
            int? lostAfter = null;
            try
            {
                if (!_client.CanReach(Chat))
                    await _reachable.Task; // чат открыли по уведомлению, а сведения о нём придут с обновлениями
                do
                {
                    _deletedWhileLoading.Clear();
                    _changedWhileLoading.Clear();
                    // Пока есть пропуск, начинать нужно с новейших.
                    lostAfter = _lostAfter;
                    _lostAfter = null;
                    var before = isNewest || lostAfter != null ? 0 : Rows.FirstOrDefault(row => row.Id != 0)?.Id ?? 0;
                    var page = await _client.GetHistoryAsync(Chat, before, limit, _closing.Token);
                    if (_closing.IsCancellationRequested)
                        return;
                    Merge(page, before, lostAfter);
                    lostAfter = null;
                }
                while (_lostAfter != null); // пока шла страница, история потерялась снова
                Error = null;
                MarkUnread();
                LoadReactionIcons();
            }
            catch (OperationCanceledException)
            {
                // Экран закрыли или вышли из аккаунта.
            }
            catch (Exception e)
            {
                Error = Texts.Explain(e);
            }
            finally
            {
                if (lostAfter != null)
                {
                    // Не вышло: пропуск остался до следующей загрузки.
                    _lostAfter = Math.Min(lostAfter.Value, _lostAfter ?? int.MaxValue);
                    HasMore = true;
                }
                IsLoading = false;
            }
            if (_closing.IsCancellationRequested)
                return;
            RefreshKeyboard();
            RefreshHeader();
            RefreshPolls();
        }

        private void Merge(HistoryPage page, int before, int? lostAfter)
        {
            var ids = new HashSet<int>(page.Messages.Select(message => message.Id()));
            var known = Rows.Where(row => row.Id != 0).ToList();
            if (before == 0)
            {
                // Между прежними сообщениями и этой страницей мог остаться пропуск. Тогда прежние убираем: они загрузятся снова.
                // Пришедшие уже после потери ничего не доказывают: пропуск как раз перед ними.
                var isTouching = ids.Count == 0 || known.Any(row => ids.Contains(row.Id) && row.Id <= (lostAfter ?? int.MaxValue));
                var oldest = ids.DefaultIfEmpty().Min();
                var newest = ids.DefaultIfEmpty().Max();
                foreach (var row in known.Where(row => !ids.Contains(row.Id)))
                {
                    // Новее страницы бывают только что пришедшие. А если такое было известно ещё до потери, его удалили.
                    var isGone = row.Id < oldest ? !isTouching : row.Id < newest || row.Id <= lostAfter;
                    if (isGone)
                        Remove(row);
                }
                if (!isTouching)
                    HasMore = true;
            }
            foreach (var message in page.Messages)
            {
                MessageBase newer;
                if (!_deletedWhileLoading.Contains(message.Id()))
                    Put(_changedWhileLoading.TryGetValue(message.Id(), out newer) ? newer : message);
            }
            // Совсем новое пришло уже после того, как сервер собрал страницу, и на пустой экран его не пустили.
            if (before == 0)
                foreach (var message in _changedWhileLoading.Values.Where(m => m.Id() > ids.DefaultIfEmpty().Max() && !_deletedWhileLoading.Contains(m.Id())).ToList())
                    Put(message);
            var first = Rows.FirstOrDefault(row => row.Id != 0);
            if (page.HasStart && (first == null || ids.Count == 0 || ids.Contains(first.Id)))
                HasMore = false;
        }

        #endregion

        #region Действия

        /// <summary>Сообщение появилось на экране.</summary>
        public void Seen(MessageRow row)
        {
            if (row.Id <= _seen || !_client.IsLoggedIn) // после выхода с другого устройства чат ещё миг на экране
                return;
            _seen = row.Id;
            _client.MarkRead(Chat, row.Id);
        }

        /// <summary>Подписывается на канал, вступает в группу или запускает бота.</summary>
        public async Task JoinAsync()
        {
            if (IsJoining)
                return;
            if (NeedsStart)
            {
                await StartAsync();
                return;
            }
            IsJoining = true;
            Error = null;
            await TryAsync(async () =>
            {
                // Экран могут закрыть сразу после нажатия. Отменять из-за этого нельзя: сервер подписку уже оформил бы, а мы бы о ней не узнали.
                var result = await _client.JoinAsync(Chat);
                _isJoinRequested = result == JoinResult.Requested;
                if (result == JoinResult.NeedsCheck)
                    Error = Texts.JoinNeedsCheck;
            });
            IsJoining = false;
            if (!_closing.IsCancellationRequested)
                RefreshHeader();
        }

        /// <summary>Показывает, куда ведёт приглашение из сообщения, и вступает, если пользователь согласен.</summary>
        /// <returns>Чат, который теперь можно открыть; пустой, если вступить не вышло или пользователь передумал.</returns>
        public async Task<PeerId> AcceptInviteAsync(ISettingsHost host, string code)
        {
            var chat = default(PeerId);
            if (_isInviting)
                return chat;
            _isInviting = true;
            Error = null;
            await TryAsync(async () => chat = await AcceptAsync(host, code));
            _isInviting = false;
            return chat;
        }

        private async Task<PeerId> AcceptAsync(ISettingsHost host, string code)
        {
            var nowhere = default(PeerId);
            var answer = await _client.CheckInviteAsync(code, _closing.Token);
            var already = answer as ChatInviteAlready;
            if (already != null)
                return PeerId.From(already.Chat);
            var invite = answer as ChatInvite ?? InviteTo((answer as ChatInvitePeek)?.Chat as Channel);
            if (invite.SubscriptionPricing != null && !invite.CanRefulfillSubscription)
            {
                await host.TellAsync(Texts.InviteIsPaid);
                return nowhere;
            }
            if (!await host.ConfirmAsync(invite.Title, Texts.InviteText(invite), Texts.Join(invite)))
                return nowhere;
            var joined = await _client.JoinAsync(code); // не отменяется вместе с экраном, как и подписка
            if (joined.Result != JoinResult.Joined)
                await host.TellAsync(joined.Result == JoinResult.Requested ? Texts.JoinRequested : Texts.JoinNeedsCheck);
            return joined.Chat;
        }

        // Некоторые каналы сервер разрешает какое-то время смотреть, не вступая. Здесь приглашение в них такое же, как в остальные.
        private static ChatInvite InviteTo(Channel channel)
        {
            return new ChatInvite
            {
                Title = channel?.Title ?? "", Broadcast = channel?.Broadcast == true, RequestNeeded = channel?.JoinRequest == true,
                ParticipantsCount = channel?.ParticipantsCount ?? 0, Scam = channel?.Scam == true, Fake = channel?.Fake == true,
            };
        }

        /// <summary>Отписывается от канала или выходит из группы, если пользователь подтвердит.</summary>
        /// <returns>true — чат исчез из списка, экран можно закрывать.</returns>
        public async Task<bool> LeaveAsync(ISettingsHost host)
        {
            var group = Rights.Leavable(_client, Chat);
            if (_isLeaving || group == null)
                return false;
            _isLeaving = true;
            try
            {
                var deletesHistory = await ChatMenu.AskLeavingAsync(host, group);
                if (deletesHistory == null)
                    return false;
                Error = null;
                _hasLeft = await TryAsync(() => _client.LeaveAsync(Chat, deletesHistory.Value)); // не отменяется вместе с экраном, как и вступление
                return _hasLeft && (group is Channel || deletesHistory.Value);
            }
            finally
            {
                _isLeaving = false;
            }
        }

        /// <summary>Пользователь изменил текст в поле ввода.</summary>
        public void Typed(string text)
        {
            if (text == "" || IsEditing || DateTime.UtcNow - _typingSentAt < TypingSent)
                return;
            _typingSentAt = DateTime.UtcNow;
            _client.SendTyping(Chat);
        }

        /// <summary>Отправляет текст или сохраняет правку.</summary>
        /// <returns>false — не вышло, текст нужно оставить в поле ввода.</returns>
        public async Task<bool> SubmitAsync(string text)
        {
            text = text.Trim();
            if (text == "")
                return false;
            Error = null;
            var target = Target;
            if (!IsEditing)
            {
                Target = null;
                _typingSentAt = default(DateTime);
                OnSending();
                _client.SendMessage(Chat, text, target?.Id);
                return true;
            }
            if (!await TryAsync(() => _client.EditMessageAsync(Chat, target.Id, text, _closing.Token)))
                return false;
            StopTargeting();
            return true;
        }

        public void SendSticker(Sticker sticker)
        {
            var target = IsEditing ? null : Target;
            StopTargeting();
            OnSending();
            _client.SendSticker(Chat, sticker, target?.Id);
        }

        /// <summary>Отправляет голосовое, даже если из чата уже вышли: запись готовится не сразу, и пропасть она не должна.</summary>
        public Task<bool> SendVoiceAsync(VoiceRecording recording)
        {
            var target = IsEditing ? null : Target;
            StopTargeting();
            OnSending();
            return TryAsync(() => _client.SendVoiceAsync(Chat, new MemoryStream(recording.Content), new VoiceInfo(recording.Seconds, recording.Waveform), target?.Id));
        }

        /// <summary>Голосовое начали слушать.</summary>
        public void Listened(MessageRow row)
        {
            if (row.IsOutgoing || !row.IsUnheard || !_client.IsLoggedIn)
                return;
            row.IsUnheard = false;
            _client.MarkListened(Chat, row.Id);
        }

        /// <summary>Отправляет фото или файл. Содержимое копируется сразу. Выход из чата отправку не отменяет.</summary>
        public Task<bool> SendFileAsync(Stream content, string name, string mimeType, bool isPhoto, string caption)
        {
            var target = IsEditing ? null : Target;
            StopTargeting();
            OnSending();
            return TryAsync(() => _client.SendFileAsync(Chat, content, name, mimeType, isPhoto, caption.Trim(), target?.Id));
        }

        /// <summary>Отправляет несколько фото одним сообщением.</summary>
        /// <param name="photos">Открывают фото JPEG; вызываются по очереди.</param>
        public Task<bool> SendPhotosAsync(IReadOnlyList<Func<Task<Stream>>> photos, string caption)
        {
            var target = IsEditing ? null : Target;
            StopTargeting();
            OnSending();
            return TryAsync(() => _client.SendPhotosAsync(Chat, photos, caption.Trim(), target?.Id));
        }

        /// <summary>Отправляет видеосообщение-кружок.</summary>
        public Task<bool> SendRoundAsync(SquareVideo video)
        {
            var target = IsEditing ? null : Target;
            StopTargeting();
            OnSending();
            return TryAsync(() => _client.SendRoundAsync(Chat, new MemoryStream(video.Content), new RoundInfo(video.Seconds, video.Side), target?.Id));
        }

        /// <summary>Экран закрывается: недописанное не пропадёт.</summary>
        public void SaveDraft(string text)
        {
            if (!IsEditing && !_hasLeft)
                _client.SaveDraft(Chat, text.Trim());
        }

        public void Reply(MessageRow row)
        {
            IsEditing = false;
            Target = row.First;
        }

        public void Edit(MessageRow row)
        {
            IsEditing = true;
            Target = row.Captioned;
        }

        public void StopTargeting()
        {
            Target = null;
            IsEditing = false;
        }

        public bool CanReply(MessageRow row)
        {
            return CanWrite && row.Id != 0 && !row.IsService;
        }

        public bool CanForward(MessageRow row)
        {
            return row.Id != 0 && !row.IsService && !((Message)row.Message).Noforwards && !IsProtected();
        }

        public bool CanEdit(MessageRow row)
        {
            var message = row.Captioned.Message as Message;
            return message != null && message.Out && message.FwdFrom == null && message.ViaBotId == null && !(message.Media is MessageMediaPoll);
        }

        public bool CanDelete(MessageRow row)
        {
            if (row.Id == 0)
                return true;
            var channel = _client.GetGroup(Chat) as Channel;
            return channel == null || row.IsOutgoing || channel.Creator || channel.AdminRights != null && channel.AdminRights.DeleteMessages;
        }

        /// <summary>Можно выбрать, удалять ли сообщение у собеседника.</summary>
        public bool CanDeleteForEveryone(MessageRow row)
        {
            return row.Id != 0 && !Chat.IsChannel && Chat.Id != _client.Self?.Id && (Chat.IsUser || row.IsOutgoing);
        }

        /// <summary>Удаляет сообщение, а неотправленное убирает из очереди.</summary>
        public Task<bool> DeleteAsync(MessageRow row, bool forEveryone)
        {
            if (row.Outgoing != null)
            {
                _client.Cancel(row.Outgoing);
                return Task.FromResult(true);
            }
            return TryAsync(() => _client.DeleteMessagesAsync(Chat, row.Parts.Select(part => part.Id).ToArray(), forEveryone, _closing.Token));
        }

        public Task<bool> ForwardAsync(MessageRow row, PeerId to)
        {
            return TryAsync(() => _client.ForwardMessagesAsync(Chat, row.Parts.Select(part => part.Id).ToArray(), to, _closing.Token));
        }

        #region Опросы

        /// <summary>Нажат ответ опроса: он отмечается, если можно выбрать несколько, а иначе голос отправляется сразу.</summary>
        public Task ChooseAsync(MessageRow row, PollOption option)
        {
            var poll = row.Poll;
            if (poll == null || !poll.CanVote || !poll.Options.Contains(option) || row.Id == 0)
                return Task.FromResult(true);
            if (!poll.IsMultiple)
                return VoteAsync(row, option);
            option.IsSelected = !option.IsSelected;
            return Task.FromResult(true);
        }

        /// <summary>Отправляет отмеченные ответы.</summary>
        public Task VoteAsync(MessageRow row)
        {
            var chosen = row.Poll?.CanVote == true ? row.Poll.Options.Where(option => option.IsSelected).ToArray() : new PollOption[0];
            return chosen.Length == 0 ? Task.FromResult(true) : VoteAsync(row, chosen);
        }

        public bool CanRetract(MessageRow row)
        {
            return row.Poll?.CanRetract == true;
        }

        public Task RetractAsync(MessageRow row)
        {
            return VoteAsync(row, new PollOption[0]);
        }

        private async Task VoteAsync(MessageRow row, params PollOption[] options)
        {
            if (_isVoting)
                return;
            _isVoting = true;
            Error = null;
            await TryAsync(() => _client.VoteAsync(Chat, row.Id, options.Select(option => option.Id).ToArray(), _closing.Token));
            _isVoting = false;
        }

        private void OnPoll(UpdateMessagePoll update)
        {
            OnUi(() =>
            {
                foreach (var row in Rows.Where(row => row.Poll?.Id == update.PollId).ToList())
                {
                    Polls.Merge((Message)row.Message, update);
                    row.ShowPoll();
                }
            });
        }

        // О чужих голосах сервер сам сообщает не всегда, а в кэше результаты старые.
        private async void RefreshPolls()
        {
            foreach (var row in Rows.Where(row => row.Poll?.IsClosed == false && row.Id != 0).Reverse().Take(MaxPolls).ToList())
                if (_refreshedPolls.Add(row.Id))
                    await IgnoreAsync(() => _client.RefreshPollAsync(Chat, row.Id, row.Poll.Hash, _closing.Token));
        }

        private static async Task IgnoreAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception)
            {
                // Без свежих чисел опрос прочитать можно.
            }
        }

        #endregion

        #region Кнопки ботов

        // Бота ещё не запускали: без этого он не может написать первым.
        private bool NeedsStart
        {
            get
            {
                return Chat.IsUser && !_isStarted && _client.GetUser(Chat.Id)?.Bot == true && (_start != null || !HasMore && !IsLoading && Rows.Count == 0);
            }
        }

        private async Task StartAsync()
        {
            _isStarted = true;
            Error = null;
            RefreshHeader();
            if (_start == null)
                _client.SendMessage(Chat, "/start");
            else if (!await TryAsync(() => _client.StartBotAsync(Chat, _start)))
                _isStarted = false; // можно попробовать ещё раз
            if (!_closing.IsCancellationRequested)
                RefreshHeader();
        }

        /// <summary>Клавиатуру бота задаёт последнее сообщение, в котором о ней сказано.</summary>
        private void RefreshKeyboard()
        {
            var owner = Rows.LastOrDefault(row => IsAboutKeyboard(row.Message as Message));
            var markup = (owner?.Message as Message)?.ReplyMarkup;
            var keyboard = markup as ReplyKeyboardMarkup;
            // Одноразовую клавиатуру убирает ответ, даже если он отправлен с другого устройства. О своих сообщениях известно, на что
            // они отвечали, а по номеру это не понять: пока ответ шёл до сервера, бот мог задать следующий вопрос.
            var isUsed = keyboard?.SingleUse == true && (owner.Id == _pressedKeyboardId || Rows.Any(row => row.Id > owner.Id && row.IsOutgoing && !_sentHere.Contains(row.Id)));
            if ((owner?.Id ?? 0) == _keyboardId && isUsed == _isKeyboardUsed)
                return;
            _keyboardId = owner?.Id ?? 0;
            _isKeyboardUsed = isUsed;
            Keyboard = keyboard == null || isUsed ? null : BotButton.Of(keyboard);
            // Некоторые боты понимают ответ, только если он прикреплён к вопросу.
            var needsReply = markup is ReplyKeyboardForceReply || keyboard?.ForceReply == true;
            if (needsReply && Target == null && CanReply(owner) && Rows.LastOrDefault() == owner)
                Reply(owner);
        }

        /// <summary>Отправляет команду, которую нажали в тексте или выбрали в списке.</summary>
        public void SendCommand(string command)
        {
            if (!CanWrite)
                return;
            // В группе несколько ботов: без имени команду выполнили бы не те или никто.
            var known = Chat.IsUser || command.Contains("@") ? new BotCommandRow[0] : Commands.Where(item => item.Name == command && item.Bot != null).ToArray();
            OnSending();
            _client.SendMessage(Chat, known.Length == 1 ? known[0].Full : command);
        }

        // Пользователь что-то отправляет: на предложенные ботом кнопки он уже ответил.
        private void OnSending()
        {
            ForgetUnread();
            _pressedKeyboardId = _keyboardId;
            RefreshKeyboard();
        }

        private static bool IsAboutKeyboard(Message message)
        {
            if (message?.ReplyMarkup == null || message.Out)
                return false;
            var keyboard = message.ReplyMarkup as ReplyKeyboardMarkup;
            var hide = message.ReplyMarkup as ReplyKeyboardHide;
            var force = message.ReplyMarkup as ReplyKeyboardForceReply;
            // В группе бот может обращаться не ко всем: тогда он отвечает на сообщение или упоминает человека.
            var isSelective = keyboard?.Selective ?? hide?.Selective ?? force?.Selective ?? false;
            return (keyboard != null || hide != null || force != null) && (!isSelective || message.Mentioned);
        }

        /// <summary>Нажата кнопка бота.</summary>
        /// <param name="row">Сообщение, под которым она стоит; null — кнопка вместо клавиатуры.</param>
        /// <returns>Куда перейти; null — никуда.</returns>
        public async Task<TextPart> PressAsync(ISettingsHost host, MessageRow row, BotButton button)
        {
            if (button.IsBusy || !button.IsEnabled)
                return null;
            button.IsBusy = true;
            Error = null;
            TextPart link = null;
            await TryAsync(async () => link = row == null ? await PressKeyAsync(host, button) : await PressInlineAsync(host, row, button));
            button.IsBusy = false;
            return link;
        }

        private async Task<TextPart> PressInlineAsync(ISettingsHost host, MessageRow row, BotButton button)
        {
            // Со входом на сайт через Telegram ссылка открылась бы сразу с аккаунтом. Без него это просто ссылка.
            var url = (button.Action as InlineButtonTypeUrl)?.Url ?? (button.Action as InlineButtonTypeUrlAuth)?.Url;
            if (url != null)
                return await LinkAsync(host, url);
            var profile = button.Action as InlineButtonTypeUserProfile;
            if (profile != null)
                return TextPart.Of(PeerId.User(profile.UserId));
            var copy = button.Action as InlineButtonTypeCopy;
            if (copy != null)
            {
                await host.ShowTextAsync(copy.CopyText);
                return null;
            }
            var callback = button.Action as InlineButtonTypeCallback;
            if (callback == null || callback.RequiresPassword)
            {
                await host.TellAsync(callback == null ? Texts.ButtonIsUseless : Texts.ButtonNeedsPassword);
                return null;
            }
            MessagesBotCallbackAnswer answer;
            try
            {
                answer = await _client.PressAsync(Chat, row.Id, callback.Data, _closing.Token);
            }
            catch (RpcException e) when (e.Type == "BOT_RESPONSE_TIMEOUT" || e.Code == -503)
            {
                ShowNotice(Texts.BotIsSilent);
                return null;
            }
            if (!string.IsNullOrEmpty(answer.Message))
            {
                if (answer.Alert || answer.Message.Length > MaxNotice)
                    await host.TellAsync(answer.Message);
                else
                    ShowNotice(answer.Message);
            }
            return string.IsNullOrEmpty(answer.Url) ? null : await LinkAsync(host, answer.Url);
        }

        private static async Task<TextPart> LinkAsync(ISettingsHost host, string url)
        {
            var link = TextPart.Of(url);
            if (link == null)
                await host.TellAsync(Texts.ButtonIsUseless);
            return link;
        }

        private async Task<TextPart> PressKeyAsync(ISettingsHost host, BotButton button)
        {
            var keyboardId = _keyboardId; // пока идёт вопрос о номере, бот мог прислать новую
            if (button.Action is ButtonTypeRequestPhone)
            {
                if (!await host.ConfirmAsync(Texts.SharePhoneTitle, ProfileSettings.PhoneOf(_client.Self), Texts.SharePhone))
                    return null;
                await _client.SendOwnContactAsync(Chat, keyboardId);
            }
            else if (button.Action is ButtonTypeRequestGeoLocation)
            {
                if (!await host.ConfirmAsync(Texts.SharePlaceTitle, Texts.SharePlaceExplanation, Texts.SharePhone))
                    return null;
                var place = await host.FindPlaceAsync();
                if (place == null)
                {
                    await host.TellAsync(Texts.NoPlace);
                    return null;
                }
                await _client.SendLocationAsync(Chat, keyboardId, place.Latitude, place.Longitude);
            }
            else if (button.Action is ButtonTypeDefault)
            {
                _client.SendMessage(Chat, button.Text, Chat.IsUser ? (int?)null : keyboardId);
            }
            else
            {
                await host.TellAsync(Texts.ButtonIsUseless);
                return null;
            }
            _pressedKeyboardId = keyboardId;
            RefreshKeyboard();
            return null;
        }

        /// <summary>Короткий ответ бота виден под названием чата несколько секунд.</summary>
        private async void ShowNotice(string text)
        {
            var number = ++_typingShown;
            _typing = text;
            RefreshHeader();
            await Task.Delay(NoticeShown);
            if (number != _typingShown || _closing.IsCancellationRequested)
                return;
            _typing = null;
            RefreshHeader();
        }

        #endregion

        #region Реакции

        public bool CanReact(MessageRow row)
        {
            var message = row.First.Message as Message;
            return message != null && message.Reactions?.ReactionsAsTags != true && !(Chat.IsUser && Chat.Id == _client.Self?.Id);
        }

        /// <summary>Реакции, которые можно поставить в этом чате; пусто — они здесь выключены или связи нет.</summary>
        public async Task<ReactionIcon[]> GetReactionsAsync()
        {
            if (_reactionChoice != null)
                return _reactionChoice;
            await TryAsync(async () =>
            {
                var all = await _client.Reactions.GetAsync();
                var allowed = Chat.IsUser ? null : (await _client.GetProfileAsync(Chat, _closing.Token)).Reactions;
                _reactionChoice = allowed == null ? all : all.Where(icon => allowed.Contains(icon.Emoji)).ToArray();
            });
            return _reactionChoice ?? new ReactionIcon[0];
        }

        /// <summary>Ставит реакцию, а если она уже стоит — убирает.</summary>
        public Task<bool> ReactAsync(MessageRow row, ReactionIcon icon)
        {
            return ReactAsync(row, icon.Reaction);
        }

        public Task<bool> ReactAsync(MessageRow row, ReactionRow reaction)
        {
            return ReactAsync(row, reaction.Reaction);
        }

        private async Task<bool> ReactAsync(MessageRow row, ReactionBase reaction)
        {
            row = row.First; // реакции альбома стоят на первом сообщении
            var message = (Message)row.Message;
            var before = message.Reactions;
            var chosen = Reactions.Toggle(before, reaction, (_client.Self as User)?.Premium == true);
            var after = Reactions.With(before, chosen);
            // Ответа ждать незачем: реакция видна сразу, а если не вышло, исчезнет.
            row.ShowReactions(_client, after);
            var isDone = await TryAsync(() => _client.Reactions.SendAsync(Chat, message.Id, chosen, _closing.Token));
            if (!isDone && !_closing.IsCancellationRequested && (row.Message as Message)?.Reactions == after)
                row.ShowReactions(_client, before);
            return isDone;
        }

        /// <summary>Можно посмотреть, кто как отреагировал.</summary>
        public bool CanSeeReactions(MessageRow row)
        {
            var reactions = (row.First.Message as Message)?.Reactions;
            return reactions != null && reactions.CanSeeList && reactions.Results.Length > 0;
        }

        /// <returns>Строки «👍 Анна»; null — не вышло.</returns>
        public async Task<string[]> GetWhoReactedAsync(MessageRow row)
        {
            string[] who = null;
            await TryAsync(async () =>
            {
                var list = await _client.Reactions.GetListAsync(Chat, row.First.Id, _closing.Token);
                await _client.Reactions.LoadCustomAsync(list.Select(item => item.Reaction), _closing.Token);
                who = list.Select(item => ((_client.Reactions.Find(item.Reaction)?.Emoji ?? Reactions.KeyOf(item.Reaction)) + " " + Texts.Title(_client.GetTitle(PeerId.From(item.PeerId)))).Trim()).ToArray();
            });
            return who;
        }

        private void OnReactions(PeerId chat, int id, MessageReactions reactions)
        {
            if (chat == Chat)
                OnUi(() =>
                {
                    var row = Find(id);
                    var message = row?.Message as Message;
                    if (message == null)
                        return;
                    row.ShowReactions(_client, Reactions.Merge(message.Reactions, reactions));
                    LoadReactionIcons();
                });
        }

        // Пока чат открыт, числа под последними сообщениями обновляются: в каналах и больших группах сервер
        // рассказывает о чужих реакциях, только если спросить.
        private async void FollowReactions()
        {
            try
            {
                if (!_client.CanReach(Chat))
                    await _reachable.Task;
                await _client.Reactions.GetAsync();
                LoadReactionIcons();
                while (Chat.IsChannel)
                {
                    await Task.Delay(ReactionsRefresh, _closing.Token);
                    var ids = Rows.Where(row => row.Id != 0 && !row.IsService).Select(row => row.Id).Reverse().Take(MaxFollowed).ToArray();
                    if (ids.Length > 0 && _client.IsLoggedIn)
                        await _client.Reactions.RefreshAsync(Chat, ids, _closing.Token);
                }
            }
            catch (Exception)
            {
                // Без свежих чисел переписку читать можно; в следующий раз они загрузятся.
            }
        }

        // Картинки приходят позже самих сообщений.
        private async void LoadReactionIcons()
        {
            try
            {
                var custom = Rows.Where(row => row.Reactions != null).SelectMany(row => row.Reactions).Select(r => r.Reaction).ToList();
                await _client.Reactions.LoadCustomAsync(custom, _closing.Token);
                foreach (var row in Rows.Where(row => row.Reactions != null && row.Reactions.Any(r => r.Picture == null)).ToList())
                    if (row.Reactions.Any(r => r.Picture == null && _client.Reactions.Find(r.Reaction)?.Picture != null))
                        row.ShowReactions(_client, ((Message)row.Message).Reactions);
            }
            catch (Exception)
            {
                // Вместо картинок останутся эмодзи.
            }
        }

        #endregion

        /// <summary>Повторяет отправку после ошибки.</summary>
        public void Resend(MessageRow row)
        {
            if (row.State == MessageState.Failed)
                _client.Resend(row.Outgoing);
        }

        /// <summary>Скачивает файл сообщения и открывает его.</summary>
        /// <returns>null, если не вышло: причина в <see cref="Error"/>.</returns>
        public async Task<Stream> OpenFileAsync(MessageRow row)
        {
            Stream stream = null;
            var progress = new FileProgress(loaded => OnUi(() => ShowProgress(row, loaded)));
            if (!_client.IsFileLoaded(row.File))
                ShowProgress(row, 0);
            await TryAsync(async () => stream = await _client.OpenFileAsync(row.File, progress, _closing.Token));
            row.Progress = 0;
            if (row.FileName != null)
                row.FileInfo = Texts.FileSize(row.File.Size);
            return stream;
        }

        /// <summary>Чат, на который ведёт упоминание или ссылка.</summary>
        /// <returns>Пустой адрес, если такого нет.</returns>
        public async Task<PeerId> FindMentionedAsync(TextPart part)
        {
            var found = part.Person;
            if (part.Username != null)
                await TryAsync(async () => found = await _client.ResolveUsernameAsync(part.Username, _closing.Token));
            return found;
        }

        private async Task<bool> TryAsync(Func<Task> action)
        {
            try
            {
                await action();
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception e)
            {
                Error = Texts.Explain(e);
                return false;
            }
        }

        private static void ShowProgress(MessageRow row, long loaded)
        {
            row.Progress = row.File.Size == 0 ? 0.01 : Math.Max(0.01, (double)loaded / row.File.Size);
            if (row.FileName != null)
                row.FileInfo = Texts.FileSize(loaded) + " / " + Texts.FileSize(row.File.Size);
        }

        #endregion

        #region Изменения

        protected override void OnClosed()
        {
            _closing.Cancel();
            _reachable.TrySetCanceled();
            _client.CloseChat();
            _client.Events.MessageAdded -= OnMessage;
            _client.Events.MessageChanged -= OnChanged;
            _client.Events.ReactionsChanged -= OnReactions;
            _client.Events.PollChanged -= OnPoll;
            _client.Events.MessagesDeleted -= OnDeleted;
            _client.Events.HistoryLost -= OnHistoryLost;
            _client.Events.OutgoingChanged -= OnOutgoing;
            _client.Events.OutgoingRemoved -= OnOutgoingRemoved;
            _client.Events.ChatChanged -= OnPeerChanged;
            _client.Events.PeerChanged -= OnPeerChanged;
            _client.Events.Typing -= OnTyping;
        }

        private void OnMessage(PeerId chat, MessageBase message)
        {
            if (chat != Chat)
                return;
            OnUi(() =>
            {
                _changedWhileLoading[message.Id()] = message;
                StopTypingOf(message);
                // На пустой экран страница придёт целиком, а новое сообщение раньше неё скрыло бы пропуск между ними.
                if (Rows.Any(row => row.Id != 0) || _loading == null || _loading.IsCompleted)
                    Put(message);
                RefreshKeyboard();
            });
        }

        private void OnChanged(PeerId chat, MessageBase message)
        {
            if (chat != Chat)
                return;
            OnUi(() =>
            {
                _changedWhileLoading[message.Id()] = message;
                // Старые сообщения, до которых не долистали, придут со своей страницей уже исправленными.
                if (Find(message.Id()) != null)
                    Put(message);
            });
        }

        private void OnDeleted(PeerId chat, int[] ids)
        {
            if (chat != Chat && !(chat.IsEmpty && !Chat.IsChannel))
                return;
            OnUi(() =>
            {
                foreach (var id in ids)
                {
                    _deletedWhileLoading.Add(id);
                    var row = Find(id);
                    if (row != null)
                        Remove(row);
                }
                RefreshKeyboard();
            });
        }

        private void OnHistoryLost(PeerId chat)
        {
            if (chat != Chat)
                return;
            OnUi(() =>
            {
                _lostAfter = Math.Min(_lostAfter ?? int.MaxValue, Rows.LastOrDefault(row => row.Id != 0)?.Id ?? 0);
                if (_loading == null || _loading.IsCompleted)
                    OpenAsync();
            });
        }

        private void OnOutgoing(OutgoingMessage outgoing)
        {
            if (outgoing.Chat == Chat)
                OnUi(() =>
                {
                    if (_client.GetOutgoing(Chat).Contains(outgoing)) // пока событие шло, сообщение могли отменить или доставить
                        Put(outgoing);
                });
        }

        private void OnOutgoingRemoved(OutgoingMessage outgoing, MessageBase sent)
        {
            if (outgoing.Chat != Chat)
                return;
            OnUi(() =>
            {
                if (sent != null)
                    _sentHere.Add(sent.Id());
                var row = Rows.LastOrDefault(r => r.Outgoing == outgoing);
                if (row == null)
                    return;
                // Строка остаётся на экране и лишь меняет отметку. Но если доставленное уже показано, она лишняя.
                if (sent == null || Find(sent.Id()) != null || _deletedWhileLoading.Contains(sent.Id()))
                {
                    Remove(row);
                    return;
                }
                var from = Rows.IndexOf(row);
                row.Show(_client, sent);
                var to = PlaceOf(row.Id, row);
                if (from != to)
                    Rows.Move(from, to);
                Arrange(Math.Min(from, to), Math.Max(from, to) + 1);
                RefreshKeyboard();
            });
        }

        private void OnPeerChanged(PeerId peer)
        {
            if (peer == Chat)
                OnUi(() =>
                {
                    RefreshHeader();
                    if (_client.CanReach(Chat))
                        _reachable.TrySetResult(true);
                });
        }

        private void OnTyping(PeerId chat, PeerId who, SendMessageActionBase action)
        {
            if (chat != Chat)
                return;
            OnUi(async () =>
            {
                var number = ++_typingShown;
                _typing = action is SendMessageCancelAction ? null : Texts.Typing(Chat.IsUser ? null : Texts.Title(_client.GetTitle(who)), action);
                RefreshHeader();
                await Task.Delay(TypingShown);
                if (number != _typingShown || _closing.IsCancellationRequested)
                    return;
                _typing = null;
                RefreshHeader();
            });
        }

        private void StopTypingOf(MessageBase message)
        {
            if (_typing == null || message.IsOutgoing())
                return;
            _typing = null;
            _typingShown++;
            RefreshHeader();
        }

        #endregion

        #region Строки

        private MessageRow Find(int id)
        {
            var index = PlaceOf(id, null);
            return index < Rows.Count && Rows[index].Id == id ? Rows[index] : null;
        }

        /// <summary>Место сообщения с этим номером. Строки упорядочены по номеру, неотправленные — в конце.</summary>
        /// <param name="except">Строка, которую при поиске не считать.</param>
        private int PlaceOf(int id, MessageRow except)
        {
            // Неотправленные стоят в самом конце.
            var end = Rows.Count;
            while (end > 0 && (Rows[end - 1].Id == 0 || Rows[end - 1] == except))
                end--;
            var start = 0;
            while (start < end)
            {
                var middle = (start + end) / 2;
                if (Rows[middle].Id < id)
                    start = middle + 1;
                else
                    end = middle;
            }
            return start;
        }

        private void Put(MessageBase message)
        {
            if (message is MessageEmpty)
                return;
            var row = Find(message.Id());
            if (row != null)
            {
                row.Show(_client, message);
                Arrange(Rows.IndexOf(row), Rows.IndexOf(row) + 1);
                return;
            }
            row = new MessageRow(message);
            row.Show(_client, message);
            var place = PlaceOf(message.Id(), null);
            Rows.Insert(place, row);
            Arrange(place, place + 1);
        }

        private void Put(OutgoingMessage outgoing)
        {
            var row = Rows.LastOrDefault(r => r.Outgoing == outgoing);
            if (row != null)
            {
                row.Show(outgoing);
                return;
            }
            row = new MessageRow(outgoing);
            row.Show(outgoing);
            Rows.Add(row);
            Arrange(Rows.Count - 1, Rows.Count - 1);
        }

        private void Remove(MessageRow row)
        {
            if (Target == row)
                StopTargeting();
            if (FirstUnread == row)
                FirstUnread = null;
            var index = Rows.IndexOf(row);
            Rows.RemoveAt(index);
            Arrange(index, index);
        }

        /// <summary>Обновляет то, что зависит от соседей: дату, автора, цитату, отметку о прочтении.</summary>
        private void Arrange(int from, int to)
        {
            from = Math.Max(0, from - 1);
            // Альбом меняется целиком: кто показывает картинки, зависит от всех его сообщений.
            while (from > 0 && from < Rows.Count && Rows[from - 1].IsTogetherWith(Rows[from]))
                from--;
            while (to >= 0 && to + 1 < Rows.Count && Rows[to].IsTogetherWith(Rows[to + 1]))
                to++;
            for (var i = from; i <= to && i < Rows.Count; i++)
            {
                var row = Rows[i];
                var start = i;
                while (start > 0 && Rows[start - 1].IsTogetherWith(Rows[start]))
                    start--;
                var end = i;
                while (end + 1 < Rows.Count && Rows[end].IsTogetherWith(Rows[end + 1]))
                    end++;
                row.SetAlbum(i == end && start < end ? Rows.Skip(start).Take(end - start + 1).ToArray() : null, i < end ? Rows[end] : null);
                if (row.IsHidden)
                {
                    row.Day = row.Author = null;
                    MoveUnread(row);
                    ShowState(row);
                    continue;
                }
                var previous = start == 0 ? null : Rows[start - 1];
                var isNewDay = previous == null || Texts.ToLocal(previous.Date).Date != Texts.ToLocal(row.Date).Date;
                row.Day = isNewDay ? Texts.Day(row.Date, DateTime.Now) : null;
                var isSameAuthor = !isNewDay && !previous.IsService && previous.AuthorId == row.AuthorId;
                row.Author = Chat.IsUser || row.IsOutgoing || row.IsService || row.AuthorId == Chat || isSameAuthor ? null : Texts.Title(_client.GetTitle(row.AuthorId));
                ShowReply(row);
                ShowState(row);
            }
        }

        // Черта «новые сообщения» стояла над картинкой, которая теперь показана в альбоме.
        private void MoveUnread(MessageRow row)
        {
            if (!row.StartsUnread)
                return;
            row.StartsUnread = false;
            FirstUnread = row.Shown;
            FirstUnread.StartsUnread = true;
        }

        private void ShowReply(MessageRow row)
        {
            if (row.ReplyToId == 0)
                return;
            var original = Find(row.ReplyToId)?.Message;
            var quote = ((row.Message as Message)?.ReplyTo as MessageReplyHeader)?.QuoteText;
            row.ReplyTitle = original == null ? Texts.Message : original.IsOutgoing() ? Texts.You : Texts.Title(_client.GetTitle(original.Author(_client.Self?.Id ?? 0)));
            row.ReplyText = quote ?? (original == null ? "" : Texts.Describe(_client, original));
        }

        private void ShowState(MessageRow row)
        {
            if (row.Id != 0)
                row.State = !row.IsOutgoing || row.IsService ? MessageState.Received : row.Id <= _readByOther ? MessageState.Read : MessageState.Sent;
        }

        private void MarkUnread()
        {
            if (FirstUnread != null || _readAtStart == 0)
                return;
            var index = Rows.TakeWhile(row => row.Id == 0 || row.Id <= _readAtStart || row.IsOutgoing).Count();
            // Черта нужна, только если выше неё есть прочитанное: иначе неизвестно, где началось новое.
            if (index == 0 || index == Rows.Count)
                return;
            FirstUnread = Rows[index].Shown;
            FirstUnread.StartsUnread = true;
        }

        private void ForgetUnread()
        {
            if (FirstUnread != null)
                FirstUnread.StartsUnread = false;
        }

        #endregion

        #region Заголовок

        private void RefreshHeader()
        {
            Title = Chat.Id == _client.Self?.Id && Chat.IsUser ? Texts.SavedMessages : Texts.Title(_client.GetTitle(Chat));
            CanWrite = Rights.CanWrite(_client, Chat);
            var joinable = Rights.Joinable(_client, Chat);
            JoinTitle = NeedsStart ? Texts.StartBot : joinable == null || _isJoinRequested ? null : Texts.Join(joinable);
            var leavable = Rights.Leavable(_client, Chat);
            LeaveTitle = leavable == null ? null : Texts.Leave(leavable);
            Note = NeedsStart && !string.IsNullOrEmpty(_botDescription) ? _botDescription : joinable != null && _isJoinRequested ? Texts.JoinRequested : CanWrite || joinable != null ? null : Texts.CannotWrite;
            Status = _typing ?? Texts.Status(_client, Chat, DateTime.UtcNow) ?? _membersText;

            var read = _client.GetChat(Chat)?.ReadOutboxMaxId ?? 0;
            if (read == _readByOther)
                return;
            _readByOther = read;
            foreach (var row in Rows)
                ShowState(row);
        }

        // Сколько в канале подписчиков, сервер сообщает только в подробностях о нём.
        private async void LoadProfile()
        {
            var channel = _client.GetGroup(Chat) as Channel;
            var needsMembers = Chat.IsChannel && Texts.Status(_client, Chat, DateTime.UtcNow) == null;
            // Команды бывают у ботов и у групп, где есть боты.
            var hasCommands = Chat.IsUser ? _client.GetUser(Chat.Id)?.Bot == true : channel?.Broadcast != true;
            if (!needsMembers && !hasCommands)
                return;
            try
            {
                if (!_client.CanReach(Chat))
                    await _reachable.Task;
                var profile = await _client.GetProfileAsync(Chat, _closing.Token);
                if (_closing.IsCancellationRequested)
                    return;
                if (needsMembers && profile.MembersCount != null)
                    _membersText = Texts.Members(profile.MembersCount.Value, channel?.Broadcast == true);
                if (hasCommands)
                    Commands = profile.Bots.SelectMany(bot => (bot.Commands ?? new BotCommand[0]).Select(command =>
                        new BotCommandRow(command, Chat.IsUser || bot.UserId == null ? null : _client.GetUser(bot.UserId.Value)?.Username))).ToArray();
                _botDescription = Chat.IsUser ? profile.Bots.FirstOrDefault()?.Description : null;
                RefreshHeader();
            }
            catch (Exception)
            {
                // Без числа участников и списка команд можно обойтись: команду можно и напечатать.
            }
        }

        private async void LoadAd()
        {
            try
            {
                if (!_client.CanReach(Chat))
                    await _reachable.Task;
                var ad = await _client.GetAdAsync(Chat, _closing.Token);
                if (ad != null && !_closing.IsCancellationRequested)
                    Ad = new AdRow(_client, Chat, ad);
            }
            catch (Exception)
            {
                // Чат открывают не ради рекламы: в следующий раз она загрузится.
            }
        }

        /// <summary>На рекламу пожаловались: она исчезает.</summary>
        public void HideAd()
        {
            Ad = null;
        }

        private bool IsProtected()
        {
            var group = _client.GetGroup(Chat);
            return (group as Channel)?.Noforwards ?? (group as Chat)?.Noforwards ?? false;
        }

        #endregion

        private sealed class FileProgress : IProgress<long>
        {
            private readonly Action<long> _report;

            public FileProgress(Action<long> report)
            {
                _report = report;
            }

            public void Report(long value)
            {
                _report(value);
            }
        }
    }
}
