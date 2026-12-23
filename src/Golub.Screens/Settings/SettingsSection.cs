using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.Client;

namespace Golub.Screens
{
    /// <summary>
    /// Раздел настроек. Раздел только перечисляет строки, а страница у всех разделов одна. После каждого действия
    /// строки перечисляются заново.
    /// </summary>
    public abstract class SettingsSection : Screen
    {
        private readonly CancellationTokenSource _closing = new CancellationTokenSource();
        private List<SettingItem> _filling;
        private string _error;
        private bool _isBusy;
        private int _running;
        private bool _isActing;

        protected SettingsSection(TelegramClient client, ISettingsHost host, string title)
        {
            Client = client;
            Host = host;
            Title = title;
            Items = new ObservableCollection<SettingItem>();
        }

        public string Title { get; }

        public ObservableCollection<SettingItem> Items { get; }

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

        protected TelegramClient Client { get; }
        protected ISettingsHost Host { get; }

        /// <summary>Раздел имеет смысл только в аккаунте.</summary>
        protected virtual bool NeedsLogin
        {
            get { return true; }
        }

        protected CancellationToken Closed
        {
            get { return _closing.Token; }
        }

        /// <summary>Страницу показали: сразу видно то, что известно, а остальное загружается.</summary>
        public Task OpenAsync()
        {
            Refresh();
            return RunAsync(LoadAsync);
        }

        /// <summary>На строку нажали.</summary>
        public async Task ActivateAsync(SettingItem item)
        {
            // Пока сервер не ответил на прошлое действие, следующее только запутало бы. А загрузка раздела не мешает:
            // без связи она ждёт сколько угодно, и настройки самого телефона должны работать.
            if (_isActing)
                return;
            _isActing = true;
            try
            {
                await RunAsync(item.RunAsync);
            }
            finally
            {
                _isActing = false;
            }
        }

        /// <summary>Запрашивает у сервера то, чего раздел ещё не знает.</summary>
        protected virtual Task LoadAsync()
        {
            return Task.FromResult(true);
        }

        /// <summary>Перечисляет строки методами Header, Note, Link и Toggle.</summary>
        protected abstract void Fill();

        protected override void OnClosed()
        {
            _closing.Cancel();
        }

        protected void Header(string title)
        {
            _filling.Add(new SettingItem(SettingKind.Header, title, null, false, null));
        }

        protected void Note(string text)
        {
            _filling.Add(new SettingItem(SettingKind.Note, text, null, false, null));
        }

        protected void Link(string title, string value, Func<Task> action)
        {
            _filling.Add(new SettingItem(SettingKind.Action, title, string.IsNullOrEmpty(value) ? null : value, false, action));
        }

        protected void Link(string title, string value, Action action)
        {
            Link(title, value, () =>
            {
                action();
                return Task.FromResult(true);
            });
        }

        /// <param name="change">Получает новое положение.</param>
        protected void Toggle(string title, string value, bool isOn, Func<bool, Task> change)
        {
            _filling.Add(new SettingItem(SettingKind.Toggle, title, value, isOn, () => change(!isOn)));
        }

        protected void Refresh()
        {
            _filling = new List<SettingItem>();
            Fill();
            // Если строки те же, меняются только значения: иначе список на глазах перерисовывался бы целиком.
            if (_filling.Count == Items.Count && _filling.Zip(Items, (fresh, old) => fresh.IsSameRow(old)).All(isSame => isSame))
            {
                for (var i = 0; i < Items.Count; i++)
                    Items[i].Update(_filling[i]);
                return;
            }
            Items.Clear();
            foreach (var item in _filling)
                Items.Add(item);
        }

        /// <summary>Спрашивает, какой из вариантов выбрать.</summary>
        /// <returns>null — передумал или выбрал то же.</returns>
        protected async Task<int?> ChooseAsync(string title, IReadOnlyList<string> options, int selected)
        {
            var chosen = await Host.ChooseAsync(title, options, selected);
            return chosen < 0 || chosen == selected ? (int?)null : chosen;
        }

        private async Task RunAsync(Func<Task> action)
        {
            _running++;
            IsBusy = true;
            Error = null;
            try
            {
                await action();
            }
            catch (OperationCanceledException)
            {
                // Экран закрыли или вышли из аккаунта.
            }
            catch (Exception e)
            {
                Error = Texts.Explain(e);
            }
            finally
            {
                IsBusy = --_running > 0;
            }
            if (!_closing.IsCancellationRequested && (Client.IsLoggedIn || !NeedsLogin))
                Refresh();
        }
    }
}
