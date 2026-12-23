using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.MTProto;

namespace Golub.Client
{
    /// <summary>Сохранённые прокси. Работает не больше одного; доступны они и до входа в аккаунт.</summary>
    public sealed class ProxyList
    {
        private readonly SecretStore _secrets;
        private readonly Action<Proxy> _apply;
        private readonly Func<Proxy, CancellationToken, Task<TimeSpan>> _check;

        internal ProxyList(SecretStore secrets, Action<Proxy> apply, Func<Proxy, CancellationToken, Task<TimeSpan>> check)
        {
            _secrets = secrets;
            _apply = apply;
            _check = check;
        }

        /// <summary>Соединение пошло другим путём.</summary>
        public event Action Changed;

        public IReadOnlyList<Proxy> All
        {
            get { return _secrets.Proxies; }
        }

        /// <summary>Через что идёт соединение; null — напрямую.</summary>
        public Proxy Active
        {
            get { return _secrets.ActiveProxy; }
        }

        /// <summary>Соединяется через этот прокси. Нового добавляет в начало списка.</summary>
        public void Use(Proxy proxy)
        {
            var all = _secrets.Proxies;
            Save(all.Contains(proxy) ? all : new[] { proxy }.Concat(all).ToArray(), proxy, true);
        }

        /// <summary>Включает прокси, выбранный последним, или соединяется напрямую.</summary>
        public void Turn(bool isOn)
        {
            var chosen = _secrets.ChosenProxy ?? _secrets.Proxies.FirstOrDefault();
            Save(_secrets.Proxies, chosen, isOn && chosen != null);
        }

        /// <summary>Если через этот прокси шло соединение, дальше оно пойдёт напрямую.</summary>
        public void Remove(Proxy proxy)
        {
            var chosen = _secrets.ChosenProxy;
            var isChosen = proxy.Equals(chosen);
            Save(_secrets.Proxies.Where(other => !other.Equals(proxy)).ToArray(), isChosen ? null : chosen, !isChosen && Active != null);
        }

        /// <returns>За сколько через этот прокси отвечает Telegram.</returns>
        /// <exception cref="Exception">Соединиться не вышло.</exception>
        public Task<TimeSpan> CheckAsync(Proxy proxy, CancellationToken cancellation = default(CancellationToken))
        {
            return _check(proxy, cancellation);
        }

        private void Save(Proxy[] all, Proxy chosen, bool isOn)
        {
            _secrets.SetProxies(all, chosen, isOn);
            _apply(Active);
            Changed?.Invoke();
        }
    }
}
