using System;
using System.Linq;
using System.Threading.Tasks;
using Golub.Background;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Background;
using Windows.Foundation.Collections;
using Windows.Storage;

namespace Golub.App
{
    /// <summary>Включает и выключает фоновую проверку.</summary>
    internal static class BackgroundCheck
    {
        // Чаще Windows Phone не разрешает.
        private const uint Minutes = 30;

        private const string OffKey = "isCheckOff";
        private const string VersionKey = "checkVersion";

        private static IPropertySet Settings
        {
            get { return ApplicationData.Current.LocalSettings.Values; }
        }

        public static bool IsEnabled
        {
            get { return Settings[OffKey] as bool? != true; }
            set { Settings[OffKey] = !value; }
        }

        /// <summary>Приводит задачу в соответствие с настройкой и входом в аккаунт.</summary>
        /// <returns>false — телефон не разрешил работать в фоне.</returns>
        public static async Task<bool> UpdateAsync()
        {
            try
            {
                var id = Package.Current.Id.Version;
                var version = id.Major + "." + id.Minor + "." + id.Build + "." + id.Revision;
                var isUpdated = Settings[VersionKey] as string != version;
                var isWanted = IsEnabled && App.Client.IsLoggedIn;
                var tasks = BackgroundTaskRegistration.AllTasks.Values.ToList();
                if (isWanted && !isUpdated && tasks.Count > 0)
                    return true;

                foreach (var task in tasks)
                    task.Unregister(true);
                if (!isWanted)
                    return true;
                if (isUpdated)
                    BackgroundExecutionManager.RemoveAccess(); // после обновления приложения прежнее разрешение не действует
                var status = await BackgroundExecutionManager.RequestAccessAsync();
                if (status == BackgroundAccessStatus.Denied || status == BackgroundAccessStatus.Unspecified)
                    return false;
                var builder = new BackgroundTaskBuilder { Name = "check", TaskEntryPoint = typeof(CheckTask).FullName };
                builder.SetTrigger(new TimeTrigger(Minutes, false));
                builder.AddCondition(new SystemCondition(SystemConditionType.InternetAvailable));
                builder.Register();
                Settings[VersionKey] = version;
                return true;
            }
            catch (Exception)
            {
                return false; // без фоновой проверки приложение работает как обычно
            }
        }
    }
}
