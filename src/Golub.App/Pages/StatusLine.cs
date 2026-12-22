using System;
using System.ComponentModel;
using Golub.Client;
using Golub.Screens;
using Windows.UI.ViewManagement;

namespace Golub.App
{
    /// <summary>Показывает в строке состояния телефона, что связи нет или идёт обновление.</summary>
    internal sealed class StatusLine : IDisposable
    {
        private readonly ConnectionStatus _status;

        public StatusLine(TelegramClient client)
        {
            _status = new ConnectionStatus(client);
            _status.PropertyChanged += OnChanged;
            Refresh();
        }

        public void Dispose()
        {
            _status.Dispose();
        }

        private void OnChanged(object sender, PropertyChangedEventArgs e)
        {
            Refresh();
        }

        private async void Refresh()
        {
            var indicator = StatusBar.GetForCurrentView().ProgressIndicator;
            if (_status.Text == null)
            {
                await indicator.HideAsync();
                return;
            }
            indicator.Text = _status.Text;
            await indicator.ShowAsync();
        }
    }
}
