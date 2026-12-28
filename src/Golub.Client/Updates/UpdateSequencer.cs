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
    /// Следит, чтобы каждое обновление было применено один раз и по порядку, и догружает пропущенные:
    /// https://core.telegram.org/api/updates. Последовательностей несколько: общая (личные чаты и обычные группы),
    /// по одной на каждый канал и супергруппу и seq для остального.
    ///
    /// Счётчики сохраняются вместе с самими изменениями, поэтому после сбоя клиент продолжает с того места,
    /// до которого данные действительно записаны. Открытые методы вызываются под общей блокировкой.
    /// </summary>
    internal sealed class UpdateSequencer
    {
        // Отстали сильнее — проще загрузить список чатов заново, чем разбирать всё пропущенное.
        private const int MaxCommonGap = 5000;

        // Рекомендация документации — от 10 до 100.
        private const int ChannelPage = 100;

        // Сразу после запуска сервер может назвать сотню каналов, где есть новое.
        private const int MaxParallelChannels = 4;

        private readonly object _sync;
        private readonly Database _database;
        private readonly Peers _peers;
        private readonly UpdateHandler _handler;
        private readonly ApiConnection _api;
        private readonly ClientEvents _events;
        private readonly ClientTimings _timings;
        private readonly SemaphoreSlim _channelSlots = new SemaphoreSlim(MaxParallelChannels);
        private readonly Box _common = new Box(0);
        private readonly Dictionary<long, Box> _channels = new Dictionary<long, Box>();
        private readonly List<SeqUpdates> _waitingSeq = new List<SeqUpdates>();
        private UpdatesState _state;
        private DateTime _lastUpdate = DateTime.UtcNow;

        public UpdateSequencer(object sync, Database database, Peers peers, UpdateHandler handler, ApiConnection api,
            ClientEvents events, ClientTimings timings)
        {
            _sync = sync;
            _database = database;
            _peers = peers;
            _handler = handler;
            _api = api;
            _events = events;
            _timings = timings;

            var stored = database.Get(StateKey);
            if (stored != null)
            {
                _state = UpdatesState.Read(new TLReader(stored));
                _common.Pts = _state.Pts;
            }
            foreach (var pair in database.All(Table.ChannelPts))
                _channels.Add(pair.Key.Id, new Box(pair.Key.Id) { Pts = new TLReader(pair.Value).ReadInt32() });
        }

        /// <summary>
        /// Отсчёт начат заново: что было раньше, из обновлений уже не узнать. Чаты нужно загрузить с сервера —
        /// именно после этого события, иначе сообщения, пришедшие между загрузкой и началом отсчёта, потеряются.
        /// </summary>
        public event Action Restarted;

        /// <summary>Догрузка общей последовательности или канала закончена.</summary>
        public event Action Filled;

        private static DbKey StateKey
        {
            get { return new DbKey(Table.Common, 0); }
        }

        /// <summary>Точка отсчёта есть: всё, что произойдёт дальше, клиент узнает из обновлений.</summary>
        public bool IsReady
        {
            get { return _state != null; }
        }

        /// <summary>Узнаёт ли клиент о новых сообщениях этого чата. Если нет, кэшировать его историю нельзя.</summary>
        public bool IsTracked(PeerId chat)
        {
            Box box;
            return chat.IsChannel ? _channels.TryGetValue(chat.Id, out box) && box.Pts != 0 : IsReady;
        }

        /// <summary>Идёт догрузка: в кэше чата может не хватать последних сообщений.</summary>
        public bool IsFilling(PeerId chat)
        {
            Box box;
            return chat.IsChannel ? _channels.TryGetValue(chat.Id, out box) && box.IsFilling : _common.IsFilling;
        }

        /// <summary>Загружается всё, что произошло, пока клиент был закрыт или без связи.</summary>
        public bool IsFillingCommon
        {
            get { return _common.IsFilling; }
        }

        /// <summary>
        /// Сравнивает снимок с сервера с применёнными обновлениями. Если снимок новее, следит, чтобы недостающие
        /// обновления пришли.
        /// </summary>
        /// <returns>true — снимок сделан ровно там, где находится клиент.</returns>
        public bool IsAt(PeerId chat, int pts)
        {
            var box = BoxOf(chat.IsChannel ? chat.Id : 0);
            if (box.Pts == 0 && box != _common)
                SetPts(box, pts); // канал впервые: отсюда и начинается отсчёт
            if (box.Pts < pts && !box.IsFilling)
            {
                box.SeenPts = pts;
                CheckGapLater(box);
            }
            return box.Pts == pts && !box.IsFilling;
        }

        /// <summary>Порядковый номер последних применённых обновлений без pts, например о закреплённых чатах.</summary>
        public int Seq
        {
            get { return _state?.Seq ?? 0; }
        }

        #region Входящие обновления

        /// <summary>Обрабатывает обновления, пришедшие сами или в ответ на запрос.</summary>
        public void Process(UpdatesBase updates)
        {
            _lastUpdate = DateTime.UtcNow;
            switch (updates.Constructor)
            {
                case UpdateShort.TLId:
                    Process(new[] { ((UpdateShort)updates).Update }, 0, 0, 0);
                    return;
                case Golub.TL.Api.Updates.TLId:
                    var plain = (Golub.TL.Api.Updates)updates;
                    _handler.MergePeers(plain.Users, plain.Chats);
                    Process(plain.UpdatesValue, plain.Seq, plain.Seq, plain.Date);
                    return;
                case UpdatesCombined.TLId:
                    var combined = (UpdatesCombined)updates;
                    _handler.MergePeers(combined.Users, combined.Chats);
                    Process(combined.Updates, combined.SeqStart, combined.Seq, combined.Date);
                    return;
                case UpdateShortMessage.TLId:
                    Sequence(ShortMessages.Expand((UpdateShortMessage)updates, _peers.SelfId));
                    return;
                case UpdateShortChatMessage.TLId:
                    Sequence(ShortMessages.Expand((UpdateShortChatMessage)updates));
                    return;
                default: // updatesTooLong: накопилось столько, что сервер не станет присылать это сам
                    FillCommon();
                    return;
            }
        }

        /// <summary>Применяет обновление с pts, когда подойдёт его очередь.</summary>
        /// <returns>false, если у обновления нет места в последовательности.</returns>
        public bool Sequence(UpdateBase update)
        {
            var encrypted = update as UpdateNewEncryptedMessage;
            if (encrypted != null)
            {
                SequenceQts(encrypted.Qts);
                return true;
            }
            var range = PtsRange.Of(update);
            if (range == null)
                return false;
            var box = BoxOf(range.Value.ChannelId);
            if (_handler.CanApply(update))
                Sequence(box, new Pending(range.Value, update));
            else if (box.Pts != 0 || box == _common)
                Fill(box); // не хватает сведений об авторе или чате; разница придёт вместе с ними
            return true;
        }

        /// <summary>
        /// Изменения, которые сделал наш собственный запрос: само изменение уже применено, но счётчик нужно продвинуть.
        /// </summary>
        public void Advance(PeerId chat, int pts, int count)
        {
            var channelId = chat.IsChannel ? chat.Id : 0;
            Sequence(BoxOf(channelId), new Pending(new PtsRange(channelId, pts, count), null));
        }

        private void Process(UpdateBase[] updates, int seqStart, int seq, int date)
        {
            // Номера отправленных сообщений нужны раньше самих сообщений.
            foreach (var update in updates.OfType<UpdateMessageID>())
                _handler.Apply(update);
            var rest = updates.Where(u => !(u is UpdateMessageID) && !Sequence(u)).ToList();
            if (seqStart == 0)
            {
                foreach (var update in rest)
                    ApplyUnordered(update);
                return;
            }
            _waitingSeq.Add(new SeqUpdates { Start = seqStart, End = seq, Date = date, Updates = rest });
            if (!_common.IsFilling)
                DrainSeq();
        }

        private void ApplyUnordered(UpdateBase update, bool isOutdated = false)
        {
            var tooLong = update as UpdateChannelTooLong;
            if (tooLong != null)
            {
                Box box;
                // Канал, которого нет в списке чатов, начнёт отслеживаться, когда загрузится его диалог.
                if (_channels.TryGetValue(tooLong.ChannelId, out box) && box.Pts != 0 && (tooLong.Pts == null || tooLong.Pts > box.Pts))
                    Fill(box);
                return;
            }
            if (update is UpdatePtsChanged)
            {
                Restart();
                return;
            }
            var read = update as UpdateReadChannelInbox;
            if (read != null)
            {
                isOutdated |= !IsTracked(PeerId.Channel(read.ChannelId)) || !IsAt(PeerId.Channel(read.ChannelId), read.Pts);
                _handler.ReadInbox(PeerId.Channel(read.ChannelId), read.MaxId, read.StillUnreadCount, isOutdated);
                return;
            }
            _handler.Apply(update, isOutdated);
        }

        private void Sequence(Box box, Pending update)
        {
            if (box.IsFilling)
            {
                box.Waiting.Add(update);
                return;
            }
            if (box.Pts == 0)
            {
                if (box == _common)
                    return; // отсчёт ещё не начат, состояние запрашивается
                // О канале узнали из самого обновления. Более ранние сообщения загрузятся вместе с историей.
                Apply(box, update);
                return;
            }
            box.Waiting.Add(update);
            Drain(box);
        }

        private void Drain(Box box)
        {
            while (true)
            {
                box.Waiting.RemoveAll(u => box.Pts + u.Range.Count > u.Range.Pts); // уже применены
                var next = box.Waiting.FindIndex(u => box.Pts + u.Range.Count == u.Range.Pts);
                if (next < 0)
                    break;
                var update = box.Waiting[next];
                box.Waiting.RemoveAt(next);
                Apply(box, update);
            }
            if (box.Waiting.Count > 0)
                CheckGapLater(box);
        }

        private void Apply(Box box, Pending update)
        {
            if (update.Update != null)
                _handler.Apply(update.Update);
            SetPts(box, update.Range.Pts);
        }

        private void DrainSeq()
        {
            while (_state != null)
            {
                _waitingSeq.RemoveAll(u => _state.Seq + 1 > u.Start);
                var next = _waitingSeq.FindIndex(u => _state.Seq + 1 == u.Start);
                if (next < 0)
                    break;
                var updates = _waitingSeq[next];
                _waitingSeq.RemoveAt(next);
                foreach (var update in updates.Updates)
                    ApplyUnordered(update);
                _state.Seq = updates.End;
                _state.Date = updates.Date;
                SaveState();
            }
            if (_waitingSeq.Count > 0)
                CheckGapLater(_common);
        }

        // Секретные чаты приложение не поддерживает, но счётчик их сообщений вести нужно: он часть общего состояния.
        private void SequenceQts(int qts)
        {
            if (_common.IsFilling || _state == null || qts <= _state.Qts)
                return;
            if (qts > _state.Qts + 1)
            {
                FillCommon();
                return;
            }
            _state.Qts = qts;
            SaveState();
        }

        private void CheckGapLater(Box box)
        {
            if (box.IsGapWatched)
                return;
            box.IsGapWatched = true;
            _api.Run(async () =>
            {
                await Task.Delay(_timings.Gap, _api.Closed).ConfigureAwait(false);
                lock (_sync)
                {
                    box.IsGapWatched = false;
                    if (!box.IsFilling && (box.Waiting.Count > 0 || box.Pts < box.SeenPts || box == _common && _waitingSeq.Count > 0))
                        Fill(box);
                }
            });
        }

        #endregion

        #region Догрузка общей последовательности

        /// <summary>Загружает всё, что произошло с момента последнего известного состояния.</summary>
        public void FillCommon()
        {
            Fill(_common);
        }

        /// <summary>Проверяет, не пора ли догрузить обновления на всякий случай.</summary>
        public void CheckIdle()
        {
            if (DateTime.UtcNow - _lastUpdate > _timings.Idle)
                FillCommon();
        }

        private void Fill(Box box)
        {
            if (box.IsFilling)
            {
                // Идущий сейчас запрос мог уйти раньше, чем появился новый пропуск.
                box.IsFillRepeated = true;
                return;
            }
            box.IsFilling = true;
            _api.Run(() => box == _common ? FillCommonAsync() : FillChannelAsync(box));
        }

        private async Task FillCommonAsync()
        {
            _events.RaiseSync(true);
            var delay = _timings.Retry;
            while (true)
            {
                try
                {
                    if (await FillCommonStepAsync().ConfigureAwait(false))
                        break;
                    delay = _timings.Retry;
                    continue;
                }
                catch (Exception e) when (!(e is OperationCanceledException))
                {
                    _events.RaiseFailed(e);
                    if ((e as RpcException)?.Code == 400) // сервер не принимает наше состояние, повторять его бессмысленно
                        lock (_sync)
                            ForgetState();
                }
                await Task.Delay(delay, _api.Closed).ConfigureAwait(false);
                delay = Longer(delay);
            }
            _events.RaiseSync(false);
        }

        // true — догружено всё.
        private async Task<bool> FillCommonStepAsync()
        {
            UpdatesGetDifference request = null;
            lock (_sync)
            {
                _common.IsFillRepeated = false;
                if (_state != null)
                    request = new UpdatesGetDifference { Pts = _state.Pts, Date = _state.Date, Qts = _state.Qts, PtsTotalLimit = MaxCommonGap };
            }
            if (request == null)
            {
                var state = await _api.CallAsync(new UpdatesGetState()).ConfigureAwait(false);
                lock (_sync)
                {
                    SetState(state);
                    Restarted?.Invoke();
                    return FinishCommon();
                }
            }
            var difference = await _api.CallAsync(request).ConfigureAwait(false);
            lock (_sync)
                return ApplyDifference(difference) && FinishCommon();
        }

        private bool ApplyDifference(UpdatesDifferenceBase difference)
        {
            _lastUpdate = DateTime.UtcNow;
            var tooLong = difference as UpdatesDifferenceTooLong;
            if (tooLong != null)
            {
                _state.Pts = tooLong.Pts;
                SetState(_state);
                Restarted?.Invoke();
                return false; // за время, пока сервер считал, могло накопиться ещё
            }
            var empty = difference as UpdatesDifferenceEmpty;
            if (empty != null)
            {
                _state.Date = empty.Date;
                _state.Seq = empty.Seq;
                SetState(_state);
                return true;
            }
            var slice = difference as UpdatesDifferenceSlice;
            if (slice != null)
            {
                _handler.MergePeers(slice.Users, slice.Chats);
                ApplyDifference(slice.NewMessages, slice.OtherUpdates);
                SetState(slice.IntermediateState);
                return false;
            }
            var full = (UpdatesDifference)difference;
            _handler.MergePeers(full.Users, full.Chats);
            ApplyDifference(full.NewMessages, full.OtherUpdates);
            SetState(full.State);
            return true;
        }

        private void ApplyDifference(MessageBase[] messages, UpdateBase[] updates)
        {
            foreach (var update in updates.OfType<UpdateMessageID>())
                _handler.Apply(update);
            foreach (var message in messages)
                _handler.Apply(new UpdateNewMessage { Message = message });
            foreach (var update in updates)
            {
                if (update is UpdateMessageID)
                    continue;
                var range = PtsRange.Of(update);
                if (range?.ChannelId == 0)
                    _handler.Apply(update, true); // место в общей последовательности уже учтено в новом состоянии
                else if (!Sequence(update))
                    ApplyUnordered(update, true);
            }
        }

        private bool FinishCommon()
        {
            if (_common.IsFillRepeated)
                return false;
            _common.IsFilling = false;
            Drain(_common);
            DrainSeq();
            Filled?.Invoke();
            return true;
        }

        private void ForgetState()
        {
            _state = null;
            _common.Pts = 0;
            _database.Remove(StateKey);
        }

        private void Restart()
        {
            ForgetState();
            FillCommon();
        }

        #endregion

        #region Каналы и супергруппы

        /// <summary>Перестаёт следить за каналом: аккаунт из него вышел.</summary>
        public void ForgetChannel(long channelId)
        {
            Box box;
            if (!_channels.TryGetValue(channelId, out box))
                return;
            _channels.Remove(channelId);
            box.Waiting.Clear();
            _database.Remove(new DbKey(Table.ChannelPts, channelId));
        }

        /// <summary>
        /// Пока канал открыт, сервер ждёт регулярных запросов: без них он присылает обновления большого канала не все.
        /// </summary>
        public async Task PollChannelAsync(long channelId, CancellationToken cancellation)
        {
            while (true)
            {
                var pause = 1;
                lock (_sync)
                {
                    Box box;
                    if (_channels.TryGetValue(channelId, out box) && box.Pts != 0)
                    {
                        Fill(box);
                        pause = box.Timeout ?? 1;
                    }
                }
                await Task.Delay(_timings.Seconds(pause), cancellation).ConfigureAwait(false);
            }
        }

        private async Task FillChannelAsync(Box box)
        {
            await _channelSlots.WaitAsync(_api.Closed).ConfigureAwait(false);
            try
            {
                var delay = _timings.Retry;
                while (true)
                {
                    try
                    {
                        if (await FillChannelStepAsync(box).ConfigureAwait(false))
                            return;
                        delay = _timings.Retry;
                        continue;
                    }
                    catch (RpcException e) when (e.Code >= 400 && e.Code < 420)
                    {
                        lock (_sync)
                            LoseChannel(box, e);
                        return;
                    }
                    catch (Exception e) when (!(e is OperationCanceledException))
                    {
                        _events.RaiseFailed(e);
                    }
                    await Task.Delay(delay, _api.Closed).ConfigureAwait(false);
                    delay = Longer(delay);
                }
            }
            finally
            {
                _channelSlots.Release();
            }
        }

        // true — догружено всё или следить больше не за чем.
        private async Task<bool> FillChannelStepAsync(Box box)
        {
            var request = new UpdatesGetChannelDifference { Filter = new ChannelMessagesFilterEmpty(), Limit = ChannelPage };
            lock (_sync)
            {
                box.IsFillRepeated = false;
                request.Channel = _peers.InputChannel(PeerId.Channel(box.ChannelId));
                request.Pts = box.Pts;
                if (request.Channel == null || !IsCurrent(box))
                {
                    box.IsFilling = false;
                    return true;
                }
            }
            var difference = await _api.CallAsync(request).ConfigureAwait(false);
            lock (_sync)
            {
                if (!IsCurrent(box))
                    return true;
                var isFinal = ApplyChannelDifference(box, difference);
                if (!IsCurrent(box))
                    return true; // из разницы стало известно, что аккаунт вышел из канала
                if (!isFinal || box.IsFillRepeated)
                    return false;
                box.IsFilling = false;
                Drain(box);
                Filled?.Invoke();
                return true;
            }
        }

        private bool ApplyChannelDifference(Box box, UpdatesChannelDifferenceBase difference)
        {
            var empty = difference as UpdatesChannelDifferenceEmpty;
            if (empty != null)
            {
                box.Timeout = empty.Timeout;
                SetPts(box, empty.Pts);
                return empty.Final;
            }
            var tooLong = difference as UpdatesChannelDifferenceTooLong;
            if (tooLong != null)
            {
                box.Timeout = tooLong.Timeout;
                _handler.MergePeers(tooLong.Users, tooLong.Chats);
                var dialog = (Dialog)tooLong.Dialog; // dialogFolder здесь не бывает
                SetPts(box, dialog.Pts ?? box.Pts);
                _handler.ReplaceChannel(dialog, tooLong.Messages);
                return tooLong.Final;
            }
            var full = (UpdatesChannelDifference)difference;
            box.Timeout = full.Timeout;
            _handler.MergePeers(full.Users, full.Chats);
            ApplyChannelDifference(full.NewMessages, full.OtherUpdates);
            SetPts(box, full.Pts);
            return full.Final;
        }

        private void ApplyChannelDifference(MessageBase[] messages, UpdateBase[] updates)
        {
            foreach (var update in updates.OfType<UpdateMessageID>())
                _handler.Apply(update);
            foreach (var message in messages)
                _handler.Apply(new UpdateNewMessage { Message = message });
            foreach (var update in updates)
                if (PtsRange.Of(update) != null)
                    _handler.Apply(update, true);
                else if (!(update is UpdateMessageID) && !(update is UpdateChannelTooLong))
                    ApplyUnordered(update, true);
        }

        private void LoseChannel(Box box, RpcException error)
        {
            if (!IsCurrent(box))
                return;
            ForgetChannel(box.ChannelId);
            var isGone = error.Type == "CHANNEL_PRIVATE" || error.Type == "CHANNEL_INVALID" || error.Type == "CHANNEL_PUBLIC_GROUP_NA";
            if (!isGone)
                _events.RaiseFailed(error);
            _handler.LoseChannel(PeerId.Channel(box.ChannelId), isGone);
        }

        // Пока шёл запрос, за каналом могли перестать следить.
        private bool IsCurrent(Box box)
        {
            Box current;
            return _channels.TryGetValue(box.ChannelId, out current) && current == box;
        }

        #endregion

        private TimeSpan Longer(TimeSpan delay)
        {
            return TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, _timings.MaxRetry.Ticks));
        }

        private Box BoxOf(long channelId)
        {
            if (channelId == 0)
                return _common;
            Box box;
            if (!_channels.TryGetValue(channelId, out box))
                _channels.Add(channelId, box = new Box(channelId));
            return box;
        }

        private void SetPts(Box box, int pts)
        {
            box.Pts = pts;
            if (box == _common)
            {
                _state.Pts = pts;
                SaveState();
                return;
            }
            var w = new TLWriter();
            w.WriteInt32(pts);
            _database.Put(new DbKey(Table.ChannelPts, box.ChannelId), w.ToArray());
        }

        private void SetState(UpdatesState state)
        {
            _state = state;
            _common.Pts = state.Pts;
            SaveState();
        }

        private void SaveState()
        {
            _database.Put(StateKey, _state);
        }

        private sealed class Box
        {
            public readonly long ChannelId;

            /// <summary>Обновления, до которых ещё не дошла очередь.</summary>
            public readonly List<Pending> Waiting = new List<Pending>();

            /// <summary>0 — ещё неизвестно.</summary>
            public int Pts;

            /// <summary>Сервер уже дошёл досюда: если обновления не придут, их нужно догрузить.</summary>
            public int SeenPts;

            public bool IsFilling;
            public bool IsFillRepeated;
            public bool IsGapWatched;

            /// <summary>Через сколько секунд сервер просит спросить снова, если канал открыт.</summary>
            public int? Timeout;

            public Box(long channelId)
            {
                ChannelId = channelId;
            }
        }

        private struct Pending
        {
            public readonly PtsRange Range;

            /// <summary>null — изменение уже применено, нужно только продвинуть счётчик.</summary>
            public readonly UpdateBase Update;

            public Pending(PtsRange range, UpdateBase update)
            {
                Range = range;
                Update = update;
            }
        }

        private sealed class SeqUpdates
        {
            public int Start, End, Date;
            public List<UpdateBase> Updates;
        }
    }
}
