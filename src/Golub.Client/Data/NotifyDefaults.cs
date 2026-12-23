using System;
using System.Linq;
using System.Threading.Tasks;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Client
{
    /// <summary>
    /// Общие настройки уведомлений: для людей, для групп и для каналов. Действуют на чаты, у которых нет своих:
    /// многие отключают звук сразу всем каналам.
    /// </summary>
    internal sealed class NotifyDefaults
    {
        private readonly PeerNotifySettings[] _settings = new PeerNotifySettings[3];

        /// <summary>К кому относятся настройки. В этом же порядке их возвращает <see cref="LoadAsync"/>.</summary>
        public static readonly NotifyPeerBase[] Scopes = { new NotifyUsers(), new NotifyChats(), new NotifyBroadcasts() };

        /// <summary>То же, но для запросов к серверу.</summary>
        public static readonly InputNotifyPeerBase[] Inputs = { new InputNotifyUsers(), new InputNotifyChats(), new InputNotifyBroadcasts() };

        /// <summary>null — сервер ещё не ответил.</summary>
        public PeerNotifySettings this[int scope]
        {
            get { return _settings[scope]; }
        }

        public PeerNotifySettings For(PeerId chat, ChatBase group)
        {
            return _settings[chat.IsUser ? 0 : (group as Channel)?.Broadcast == true ? 2 : 1];
        }

        /// <returns>false, если настройка та же.</returns>
        public bool Set(NotifyPeerBase scope, PeerNotifySettings settings)
        {
            var index = IndexOf(scope);
            if (_settings[index]?.ToBytes().SequenceEqual(settings.ToBytes()) == true)
                return false;
            _settings[index] = settings;
            return true;
        }

        public static int IndexOf(NotifyPeerBase scope)
        {
            return Array.FindIndex(Scopes, s => s.Constructor == scope.Constructor);
        }

        public static Task<PeerNotifySettings[]> LoadAsync(Func<TLMethod<PeerNotifySettings>, Task<PeerNotifySettings>> call)
        {
            return Task.WhenAll(Inputs.Select(scope => call(new AccountGetNotifySettings { Peer = scope })));
        }
    }
}
