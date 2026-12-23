using Golub.Client;

namespace Golub.Screens
{
    /// <summary>Строка состояния: есть ли связь и не догружаются ли пропущенные сообщения.</summary>
    public sealed class ConnectionStatus : Screen
    {
        private readonly TelegramClient _client;
        private string _text;

        public ConnectionStatus(TelegramClient client)
        {
            _client = client;
            _client.Events.ConnectionChanged += OnChanged;
            _client.Events.SyncChanged += OnChanged;
            _client.Proxies.Changed += OnProxyChanged;
            Refresh();
        }

        /// <summary>null — всё в порядке, показывать нечего.</summary>
        public string Text
        {
            get { return _text; }
            private set { Set(ref _text, value); }
        }

        protected override void OnClosed()
        {
            _client.Events.ConnectionChanged -= OnChanged;
            _client.Events.SyncChanged -= OnChanged;
            _client.Proxies.Changed -= OnProxyChanged;
        }

        private void OnProxyChanged()
        {
            OnUi(Refresh);
        }

        private void OnChanged(bool ignored)
        {
            OnUi(Refresh);
        }

        private void Refresh()
        {
            Text = !_client.IsConnected ? _client.Proxies.Active != null ? Texts.ConnectingToProxy : Texts.Connecting
                : _client.IsLoggedIn && _client.IsSyncing ? Texts.Updating : null;
        }
    }
}
