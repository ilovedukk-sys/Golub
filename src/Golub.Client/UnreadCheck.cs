using System;
using System.Collections.Generic;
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
    /// Короткая проверка, есть ли что-то новое, без кэша и подписки на обновления. Она для фоновой задачи: там есть
    /// 16 МБ памяти и две секунды процессора. Данные приложения только читает.
    /// </summary>
    public static class UnreadCheck
    {
        // Больше не нужно: на плитку попадает новейшее, а счётчик после 99 система всё равно не показывает.
        private const int MaxChats = 30;

        /// <param name="secrets">Хранилище ключей приложения.</param>
        /// <returns>null, если вход не выполнен или уже не действует.</returns>
        public static async Task<Unread> RunAsync(ClientOptions options, IStorage secrets, CancellationToken cancellation)
        {
            var saved = await SecretStore.OpenAsync(secrets).ConfigureAwait(false);
            if (saved.SelfId == 0)
                return null;
            options.Store = new Keys(saved);
            options.Proxy = saved.ActiveProxy;
            using (var client = new MtpClient(options))
            {
                try
                {
                    var settings = NotifyDefaults.LoadAsync(method => CallAsync(client, method, cancellation));
                    var chats = CallAsync(client, new MessagesGetDialogs { FolderId = 0, OffsetPeer = new InputPeerEmpty(), Limit = MaxChats }, cancellation);
                    await Task.WhenAll(settings, chats).ConfigureAwait(false);
                    return Read(chats.Result, settings.Result, saved.SelfId, client.ServerTime);
                }
                catch (AuthKeyLostException)
                {
                    return null;
                }
                catch (RpcException e) when (e.Code == 401)
                {
                    return null;
                }
            }
        }

        // Обновления сервер отдаёт последнему, кто на них подписан. Без этой обёртки приложение могло бы их недополучить.
        private static Task<T> CallAsync<T>(MtpClient client, TLMethod<T> method, CancellationToken cancellation)
        {
            return client.CallAsync(new InvokeWithoutUpdates<T> { Query = method }, cancellation);
        }

        private static Unread Read(MessagesDialogsBase answer, PeerNotifySettings[] settings, long selfId, DateTime serverTime)
        {
            var all = answer as MessagesDialogs;
            var slice = answer as MessagesDialogsSlice;
            var names = new Names(selfId, all?.Users ?? slice?.Users ?? new UserBase[0], all?.Chats ?? slice?.Chats ?? new ChatBase[0]);
            var messages = (all?.Messages ?? slice?.Messages ?? new MessageBase[0]).ToLookup(message => PeerId.Of(message));
            var defaults = new NotifyDefaults();
            for (var i = 0; i < settings.Length; i++)
                defaults.Set(NotifyDefaults.Scopes[i], settings[i]);

            var chats = new List<ChatItem>();
            foreach (var dialog in (all?.Dialogs ?? slice?.Dialogs ?? new DialogBase[0]).OfType<Dialog>())
            {
                var id = PeerId.From(dialog.Peer);
                var last = messages[id].FirstOrDefault(message => message.Id() == dialog.TopMessage);
                chats.Add(new ChatItem(id, names.GetTitle(id), dialog, last, last?.Date() ?? 0, defaults.For(id, names.Group(id)), dialog.Pinned));
            }
            return new Unread(chats, names, serverTime);
        }

        /// <summary>Ключи приложения. Изменения остаются в памяти: файл в это время может писать само приложение.</summary>
        private sealed class Keys : IDcStateStore
        {
            private readonly SecretStore _saved;
            private readonly Dictionary<int, DcState> _changed = new Dictionary<int, DcState>();

            public Keys(SecretStore saved)
            {
                _saved = saved;
                MainDc = saved.MainDc;
            }

            public int MainDc { get; set; }

            public DcState Load(int dcId)
            {
                DcState state;
                lock (_changed)
                    return _changed.TryGetValue(dcId, out state) ? state : _saved.Load(dcId);
            }

            public void Save(DcState state)
            {
                lock (_changed)
                    _changed[state.DcId] = state;
            }
        }

        private sealed class Names : IPeerNames
        {
            private readonly Dictionary<long, User> _users = new Dictionary<long, User>();
            private readonly Dictionary<PeerId, ChatBase> _groups = new Dictionary<PeerId, ChatBase>();

            public Names(long selfId, UserBase[] users, ChatBase[] groups)
            {
                SelfId = selfId;
                foreach (var user in users.OfType<User>())
                    _users[user.Id] = user;
                foreach (var group in groups)
                    _groups[Peers.IdOf(group)] = group;
            }

            public long SelfId { get; }

            public ChatBase Group(PeerId id)
            {
                ChatBase group;
                _groups.TryGetValue(id, out group);
                return group;
            }

            public string GetTitle(PeerId id)
            {
                User user;
                return !id.IsUser ? Peers.TitleOf(Group(id)) : _users.TryGetValue(id.Id, out user) ? Peers.TitleOf(user) : null;
            }
        }
    }
}
