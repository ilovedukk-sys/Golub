using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.MTProto;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Client
{
    /// <summary>
    /// Клиент Telegram: вход, чаты и сообщения. Методы можно вызывать из любого потока. Те, что возвращают данные
    /// сразу, читают кэш и не ждут сети; объекты API из него менять нельзя.
    /// </summary>
    public sealed class TelegramClient : IPeerNames
    {
        private static readonly DbKey OwnerKey = new DbKey(Table.Common, 1);

        private readonly object _sync;
        private readonly TelegramOptions _options;
        private readonly SecretStore _secrets;
        private readonly Database _database;
        private readonly FileStore _files;
        private MtpClient _connection;
        private ApiConnection _api;
        private Account _account;
        private LoginFlow _login;
        private bool _isConnected;
        private bool _isSuspended;
        private bool _isClosed;

        private TelegramClient(object sync, TelegramOptions options, SecretStore secrets, Database database)
        {
            _sync = sync;
            _options = options;
            _secrets = secrets;
            _database = database;
            _files = new FileStore(sync, options.Files, Events);
            Proxies = new ProxyList(secrets, ApplyProxy, CheckProxyAsync);
            _secrets.WriteFailed += Events.RaiseFailed;
            _database.WriteFailed += Events.RaiseFailed;
        }

        public ClientEvents Events { get; } = new ClientEvents();

        public ProxyList Proxies { get; }

        /// <summary>Вход выполнен. После выхода приходит событие <see cref="ClientEvents.LoggedOut"/>.</summary>
        public bool IsLoggedIn
        {
            get
            {
                lock (_sync)
                    return _account != null;
            }
        }

        /// <summary>Связь с сервером есть.</summary>
        public bool IsConnected
        {
            get
            {
                lock (_sync)
                    return _isConnected;
            }
        }

        /// <summary>Догружаются пропущенные обновления: чаты могут быть устаревшими.</summary>
        public bool IsSyncing
        {
            get { return Read(account => account.IsSyncing); }
        }

        /// <summary>Вход в аккаунт. После выхода из него нужно взять новый объект.</summary>
        public LoginFlow Login
        {
            get
            {
                lock (_sync)
                    return _login;
            }
        }

        /// <summary>Владелец аккаунта; null — вход не выполнен.</summary>
        public User Self
        {
            get { return Read(account => account.Peers.User(account.Peers.SelfId)); }
        }

        long IPeerNames.SelfId
        {
            get { return Read(account => account.Peers.SelfId); }
        }

        /// <summary>Время по часам сервера, UTC.</summary>
        public DateTime ServerTime
        {
            get
            {
                lock (_sync)
                    return _connection.ServerTime;
            }
        }

        /// <summary>
        /// Открывает сохранённые данные. Если вход уже был, чаты доступны сразу, а пропущенное догружается в фоне.
        /// </summary>
        public static async Task<TelegramClient> OpenAsync(TelegramOptions options)
        {
            var sync = new object();
            var secrets = await SecretStore.OpenAsync(options.Secrets).ConfigureAwait(false);
            var database = await Database.OpenAsync(sync, options.Cache, options.Connection.Crypto, options.Timings.Flush).ConfigureAwait(false);
            options.Connection.Store = secrets;
            options.Connection.Proxy = secrets.ActiveProxy;
            var client = new TelegramClient(sync, options, secrets, database);
            lock (sync)
            {
                client.OpenConnection();
                if (secrets.SelfId != 0)
                    client.StartAccount(null);
            }
            var ignored = client._files.CleanAsync();
            return client;
        }

        #region Чаты и собеседники

        /// <summary>Загруженная часть списка чатов, по порядку.</summary>
        /// <param name="folderId">0 — все чаты, 1 — архив, остальное — <see cref="ChatFolder.Id"/>.</param>
        public IReadOnlyList<ChatItem> GetChats(int folderId = 0)
        {
            return Read(account => account.ChatsOf(folderId)) ?? new List<ChatItem>();
        }

        /// <summary>Папки, как их расставил пользователь. Если он их не создавал, здесь одна — «все чаты».</summary>
        public IReadOnlyList<ChatFolder> GetFolders()
        {
            return Read(account => account.Folders.All) ?? new List<ChatFolder> { new ChatFolder(0, null) };
        }

        /// <returns>null, если такого чата в списке нет.</returns>
        public ChatItem GetChat(PeerId chat)
        {
            return Read(account => account.Dialogs.Item(chat));
        }

        /// <summary>Непрочитанное в известных чатах: для плитки и папок.</summary>
        public Unread GetUnread(int folderId = 0)
        {
            return new Unread(Read(account => account.ChatsOf(folderId, true)) ?? new List<ChatItem>(), this, ServerTime);
        }

        /// <summary>Загружает следующую часть списка чатов.</summary>
        /// <returns>false, если список загружен целиком.</returns>
        public Task<bool> LoadMoreChatsAsync(int folderId = 0, CancellationToken cancellation = default(CancellationToken))
        {
            return folderId <= Dialogs.ArchiveFolder ? Current().LoadMoreChatsAsync(folderId, cancellation)
                : Current().LoadMoreOfFolderAsync(folderId, cancellation);
        }

        public User GetUser(long id)
        {
            return Read(account => account.Peers.User(id));
        }

        /// <returns>Chat, Channel, их закрытые варианты или null.</returns>
        public ChatBase GetGroup(PeerId id)
        {
            return Read(account => account.Peers.Group(id));
        }

        /// <returns>Имя или название; null, если о собеседнике ничего не известно.</returns>
        public string GetTitle(PeerId id)
        {
            return Read(account => account.Peers.Title(id));
        }

        /// <summary>Официальная реклама Telegram в канале. Показывать её обязывают условия API.</summary>
        /// <returns>null, если здесь её не бывает или сейчас нет.</returns>
        public Task<ChatAd> GetAdAsync(PeerId chat, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().Ads.GetAsync(chat, cancellation);
        }

        /// <summary>Сообщает, что весь текст рекламы побывал на экране.</summary>
        public Task AdSeenAsync(ChatAd ad)
        {
            return Current().Ads.SeenAsync(ad);
        }

        /// <param name="isMedia">Нажали на вложение, а не на кнопку или ссылку.</param>
        public Task AdClickedAsync(ChatAd ad, bool isMedia)
        {
            return Current().Ads.ClickedAsync(ad, isMedia);
        }

        /// <param name="option">Выбранная причина; пусто — сначала спросить, какие они бывают.</param>
        public Task<ChannelsSponsoredMessageReportResultBase> ReportAdAsync(PeerId chat, ChatAd ad, byte[] option, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().Ads.ReportAsync(chat, ad, option, cancellation);
        }

        /// <summary>К этому собеседнику уже можно обращаться. О новом чате фоновая проверка узнаёт раньше приложения.</summary>
        public bool CanReach(PeerId id)
        {
            return Read(account => account.Peers.InputPeer(id) != null);
        }

        /// <summary>Находит человека, группу или канал по имени пользователя.</summary>
        public Task<PeerId> ResolveUsernameAsync(string username, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().Lookup.ResolveUsernameAsync(username, cancellation);
        }

        /// <summary>Ищет людей, группы и каналы по имени.</summary>
        public Task<FoundPeers> FindPeersAsync(string text, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().Lookup.FindPeersAsync(text, cancellation);
        }

        /// <summary>Ищет сообщения. В кэш они не попадают.</summary>
        /// <param name="chat">Где искать; пустой — во всех чатах.</param>
        /// <param name="after">Прошлая страница, если нужна следующая.</param>
        public Task<FoundMessages> FindMessagesAsync(PeerId chat, string text, FoundMessages after = null, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().Lookup.FindMessagesAsync(chat, text, after, cancellation);
        }

        /// <summary>Контакты по алфавиту.</summary>
        public Task<PeerId[]> GetContactsAsync(CancellationToken cancellation = default(CancellationToken))
        {
            return Current().Lookup.GetContactsAsync(cancellation);
        }

        /// <summary>Подробности о человеке, группе или канале.</summary>
        public Task<ChatProfile> GetProfileAsync(PeerId id, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().Lookup.GetProfileAsync(id, cancellation);
        }

        #endregion

        #region Переписка

        /// <summary>Сообщения, которые можно показать сразу, без сети.</summary>
        public HistoryPage GetCachedHistory(PeerId chat, int limit)
        {
            return Read(account => account.History.Read(chat, 0, limit)) ?? new HistoryPage(new MessageBase[0], false, false);
        }

        /// <summary>Сообщения старше <paramref name="before"/> (0 — самые новые): из кэша, если он полон, иначе с сервера.</summary>
        /// <param name="limit">Не больше 100. Сервер может вернуть меньше.</param>
        public Task<HistoryPage> GetHistoryAsync(PeerId chat, int before, int limit, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().GetHistoryAsync(chat, before, limit, cancellation);
        }

        /// <summary>
        /// Отмечает чат прочитанным до сообщения <paramref name="maxId"/> включительно. Без связи сервер узнает об этом позже.
        /// </summary>
        public void MarkRead(PeerId chat, int maxId)
        {
            Change(account => account.MarkRead(chat, maxId));
        }

        /// <summary>Отмечает голосовое прослушанным: отправитель это увидит.</summary>
        public void MarkListened(PeerId chat, int messageId)
        {
            Change(account => account.MarkListened(chat, messageId));
        }

        /// <summary>Чат открыт на экране: его счётчики уточняются, а канал начинает обновляться без пропусков.</summary>
        public void OpenChat(PeerId chat)
        {
            Change(account => account.Open(chat));
        }

        public void CloseChat()
        {
            lock (_sync)
                _account?.Close(); // экран чата может закрываться и потому, что вход завершён
        }

        /// <summary>
        /// Ставит сообщение в очередь. Оно переживёт потерю связи и перезапуск; о доставке сообщит
        /// <see cref="ClientEvents.OutgoingRemoved"/>.
        /// </summary>
        public OutgoingMessage SendMessage(PeerId chat, string text, int? replyTo = null)
        {
            if (string.IsNullOrWhiteSpace(text))
                throw new ArgumentException("Пустое сообщение отправить нельзя", nameof(text));
            OutgoingMessage message = null;
            Change(account => message = account.Send(chat, text, replyTo));
            Flush();
            return message;
        }

        /// <summary>Ставит стикер в очередь отправки: без связи он уйдёт, когда она появится.</summary>
        public OutgoingMessage SendSticker(PeerId chat, Sticker sticker, int? replyTo = null)
        {
            OutgoingMessage message = null;
            Change(account => message = account.Send(chat, sticker, replyTo));
            Flush();
            return message;
        }

        /// <exception cref="InvalidOperationException">Вход не выполнен.</exception>
        public Calls Calls
        {
            get { return Current().Calls; }
        }

        /// <exception cref="InvalidOperationException">Вход не выполнен.</exception>
        public AccountSettings Settings
        {
            get { return Current().Settings; }
        }

        /// <param name="id">0 — новая папка.</param>
        public FolderDraft EditFolder(int id)
        {
            return Read(account => account.EditFolder(id));
        }

        public Task SaveFolderAsync(FolderDraft draft, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().SaveFolderAsync(draft, cancellation);
        }

        /// <summary>Удаляет папку. Чаты в ней остаются.</summary>
        public Task DeleteFolderAsync(int id, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().DeleteFolderAsync(id, cancellation);
        }

        /// <param name="ids">Номера всех папок по порядку, вместе с нулём.</param>
        public Task OrderFoldersAsync(int[] ids, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().OrderFoldersAsync(ids, cancellation);
        }

        /// <summary>Папки, которые советует Telegram: готовая настройка и пояснение.</summary>
        public Task<DialogFilterSuggested[]> GetSuggestedFoldersAsync(CancellationToken cancellation = default(CancellationToken))
        {
            return Current().GetSuggestedFoldersAsync(cancellation);
        }

        /// <exception cref="InvalidOperationException">Вход не выполнен.</exception>
        public Reactions Reactions
        {
            get { return Current().Reactions; }
        }

        /// <summary>Недавние стикеры, от новых к старым.</summary>
        public Task<Sticker[]> GetRecentStickersAsync(CancellationToken cancellation = default(CancellationToken))
        {
            return Current().Stickers.GetRecentAsync(cancellation);
        }

        /// <summary>Установленные наборы стикеров, по порядку.</summary>
        public Task<StickerSet[]> GetStickerSetsAsync(CancellationToken cancellation = default(CancellationToken))
        {
            return Current().Stickers.GetSetsAsync(cancellation);
        }

        /// <summary>Убирает набор из установленных.</summary>
        public Task RemoveStickerSetAsync(StickerSet set, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().Stickers.RemoveAsync(set, cancellation);
        }

        public Task OrderStickerSetsAsync(long[] ids, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().Stickers.OrderAsync(ids, cancellation);
        }

        public Task<Sticker[]> GetStickersAsync(StickerSet set, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().Stickers.GetAsync(set, cancellation);
        }

        /// <summary>Меняет текст своего сообщения или подпись. Оформление текста при этом пропадает.</summary>
        public Task EditMessageAsync(PeerId chat, int messageId, string text, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().EditAsync(chat, messageId, text, cancellation);
        }

        /// <param name="messageIds">Не больше ста.</param>
        /// <param name="forEveryone">Удалить и у собеседника. В каналах и супергруппах сообщение всегда удаляется для всех.</param>
        public Task DeleteMessagesAsync(PeerId chat, int[] messageIds, bool forEveryone, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().DeleteAsync(chat, messageIds, forEveryone, cancellation);
        }

        /// <param name="messageIds">Не больше ста.</param>
        public Task ForwardMessagesAsync(PeerId from, int[] messageIds, PeerId to, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().ForwardAsync(from, messageIds, to, cancellation);
        }

        /// <summary>Подписывается на канал или вступает в супергруппу. После этого чат появится в списке.</summary>
        public Task<JoinResult> JoinAsync(PeerId chat, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().JoinAsync(chat, cancellation);
        }

        /// <summary>Узнаёт, куда ведёт приглашение, никуда не вступая.</summary>
        /// <param name="invite">Код из ссылки t.me/+код.</param>
        public Task<ChatInviteBase> CheckInviteAsync(string invite, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().Lookup.CheckInviteAsync(invite, cancellation);
        }

        /// <summary>Вступает в канал или группу по приглашению.</summary>
        public Task<InviteAnswer> JoinAsync(string invite, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().JoinAsync(invite, cancellation);
        }

        /// <summary>Отписывается от канала или выходит из группы. Канал и супергруппа сразу исчезают из списка чатов.</summary>
        /// <param name="deletesHistory">
        /// Только для обычной группы: удалить переписку у себя, чтобы и она исчезла. Иначе группа останется в списке, прочитать её можно.
        /// </param>
        public Task LeaveAsync(PeerId chat, bool deletesHistory = false, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().LeaveAsync(chat, deletesHistory, cancellation);
        }

        /// <summary>Удаляет переписку с человеком или с группой, из которой вышли. Чат исчезнет из списка.</summary>
        /// <param name="forBoth">Удалить и у собеседника.</param>
        public Task DeleteChatAsync(PeerId chat, bool forBoth, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().DeleteChatAsync(chat, forBoth, cancellation);
        }

        /// <summary>Закрепляет чат вверху списка, в котором он стоит: основного или архива.</summary>
        public Task PinAsync(PeerId chat, bool isPinned, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().PinAsync(chat, isPinned, cancellation);
        }

        public Task ArchiveAsync(PeerId chat, bool isArchived, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().ArchiveAsync(chat, isArchived, cancellation);
        }

        /// <summary>Помечает чат непрочитанным, хотя новых сообщений в нём нет, или убирает эту отметку.</summary>
        public Task MarkUnreadAsync(PeerId chat, bool isUnread, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().MarkUnreadAsync(chat, isUnread, cancellation);
        }

        /// <summary>Голосует в опросе. Новые результаты придут событиями.</summary>
        /// <param name="options">Выбранные ответы: <see cref="PollAnswer.Option"/>. Пусто — отозвать голос.</param>
        public Task VoteAsync(PeerId chat, int messageId, byte[][] options, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().VoteAsync(chat, messageId, options, cancellation);
        }

        /// <summary>Запрашивает свежие результаты опроса: сам сервер о чужих голосах сообщает не всегда.</summary>
        /// <param name="hash">Что уже известно: <see cref="Poll.Hash"/>.</param>
        public Task RefreshPollAsync(PeerId chat, int messageId, long hash, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().RefreshPollAsync(chat, messageId, hash, cancellation);
        }

        /// <summary>Нажимает кнопку под сообщением бота.</summary>
        /// <param name="data">Что записано в кнопке: <see cref="InlineButtonTypeCallback.Data"/>.</param>
        public Task<MessagesBotCallbackAnswer> PressAsync(PeerId chat, int messageId, byte[] data, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().PressAsync(chat, messageId, data, cancellation);
        }

        /// <summary>Запускает бота по ссылке с параметром: t.me/бот?start=параметр.</summary>
        public Task StartBotAsync(PeerId bot, string parameter)
        {
            return Current().StartBotAsync(bot, parameter);
        }

        /// <summary>Сообщает боту номер владельца аккаунта в ответ на его сообщение.</summary>
        public Task SendOwnContactAsync(PeerId chat, int replyTo)
        {
            return Current().SendOwnContactAsync(chat, replyTo);
        }

        /// <summary>Сообщает боту, где находится телефон, в ответ на его сообщение.</summary>
        public Task SendLocationAsync(PeerId chat, int replyTo, double latitude, double longitude)
        {
            return Current().SendLocationAsync(chat, replyTo, latitude, longitude);
        }

        /// <summary>Отключает или включает звук чата. Состояние — в <see cref="ChatItem.MuteUntil"/>.</summary>
        public Task SetMutedAsync(PeerId chat, bool isMuted, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().SetMutedAsync(chat, isMuted, cancellation);
        }

        /// <summary>Запоминает недописанное сообщение. Прочитать его можно в <see cref="ChatItem.Draft"/>.</summary>
        /// <param name="text">Пустая строка стирает черновик.</param>
        public void SaveDraft(PeerId chat, string text)
        {
            lock (_sync)
                _account?.SaveDraft(chat, text);
        }

        /// <summary>Сообщает собеседнику, что пользователь печатает. Повторять каждые пять секунд, пока это так.</summary>
        public void SendTyping(PeerId chat)
        {
            lock (_sync)
                if (_isConnected) // без связи это устареет раньше, чем дойдёт
                    _account?.SendTyping(chat);
        }

        /// <summary>
        /// Ставит в очередь сообщение с файлом. Содержимое сразу копируется, поэтому после возврата оригинал не нужен.
        /// О ходе загрузки сообщает <see cref="ClientEvents.OutgoingChanged"/>.
        /// </summary>
        /// <param name="isPhoto">
        /// Отправить как фото: сервер пережмёт его, принимает только JPEG и PNG до 10 МБ. Иначе файл дойдёт без изменений.
        /// </param>
        /// <param name="caption">Подпись, может быть пустой.</param>
        public async Task<OutgoingMessage> SendFileAsync(PeerId chat, Stream content, string name, string mimeType, bool isPhoto,
            string caption = "", int? replyTo = null, CancellationToken cancellation = default(CancellationToken))
        {
            var message = await Current().SendFileAsync(chat, content, name, mimeType, isPhoto, null, null, caption, replyTo, cancellation).ConfigureAwait(false);
            Flush();
            return message;
        }

        /// <summary>Отправляет голосовое сообщение.</summary>
        /// <param name="content">Запись в формате Ogg Opus.</param>
        public async Task<OutgoingMessage> SendVoiceAsync(PeerId chat, Stream content, VoiceInfo voice, int? replyTo = null,
            CancellationToken cancellation = default(CancellationToken))
        {
            var message = await Current().SendFileAsync(chat, content, "voice.ogg", "audio/ogg", false, voice, null, "", replyTo, cancellation).ConfigureAwait(false);
            Flush();
            return message;
        }

        /// <summary>Отправляет видеосообщение-кружок.</summary>
        /// <param name="content">Квадратное видео MP4 не длиннее минуты.</param>
        public async Task<OutgoingMessage> SendRoundAsync(PeerId chat, Stream content, RoundInfo round, int? replyTo = null, CancellationToken cancellation = default(CancellationToken))
        {
            var message = await Current().SendFileAsync(chat, content, "video.mp4", "video/mp4", false, null, round, "", replyTo, cancellation).ConfigureAwait(false);
            Flush();
            return message;
        }

        /// <summary>Отправляет несколько фото одним сообщением.</summary>
        /// <param name="photos">Открывают фото; вызываются по очереди.</param>
        public async Task<IReadOnlyList<OutgoingMessage>> SendPhotosAsync(PeerId chat, IReadOnlyList<Func<Task<Stream>>> photos, string caption = "", int? replyTo = null,
            CancellationToken cancellation = default(CancellationToken))
        {
            var messages = await Current().SendPhotosAsync(chat, photos, caption, replyTo, cancellation).ConfigureAwait(false);
            Flush();
            return messages;
        }

        /// <summary>Сообщения чата, которые ещё не доставлены, по порядку.</summary>
        public IReadOnlyList<OutgoingMessage> GetOutgoing(PeerId chat)
        {
            return Read(account => account.Outgoing.Of(chat)) ?? new List<OutgoingMessage>();
        }

        /// <summary>Повторяет отправку после ошибки.</summary>
        public void Resend(OutgoingMessage message)
        {
            Change(account => account.Resend(message));
        }

        /// <summary>Убирает сообщение из очереди.</summary>
        public void Cancel(OutgoingMessage message)
        {
            Change(account => account.Cancel(message));
        }

        #endregion

        #region Файлы

        /// <summary>
        /// Скачивает файл, если его ещё нет, и открывает для чтения. Прерванная загрузка потом продолжится с того же места.
        /// </summary>
        /// <param name="file">Что скачать: методы <see cref="RemoteFile"/> находят файлы в сообщениях и профилях.</param>
        /// <param name="progress">Получает число скачанных байт из фонового потока.</param>
        public Task<Stream> OpenFileAsync(RemoteFile file, IProgress<long> progress = null, CancellationToken cancellation = default(CancellationToken))
        {
            return Current().Files.OpenAsync(file, progress, cancellation);
        }

        /// <summary>Файл уже скачан и откроется без сети.</summary>
        public bool IsFileLoaded(RemoteFile file)
        {
            return Read(account => account.Files.IsLoaded(file));
        }

        /// <summary>Сколько байт занимают скачанные файлы.</summary>
        public long FilesSize
        {
            get { return Read(account => account.Files.Size); }
        }

        /// <summary>Удаляет скачанные файлы.</summary>
        public Task ClearFilesAsync()
        {
            return Current().Files.ClearAsync();
        }

        #endregion

        /// <summary>Вызывает метод API напрямую: для того, что клиент сам не умеет. Ответ в кэш не попадает.</summary>
        public Task<T> CallAsync<T>(TLMethod<T> method, CancellationToken cancellation = default(CancellationToken))
        {
            ApiConnection api;
            lock (_sync)
            {
                Current();
                api = _api;
            }
            return api.CallAsync(method, cancellation);
        }

        /// <summary>Выходит из аккаунта и стирает его данные с телефона. Без связи ждёт её.</summary>
        public async Task LogOutAsync(CancellationToken cancellation = default(CancellationToken))
        {
            byte[] token = null;
            try
            {
                token = (await CallAsync(new AuthLogOut(), cancellation).ConfigureAwait(false)).FutureAuthToken;
            }
            catch (RpcException e) when (e.Code == 401)
            {
                // Вход уже отменён с другого устройства.
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && !IsLoggedIn)
            {
                // Сервер отказал запросу, который ещё шёл, и клиент уже вышел, не дождавшись этого ответа.
            }
            EndAccount(null, token);
            await FlushAsync().ConfigureAwait(false);
            await _files.CleanAsync().ConfigureAwait(false);
        }

        /// <summary>Записывает изменения на диск. Нужно вызвать, когда система приостанавливает приложение.</summary>
        public async Task FlushAsync()
        {
            await _secrets.FlushAsync().ConfigureAwait(false);
            await _database.FlushAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Соединяется заранее, не дожидаясь первого запроса: создание ключа на телефоне занимает заметное время.
        /// Нужно только до входа, потом клиент соединяется сам.
        /// </summary>
        public async void Connect()
        {
            MtpClient connection;
            lock (_sync)
                connection = _connection;
            try
            {
                connection.UpdateAddresses(await connection.CallAsync(new HelpGetConfig()).ConfigureAwait(false));
            }
            catch (Exception e)
            {
                if (!(e is ObjectDisposedException))
                    Events.RaiseFailed(e);
            }
        }

        /// <summary>
        /// Приложение уходит в фон: закрывает соединения и записывает изменения. Продолжает работу <see cref="Resume"/>.
        /// </summary>
        public Task SuspendAsync()
        {
            lock (_sync)
            {
                _isSuspended = true;
                _connection.Pause();
            }
            return FlushAsync();
        }

        /// <summary>Приложение вернулось из фона или телефон сменил сеть: соединяется сразу и догружает пропущенное.</summary>
        public void Resume()
        {
            lock (_sync)
            {
                if (_isClosed)
                    return;
                _isSuspended = false;
                _connection.Reconnect();
                _account?.OnUpdatesLost();
            }
        }

        /// <summary>Закрывает соединения и записывает всё на диск. После этого объектом пользоваться нельзя.</summary>
        public Task CloseAsync()
        {
            MtpClient connection;
            lock (_sync)
            {
                _isClosed = true;
                _api?.Close();
                connection = _connection;
            }
            connection.Dispose();
            return FlushAsync();
        }

        #region Соединение и аккаунт

        private void ApplyProxy(Proxy proxy)
        {
            lock (_sync)
            {
                if (_isClosed || Equals(_connection.Proxy, proxy))
                    return;
                _connection.Proxy = proxy;
                _account?.OnUpdatesLost();
            }
        }

        private Task<TimeSpan> CheckProxyAsync(Proxy proxy, CancellationToken cancellation)
        {
            MtpClient connection;
            lock (_sync)
                connection = _connection;
            return connection.CheckProxyAsync(proxy, cancellation);
        }

        private void OpenConnection()
        {
            var connection = new MtpClient(_options.Connection);
            var login = new LoginFlow(connection, _options.Connection.ApiId, _options.ApiHash, _options.Connection.Crypto, _secrets, LogIn, _options.Timings);
            connection.Updates += updates => OnUpdates(connection, login, updates);
            connection.UpdatesLost += () => WithAccount(connection, account => account.OnUpdatesLost());
            connection.ConnectionChanged += isConnected => OnConnection(connection, isConnected);
            connection.Disconnected += Events.RaiseFailed;
            connection.AuthKeyLost += dc =>
            {
                if (dc == connection.MainDc)
                    EndAccount("AUTH_KEY_LOST", null);
            };
            _connection = connection;
            _login = login;
            _isConnected = false;
            if (_isSuspended)
                connection.Pause();
        }

        private void StartAccount(UserBase self)
        {
            var owner = new TLWriter();
            owner.WriteInt64(_secrets.SelfId);
            // Кэш мог остаться от другого аккаунта, если прошлый выход прервался.
            if (self != null || _database.Get(OwnerKey)?.SequenceEqual(owner.ToArray()) != true)
                _database.Clear();
            _database.Put(OwnerKey, owner.ToArray());

            _api = new ApiConnection(_connection, Events, _options.Timings);
            _api.LoginLost += reason => EndAccount(reason, null);
            _account = new Account(_sync, _database, _secrets.SelfId, _connection, _api, _files, _options, Events);
            if (self != null)
                _account.MergeSelf(self);
            _account.Start();
        }

        private void LogIn(AuthAuthorization authorization)
        {
            lock (_sync)
            {
                if (_account != null || _isClosed)
                    throw new InvalidOperationException("Вход уже выполнен или клиент закрыт");
                _secrets.LogIn(((User)authorization.User).Id, authorization.FutureAuthToken);
                StartAccount(authorization.User);
            }
        }

        private void EndAccount(string reason, byte[] futureToken)
        {
            MtpClient connection;
            lock (_sync)
            {
                if (_account == null || _isClosed)
                    return;
                _account = null;
                _files.IsKnown = null;
                _api.Close();
                _api = null;
                connection = _connection;
                _database.Clear();
                _secrets.LogOut(futureToken);
                OpenConnection();
                Events.RaiseLoggedOut(reason);
            }
            connection.Dispose();
            var ignored = _files.CleanAsync();
        }

        private void OnConnection(MtpClient connection, bool isConnected)
        {
            lock (_sync)
            {
                if (connection != _connection)
                    return;
                _isConnected = isConnected;
                Events.RaiseConnection(isConnected);
            }
        }

        private void OnUpdates(MtpClient connection, LoginFlow login, UpdatesBase updates)
        {
            var contained = (updates as UpdateShort)?.Update is UpdateLoginToken
                || (updates as Updates)?.UpdatesValue.Any(u => u is UpdateLoginToken) == true;
            if (contained)
                login.OnTokenAccepted();
            else
                WithAccount(connection, account => account.Process(updates));
        }

        // Обработчик работает внутри соединения: исключение из него оборвало бы связь.
        private void WithAccount(MtpClient connection, Action<Account> action)
        {
            try
            {
                lock (_sync)
                    if (_account != null && _connection == connection)
                        action(_account);
            }
            catch (Exception e)
            {
                Events.RaiseFailed(e);
            }
        }

        private T Read<T>(Func<Account, T> read)
        {
            lock (_sync)
                return _account == null ? default(T) : read(_account);
        }

        private void Change(Action<Account> change)
        {
            lock (_sync)
                change(Current());
        }

        private Account Current()
        {
            lock (_sync)
            {
                if (_account == null)
                    throw new InvalidOperationException("Сначала нужно войти в аккаунт");
                return _account;
            }
        }

        private async void Flush()
        {
            try
            {
                await FlushAsync().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Events.RaiseFailed(e);
            }
        }

        #endregion
    }
}
