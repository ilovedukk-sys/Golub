using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Golub.MTProto;
using Golub.TL;

namespace Golub.Client
{
    /// <summary>
    /// Ключи дата-центров, признак входа и прокси. Файл маленький и каждый раз пишется целиком. Он даёт полный доступ
    /// к аккаунту, поэтому хранилище для него обязано шифровать (на телефоне — DataProtectionProvider).
    /// </summary>
    internal sealed class SecretStore : IDcStateStore
    {
        internal const string FileName = "keys";

        // Предел из документации: https://core.telegram.org/api/auth#future-auth-tokens
        private const int MaxFutureTokens = 20;
        private const int Version = 1;

        private readonly object _lock = new object();
        private readonly IStorage _storage;
        private readonly Dictionary<int, DcState> _states = new Dictionary<int, DcState>();
        private readonly List<byte[]> _futureTokens = new List<byte[]>();
        private Task _writing = Task.FromResult(true);
        private int _mainDc;
        private long _selfId;
        private Proxy[] _proxies = new Proxy[0];
        private Proxy _chosenProxy;
        private bool _isProxyOn;

        private SecretStore(IStorage storage)
        {
            _storage = storage;
        }

        /// <summary>Не удалось записать ключи: после перезапуска придётся войти заново.</summary>
        public event Action<Exception> WriteFailed;

        public int MainDc
        {
            get
            {
                lock (_lock)
                    return _mainDc;
            }
            set
            {
                lock (_lock)
                    _mainDc = value;
                Write();
            }
        }

        /// <summary>Чей это аккаунт; 0 — вход не выполнен.</summary>
        public long SelfId
        {
            get
            {
                lock (_lock)
                    return _selfId;
            }
        }

        /// <summary>С этими токенами повторный вход в тот же аккаунт проходит без кода.</summary>
        public byte[][] FutureTokens
        {
            get
            {
                lock (_lock)
                    return _futureTokens.ToArray();
            }
        }

        /// <summary>Прокси хранятся здесь, потому что в них бывает пароль. Выход из аккаунта их не стирает: без них может не получиться войти.</summary>
        public Proxy[] Proxies
        {
            get
            {
                lock (_lock)
                    return _proxies;
            }
        }

        /// <summary>null, если список пуст.</summary>
        public Proxy ChosenProxy
        {
            get
            {
                lock (_lock)
                    return _chosenProxy;
            }
        }

        /// <summary>Через что соединяться; null — напрямую.</summary>
        public Proxy ActiveProxy
        {
            get
            {
                lock (_lock)
                    return _isProxyOn ? _chosenProxy : null;
            }
        }

        public void SetProxies(Proxy[] all, Proxy chosen, bool isOn)
        {
            lock (_lock)
            {
                _proxies = all;
                _chosenProxy = chosen;
                _isProxyOn = isOn;
            }
            Write();
        }

        public static async Task<SecretStore> OpenAsync(IStorage storage)
        {
            var store = new SecretStore(storage);
            var file = await storage.ReadAsync(FileName).ConfigureAwait(false);
            try
            {
                if (file != null)
                    store.Load(new TLReader(file));
                return store;
            }
            catch (TLException)
            {
                // Повреждённый файл ключей — то же, что его отсутствие: нужен новый вход.
                return new SecretStore(storage);
            }
        }

        public DcState Load(int dcId)
        {
            lock (_lock)
            {
                DcState state;
                _states.TryGetValue(dcId, out state);
                return state;
            }
        }

        public void Save(DcState state)
        {
            lock (_lock)
                _states[state.DcId] = state;
            Write();
        }

        public void LogIn(long selfId, byte[] futureToken)
        {
            lock (_lock)
            {
                _selfId = selfId;
                AddFutureToken(futureToken);
            }
            Write();
        }

        /// <summary>Забывает аккаунт вместе с ключами. Остаётся только токен для входа без кода, если сервер его выдал.</summary>
        public void LogOut(byte[] futureToken)
        {
            lock (_lock)
            {
                _selfId = 0;
                _mainDc = 0;
                _states.Clear();
                AddFutureToken(futureToken);
            }
            Write();
        }

        public Task FlushAsync()
        {
            lock (_lock)
                return _writing;
        }

        private void AddFutureToken(byte[] token)
        {
            if (token == null)
                return;
            _futureTokens.Add(token);
            if (_futureTokens.Count > MaxFutureTokens)
                _futureTokens.RemoveAt(0);
        }

        private void Write()
        {
            lock (_lock)
                _writing = WriteAsync(_writing);
        }

        private async Task WriteAsync(Task previous)
        {
            await previous.ConfigureAwait(false);
            byte[] data;
            lock (_lock)
                data = Encode();
            try
            {
                await _storage.ReplaceAsync(FileName, data).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                WriteFailed?.Invoke(e);
            }
        }

        private byte[] Encode()
        {
            var w = new TLWriter();
            w.WriteInt32(Version);
            w.WriteInt32(_mainDc);
            w.WriteInt64(_selfId);
            w.WriteVector(_futureTokens.ToArray(), "tokens");
            w.WriteInt32(_states.Count);
            foreach (var state in _states.Values)
            {
                w.WriteInt32(state.DcId);
                w.WriteBytes(state.AuthKey ?? new byte[0], "key");
                w.WriteInt64(state.Salt);
                w.WriteInt32(state.TimeOffset);
            }
            w.WriteInt32(_isProxyOn ? 1 : 0);
            w.WriteInt32(Array.IndexOf(_proxies, _chosenProxy));
            w.WriteInt32(_proxies.Length);
            foreach (var proxy in _proxies)
                w.WriteString(proxy.ToLink(), "proxy");
            return w.ToArray();
        }

        private void Load(TLReader r)
        {
            if (r.ReadInt32() != Version)
                return;
            _mainDc = r.ReadInt32();
            _selfId = r.ReadInt64();
            _futureTokens.AddRange(r.ReadVector(TLReader.ReadBytes));
            for (var count = r.ReadInt32(); count > 0; count--)
            {
                var state = new DcState { DcId = r.ReadInt32(), AuthKey = r.ReadBytes(), Salt = r.ReadInt64(), TimeOffset = r.ReadInt32() };
                if (state.AuthKey.Length == 0)
                    state.AuthKey = null;
                _states.Add(state.DcId, state);
            }
            if (r.Remaining == 0)
                return; // файл записан версией, которая прокси ещё не умела
            var isOn = r.ReadInt32() != 0;
            var chosen = r.ReadInt32();
            var proxies = new Proxy[r.ReadInt32()];
            for (var i = 0; i < proxies.Length; i++)
                proxies[i] = Proxy.Parse(r.ReadString());
            _chosenProxy = chosen >= 0 && chosen < proxies.Length ? proxies[chosen] : null;
            _proxies = proxies.Where(proxy => proxy != null).ToArray();
            _isProxyOn = isOn && _chosenProxy != null;
        }
    }
}
