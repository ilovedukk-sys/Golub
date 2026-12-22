using System;
using System.Threading.Tasks;
using Golub.Client;

namespace Golub.Screens
{
    /// <summary>Настройки: свой аккаунт, место на диске, выход.</summary>
    public sealed class SettingsScreen : Screen
    {
        private readonly TelegramClient _client;
        private string _files;
        private string _error;
        private bool _isBusy;

        public SettingsScreen(TelegramClient client)
        {
            _client = client;
            var self = client.Self;
            Name = (self.FirstName + " " + self.LastName).Trim();
            Phone = "+" + (self.Phone ?? "").TrimStart('+');
            Username = string.IsNullOrEmpty(self.Username) ? null : "@" + self.Username;
            Photo = RemoteFile.PhotoOf(self, false);
            _client.Events.LoggedOut += OnLoggedOut;
            Refresh();
        }

        /// <summary>Входа больше нет: нужно показать экран входа.</summary>
        public event Action LoggedOut;

        public string Name { get; }
        public string Phone { get; }
        public string Username { get; }
        public RemoteFile Photo { get; }

        /// <summary>Сколько занимают скачанные файлы.</summary>
        public string FilesSize
        {
            get { return _files; }
            private set { Set(ref _files, value); }
        }

        public string Error
        {
            get { return _error; }
            private set { Set(ref _error, value); }
        }

        public bool IsBusy
        {
            get { return _isBusy; }
            private set { Set(ref _isBusy, value); }
        }

        public Task ClearFilesAsync()
        {
            return RunAsync(async () =>
            {
                await _client.ClearFilesAsync();
                Refresh();
            });
        }

        /// <summary>Выходит из аккаунта. Без связи ждёт её.</summary>
        public Task LogOutAsync()
        {
            return RunAsync(() => _client.LogOutAsync());
        }

        protected override void OnClosed()
        {
            _client.Events.LoggedOut -= OnLoggedOut;
        }

        private void OnLoggedOut(string reason)
        {
            OnUi(() => LoggedOut?.Invoke());
        }

        private void Refresh()
        {
            FilesSize = Texts.FileSize(_client.FilesSize);
        }

        private async Task RunAsync(Func<Task> action)
        {
            IsBusy = true;
            Error = null;
            try
            {
                await action();
            }
            catch (Exception e)
            {
                Error = Texts.Explain(e);
            }
            finally
            {
                IsBusy = false;
            }
        }
    }
}
