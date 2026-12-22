using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.Client;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>Подробности о человеке, группе или канале.</summary>
    public sealed class ProfileScreen : Screen
    {
        private readonly TelegramClient _client;
        private readonly CancellationTokenSource _closing = new CancellationTokenSource();
        private string _members;
        private string _status;
        private string _about;
        private string _error;
        private bool _isMuted;

        public ProfileScreen(TelegramClient client, PeerId id)
        {
            _client = client;
            Id = id;
            Header = PeerRow.Of(client, id);
            Photo = PeerRow.PhotoOf(client, id, true);
            var user = id.IsUser ? client.GetUser(id.Id) : null;
            Phone = string.IsNullOrEmpty(user?.Phone) ? null : "+" + user.Phone.TrimStart('+');
            var channel = client.GetGroup(id) as Channel;
            var names = user?.Usernames ?? channel?.Usernames;
            var username = user?.Username ?? channel?.Username ?? names?.FirstOrDefault(name => name.Active)?.UsernameValue;
            Username = username == null ? null : "@" + username;
            client.Events.PeerChanged += OnChanged;
            client.Events.ChatChanged += OnChanged;
            Refresh();
            Load();
        }

        public PeerId Id { get; }
        public PeerRow Header { get; }

        /// <summary>Большое фото или null.</summary>
        public RemoteFile Photo { get; }

        /// <summary>null — номер скрыт.</summary>
        public string Phone { get; }

        /// <summary>С собакой впереди; null — его нет.</summary>
        public string Username { get; }

        public string Status
        {
            get { return _status; }
            private set { Set(ref _status, value); }
        }

        public string About
        {
            get { return _about; }
            private set { Set(ref _about, value); }
        }

        public bool IsMuted
        {
            get { return _isMuted; }
            private set { Set(ref _isMuted, value); }
        }

        public string Error
        {
            get { return _error; }
            private set { Set(ref _error, value); }
        }

        public async Task SetMutedAsync(bool isMuted)
        {
            if (isMuted == IsMuted)
                return;
            try
            {
                await _client.SetMutedAsync(Id, isMuted, _closing.Token);
                IsMuted = isMuted;
                Error = null;
            }
            catch (OperationCanceledException)
            {
                // Экран закрыли.
            }
            catch (Exception e)
            {
                Error = Texts.Explain(e);
            }
        }

        protected override void OnClosed()
        {
            _closing.Cancel();
            _client.Events.PeerChanged -= OnChanged;
            _client.Events.ChatChanged -= OnChanged;
        }

        private void OnChanged(PeerId id)
        {
            if (id == Id)
                OnUi(Refresh);
        }

        private void Refresh()
        {
            Header.Show(_client);
            Status = Texts.Status(_client, Id, DateTime.UtcNow) ?? _members;
            IsMuted = _client.GetChat(Id)?.MuteUntil > (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private async void Load()
        {
            try
            {
                var profile = await _client.GetProfileAsync(Id, _closing.Token);
                if (_closing.IsCancellationRequested)
                    return;
                About = string.IsNullOrEmpty(profile.About) ? null : profile.About;
                if (profile.MembersCount != null)
                    _members = Texts.Members(profile.MembersCount.Value, (_client.GetGroup(Id) as Channel)?.Broadcast == true);
                Refresh();
            }
            catch (OperationCanceledException)
            {
                // Экран закрыли.
            }
            catch (Exception e)
            {
                Error = Texts.Explain(e);
            }
        }
    }
}
