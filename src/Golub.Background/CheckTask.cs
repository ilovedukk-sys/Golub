using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Golub.App;
using Golub.Client;
using Golub.Screens;
using Windows.ApplicationModel.Background;

namespace Golub.Background
{
    /// <summary>
    /// Раз в полчаса узнаёт, нет ли нового, и обновляет плитку. Система запускает задачу в отдельном процессе,
    /// где на телефонах с 512 МБ памяти ей достаётся только 16 МБ.
    /// </summary>
    public sealed class CheckTask : IBackgroundTask
    {
        // Дольше ждать незачем: при плохой связи получится в следующий раз.
        private const int Seconds = 25;

        public async void Run(IBackgroundTaskInstance taskInstance)
        {
            var deferral = taskInstance.GetDeferral();
            var watch = Stopwatch.StartNew();
            var isStopped = false;
            try
            {
                if (AppPresence.IsOnScreen)
                    return;
                CheckReport.Start();
                var stop = new CancellationTokenSource(Seconds * 1000);
                taskInstance.Canceled += (sender, reason) =>
                {
                    isStopped = true;
                    stop.Cancel();
                };
                await CheckAsync(stop.Token);
                CheckReport.Finish(watch, null);
            }
            catch (OperationCanceledException)
            {
                CheckReport.Finish(watch, isStopped ? "" : Texts.NoConnection);
            }
            catch (Exception e)
            {
                CheckReport.Finish(watch, e.Message);
            }
            finally
            {
                deferral.Complete();
            }
        }

        private static async Task CheckAsync(CancellationToken stop)
        {
            Texts.IsRussian = PhoneOptions.Language == "ru";
            var unread = await UnreadCheck.RunAsync(PhoneOptions.Connection(), await PhoneOptions.OpenSecretsAsync(), stop);
            if (AppPresence.IsOnScreen)
                return; // приложение открыли, пока шла проверка: дальше оно само
            if (unread == null)
                LiveTile.Clear();
            else
                LiveTile.Show(unread, true);
        }
    }
}
