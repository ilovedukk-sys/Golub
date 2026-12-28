using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Golub.TL.Api;

namespace Golub.Client
{
    /// <summary>
    /// События клиента. Приходят по одному, в порядке изменений, из фонового потока: интерфейс сам переходит в свой.
    /// К моменту вызова изменение уже видно в <see cref="TelegramClient"/>.
    /// </summary>
    public sealed class ClientEvents
    {
        private readonly Queue<Action> _queue = new Queue<Action>();
        private bool _isRunning;

        /// <summary>true — связь с сервером есть.</summary>
        public event Action<bool> ConnectionChanged;

        /// <summary>true — догружаются пропущенные обновления, список чатов может быть устаревшим.</summary>
        public event Action<bool> SyncChanged;

        /// <summary>Строка чата изменилась: последнее сообщение, счётчик, закрепление. Чат мог появиться или исчезнуть.</summary>
        public event Action<PeerId> ChatChanged;

        /// <summary>Папки добавили, удалили, переставили или изменили их правила.</summary>
        public event Action FoldersChanged;

        /// <summary>Изменились имя, фото, права или состояние «в сети».</summary>
        public event Action<PeerId> PeerChanged;

        /// <summary>
        /// Новое сообщение. Изредка оно уже знакомо: страница истории с ним опередила обновление, или после сбоя сервер
        /// повторил последние обновления.
        /// </summary>
        public event Action<PeerId, MessageBase> MessageAdded;

        /// <summary>Сообщение изменилось. Его может и не быть в кэше: там хранятся только последние.</summary>
        public event Action<PeerId, MessageBase> MessageChanged;

        /// <summary>
        /// Звонят нам или сменилось состояние разговора. Состояние передаётся отдельно: пока событие шло, оно могло смениться снова.
        /// </summary>
        public event Action<TelegramCall, CallStage> CallChanged;

        /// <summary>Пришёл служебный пакет собеседника.</summary>
        public event Action<TelegramCall, byte[]> CallSignal;

        /// <summary>Сменились реакции на сообщение, которого в кэше уже нет.</summary>
        public event Action<PeerId, int, MessageReactions> ReactionsChanged;

        /// <summary>Новые результаты опроса. Один и тот же опрос бывает в нескольких сообщениях: его пересылают.</summary>
        public event Action<UpdateMessagePoll> PollChanged;

        /// <summary>
        /// Сообщения удалены. Пустой чат означает личный или обычную группу, но неизвестно, какие именно: номера
        /// сообщений у них общие, поэтому на экране их можно найти и так.
        /// </summary>
        public event Action<PeerId, int[]> MessagesDeleted;

        /// <summary>В чате были сообщения, о которых клиент не узнал. Открытую переписку нужно запросить заново.</summary>
        public event Action<PeerId> HistoryLost;

        /// <summary>Сообщение встало в очередь, не отправилось или отправляется снова.</summary>
        public event Action<OutgoingMessage> OutgoingChanged;

        /// <summary>Сообщение доставлено (второй аргумент) либо убрано из очереди (второй аргумент — null).</summary>
        public event Action<OutgoingMessage, MessageBase> OutgoingRemoved;

        /// <summary>Чат, собеседник и то, что он делает: печатает, записывает голосовое.</summary>
        public event Action<PeerId, PeerId, SendMessageActionBase> Typing;

        /// <summary>Сервер требует показать это сообщение пользователю.</summary>
        public event Action<UpdateServiceNotification> Notice;

        /// <summary>Обновления, которые ядро не обрабатывает само: стикеры, реакции на опросы, новые входы в аккаунт.</summary>
        public event Action<UpdateBase> Other;

        /// <summary>Вход больше не действует: причина — ошибка сервера, null — пользователь вышел сам.</summary>
        public event Action<string> LoggedOut;

        /// <summary>Ошибка в фоне, для журнала. Клиент продолжает работать.</summary>
        public event Action<Exception> Failed;

        internal void RaiseConnection(bool isConnected)
        {
            Add(() => ConnectionChanged?.Invoke(isConnected));
        }

        internal void RaiseSync(bool isSyncing)
        {
            Add(() => SyncChanged?.Invoke(isSyncing));
        }

        internal void RaiseChat(PeerId chat)
        {
            Add(() => ChatChanged?.Invoke(chat));
        }

        internal void RaiseFolders()
        {
            Add(() => FoldersChanged?.Invoke());
        }

        internal void RaisePeer(PeerId peer)
        {
            Add(() => PeerChanged?.Invoke(peer));
        }

        internal void RaiseAdded(PeerId chat, MessageBase message)
        {
            Add(() => MessageAdded?.Invoke(chat, message));
        }

        internal void RaiseChanged(PeerId chat, MessageBase message)
        {
            Add(() => MessageChanged?.Invoke(chat, message));
        }

        internal void RaiseCall(TelegramCall call, CallStage stage)
        {
            Add(() => CallChanged?.Invoke(call, stage));
        }

        internal void RaiseCallSignal(TelegramCall call, byte[] packet)
        {
            Add(() => CallSignal?.Invoke(call, packet));
        }

        internal void RaisePoll(UpdateMessagePoll update)
        {
            Add(() => PollChanged?.Invoke(update));
        }

        internal void RaiseReactions(PeerId chat, int id, MessageReactions reactions)
        {
            Add(() => ReactionsChanged?.Invoke(chat, id, reactions));
        }

        internal void RaiseDeleted(PeerId chat, int[] ids)
        {
            Add(() => MessagesDeleted?.Invoke(chat, ids));
        }

        internal void RaiseHistoryLost(PeerId chat)
        {
            Add(() => HistoryLost?.Invoke(chat));
        }

        internal void RaiseOutgoing(OutgoingMessage message)
        {
            Add(() => OutgoingChanged?.Invoke(message));
        }

        internal void RaiseOutgoingRemoved(OutgoingMessage message, MessageBase sent)
        {
            Add(() => OutgoingRemoved?.Invoke(message, sent));
        }

        internal void RaiseTyping(PeerId chat, PeerId who, SendMessageActionBase action)
        {
            Add(() => Typing?.Invoke(chat, who, action));
        }

        internal void RaiseNotice(UpdateServiceNotification notice)
        {
            Add(() => Notice?.Invoke(notice));
        }

        internal void RaiseOther(UpdateBase update)
        {
            Add(() => Other?.Invoke(update));
        }

        internal void RaiseLoggedOut(string reason)
        {
            Add(() => LoggedOut?.Invoke(reason));
        }

        internal void RaiseFailed(Exception error)
        {
            Add(() => Failed?.Invoke(error));
        }

        private void Add(Action raise)
        {
            lock (_queue)
            {
                _queue.Enqueue(raise);
                if (_isRunning)
                    return;
                _isRunning = true;
            }
            Task.Run(() => Run());
        }

        private void Run()
        {
            while (true)
            {
                Action raise;
                lock (_queue)
                {
                    if (_queue.Count == 0)
                    {
                        _isRunning = false;
                        return;
                    }
                    raise = _queue.Dequeue();
                }
                try
                {
                    raise();
                }
                catch (Exception e)
                {
                    // Ошибка одного подписчика не должна останавливать остальных.
                    Failed?.Invoke(e);
                }
            }
        }
    }
}
