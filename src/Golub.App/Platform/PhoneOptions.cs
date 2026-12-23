using System.Reflection;
using System.Threading.Tasks;
using Golub.Client;
using Golub.MTProto;
using Windows.Security.ExchangeActiveSyncProvisioning;
using Windows.Storage;
using Windows.System.UserProfile;

namespace Golub.App
{
    /// <summary>
    /// То, что приложение сообщает о себе серверу, и место, где лежат ключи. У фоновой задачи всё это должно быть таким же:
    /// для Telegram это одно и то же устройство.
    /// </summary>
    internal static class PhoneOptions
    {
        private const string LanguageKey = "language";

        /// <summary>Язык, выбранный в настройках приложения; null — как в телефоне.</summary>
        public static string ChosenLanguage
        {
            get { return ApplicationData.Current.LocalSettings.Values[LanguageKey] as string; }
            set { ApplicationData.Current.LocalSettings.Values[LanguageKey] = value; }
        }

        /// <summary>Язык приложения, например «ru».</summary>
        public static string Language
        {
            get { return ChosenLanguage ?? GlobalizationPreferences.Languages[0].Split('-')[0]; }
        }

        public static ClientOptions Connection()
        {
            var device = new EasClientDeviceInformation();
            var version = typeof(PhoneOptions).GetTypeInfo().Assembly.GetName().Version;
            return new ClientOptions
            {
                ApiId = ApiKey.Id,
                DeviceModel = device.SystemManufacturer + " " + device.SystemProductName,
                SystemVersion = "Windows Phone 8.1",
                AppVersion = version.Major + "." + version.Minor,
                SystemLanguage = Language,
                Language = Language,
                Sockets = new PhoneSockets(),
                Crypto = new PhoneCrypto(),
            };
        }

        public static async Task<IStorage> OpenSecretsAsync()
        {
            return new ProtectedStorage(await PhoneStorage.OpenFolderAsync("secrets").ConfigureAwait(false));
        }
    }
}
