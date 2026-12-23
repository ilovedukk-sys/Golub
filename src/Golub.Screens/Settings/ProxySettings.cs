using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Golub.Client;
using Golub.MTProto;

namespace Golub.Screens
{
    /// <summary>Прокси. Открывается и до входа: без прокси до Telegram иногда не достучаться.</summary>
    public sealed class ProxySettings : SettingsSection
    {
        private readonly Dictionary<Proxy, string> _checks = new Dictionary<Proxy, string>();

        public ProxySettings(TelegramClient client, ISettingsHost host) : base(client, host, Texts.ProxyTitle)
        {
        }

        /// <summary>Предлагает прокси из ссылки в переписке.</summary>
        public static async Task OfferAsync(TelegramClient client, ISettingsHost host, Proxy proxy)
        {
            if (await host.ConfirmAsync(Texts.ProxyQuestion, NameOf(proxy.Kind) + "\n" + proxy + "\n\n" + Texts.ProxyOwnerNote, Texts.ProxyUse))
                client.Proxies.Use(proxy);
        }

        protected override bool NeedsLogin
        {
            get { return false; }
        }

        protected override Task LoadAsync()
        {
            return Task.WhenAll(Client.Proxies.All.Select(CheckAsync));
        }

        protected override void Fill()
        {
            var active = Client.Proxies.Active;
            if (Client.Proxies.All.Count > 0)
                Toggle(Texts.ProxySwitch, null, active != null, isOn =>
                {
                    Client.Proxies.Turn(isOn);
                    return Task.FromResult(true);
                });
            Link(Texts.ProxyAdd, null, AddAsync);
            if (Client.Proxies.All.Count > 0)
                Header(Texts.ProxySaved);
            foreach (var proxy in Client.Proxies.All)
            {
                string check;
                _checks.TryGetValue(proxy, out check);
                var state = proxy.Equals(active) ? Texts.ProxyInUse : null;
                Link(proxy.ToString(), string.Join(" · ", new[] { NameOf(proxy.Kind), state, check }.Where(part => part != null)), () => EditAsync(proxy));
            }
            Note(Texts.ProxyNote);
        }

        private static string NameOf(ProxyKind kind)
        {
            return kind == ProxyKind.MtProto ? "MTProto" : "SOCKS5";
        }

        private async Task CheckAsync(Proxy proxy)
        {
            _checks[proxy] = Texts.ProxyChecking;
            Refresh();
            string result;
            try
            {
                result = Texts.ProxyWorks((int)(await Client.Proxies.CheckAsync(proxy, Closed)).TotalMilliseconds);
            }
            catch (Exception e)
            {
                result = Texts.ExplainProxy(e);
            }
            _checks[proxy] = result;
            if (!Closed.IsCancellationRequested)
                Refresh();
        }

        private async Task EditAsync(Proxy proxy)
        {
            switch (await Host.ChooseAsync(proxy.ToString(), new[] { Texts.ProxyUse, Texts.ProxyLink, Texts.DeleteAction }, -1))
            {
                case 0:
                    Client.Proxies.Use(proxy);
                    break;
                case 1:
                    // Буфера обмена приложениям на Windows Phone не дают, но скопировать текст из поля можно.
                    await Host.AskTextAsync(new TextQuestion { Title = Texts.ProxyLink, Value = proxy.ToLink(), Note = Texts.ProxyLinkNote, IsAddress = true });
                    break;
                case 2:
                    Client.Proxies.Remove(proxy);
                    break;
            }
        }

        private async Task AddAsync()
        {
            var proxy = await AskAsync();
            if (proxy == null)
                return;
            Client.Proxies.Use(proxy);
            Refresh();
            await CheckAsync(proxy);
        }

        /// <returns>null — пользователь передумал.</returns>
        private async Task<Proxy> AskAsync()
        {
            var note = Texts.ProxyAddressNote;
            var address = "";
            string host;
            int port;
            while (true)
            {
                address = await Host.AskTextAsync(new TextQuestion { Title = Texts.ProxyAdd, Value = address, Note = note, IsAddress = true });
                if (address == null)
                    return null;
                var ready = Proxy.Parse(address);
                if (ready != null)
                    return ready;
                if (TrySplit(address.Trim(), out host, out port))
                    break;
                note = Texts.ProxyAddressWrong;
            }

            var kind = await Host.ChooseAsync(Texts.ProxyKindTitle, new[] { NameOf(ProxyKind.MtProto), NameOf(ProxyKind.Socks5) }, -1);
            if (kind < 0)
                return null;
            if (kind == 1)
            {
                var user = await Host.AskTextAsync(new TextQuestion { Title = Texts.ProxyUser, Note = Texts.ProxyUserNote, IsAddress = true, MaxLength = 100 });
                if (string.IsNullOrEmpty(user))
                    return user == null ? null : Proxy.Socks5(host, port);
                var password = await Host.AskTextAsync(new TextQuestion { Title = Texts.ProxyPassword, IsPassword = true });
                return password == null ? null : Proxy.Socks5(host, port, user, password);
            }

            var secret = "";
            note = Texts.ProxySecretNote;
            while (true)
            {
                secret = await Host.AskTextAsync(new TextQuestion { Title = Texts.ProxySecret, Value = secret, Note = note, IsAddress = true });
                if (secret == null)
                    return null;
                try
                {
                    return Proxy.MtProto(host, port, secret);
                }
                catch (FormatException)
                {
                    note = Texts.ProxySecretWrong;
                }
            }
        }

        private static bool TrySplit(string address, out string host, out int port)
        {
            var colon = address.LastIndexOf(':');
            host = colon < 0 ? address : address.Substring(0, colon).Trim('[', ']');
            return int.TryParse(address.Substring(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out port)
                && port > 0 && port <= 65535 && colon > 0 && Uri.CheckHostName(host) != UriHostNameType.Unknown;
        }
    }
}
