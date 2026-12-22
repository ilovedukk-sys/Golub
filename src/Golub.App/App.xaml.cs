using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Golub.Client;
using Golub.MTProto;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Networking.Connectivity;
using Windows.Phone.UI.Input;
using Windows.Security.ExchangeActiveSyncProvisioning;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Animation;

namespace Golub.App
{
    /// <summary>Запуск приложения и его жизнь в фоне.</summary>
    public sealed partial class App : Application
    {
        private Guid? _network;

        public App()
        {
            InitializeComponent();
            Suspending += OnSuspending;
            Resuming += OnResuming;
            UnhandledException += OnUnhandledException;
            HardwareButtons.BackPressed += OnBackPressed;
            NetworkInformation.NetworkStatusChanged += OnNetworkChanged;
            _network = CurrentNetwork();
        }

        /// <summary>Клиент один на всё приложение. До первого экрана он уже открыт.</summary>
        internal static TelegramClient Client { get; private set; }

        internal static Frame Frame
        {
            get { return (Frame)Window.Current.Content; }
        }

        protected override async void OnLaunched(LaunchActivatedEventArgs e)
        {
            try
            {
                if (Window.Current.Content == null)
                {
                    Window.Current.Content = new Frame { CacheSize = 1, ContentTransitions = new TransitionCollection { new NavigationThemeTransition() } };
                    Client = await OpenAsync();
                    ShowStart();
                }
            }
            finally
            {
                Window.Current.Activate(); // и после ошибки: иначе сообщение о ней не появится
            }
        }

        /// <summary>Показывает первый экран: чаты или вход. Вернуться с него некуда.</summary>
        internal static void ShowStart()
        {
            Frame.Navigate(Client.IsLoggedIn ? typeof(ChatsPage) : typeof(LoginPage));
            Frame.BackStack.Clear();
        }

        private static async Task<TelegramClient> OpenAsync()
        {
            var device = new EasClientDeviceInformation();
            var version = typeof(App).GetTypeInfo().Assembly.GetName().Version;
            var language = Windows.Globalization.ApplicationLanguages.Languages[0].Split('-')[0];
            return await TelegramClient.OpenAsync(new TelegramOptions
            {
                Connection = new ClientOptions
                {
                    ApiId = ApiKey.Id,
                    DeviceModel = device.SystemManufacturer + " " + device.SystemProductName,
                    SystemVersion = "Windows Phone 8.1",
                    AppVersion = version.Major + "." + version.Minor,
                    SystemLanguage = language,
                    Language = language,
                    Sockets = new PhoneSockets(),
                    Crypto = new PhoneCrypto(),
                },
                ApiHash = ApiKey.Hash,
                Cache = await PhoneStorage.OpenFolderAsync("cache"),
                Files = await PhoneStorage.OpenFolderAsync("files"),
                Secrets = new ProtectedStorage(await PhoneStorage.OpenFolderAsync("secrets")),
            });
        }

        // Система даёт на это несколько секунд, потом замораживает приложение, а может и закрыть его совсем.
        private async void OnSuspending(object sender, SuspendingEventArgs e)
        {
            var deferral = e.SuspendingOperation.GetDeferral();
            try
            {
                if (Client != null)
                    await Client.SuspendAsync();
            }
            finally
            {
                deferral.Complete();
            }
        }

        private void OnResuming(object sender, object e)
        {
            _network = CurrentNetwork();
            Client?.Resume();
        }

        // Событие приходит и по мелочам, например при смене уровня сигнала. Соединяться заново нужно, только если сеть другая.
        private void OnNetworkChanged(object sender)
        {
            var network = CurrentNetwork();
            if (network == _network)
                return;
            _network = network;
            if (network != null)
                Client?.Resume();
        }

        private static Guid? CurrentNetwork()
        {
            try
            {
                return NetworkInformation.GetInternetConnectionProfile()?.NetworkAdapter?.NetworkAdapterId;
            }
            catch (Exception)
            {
                return null; // система иногда не может ответить в момент переключения
            }
        }

        private void OnBackPressed(object sender, BackPressedEventArgs e)
        {
            var frame = Window.Current.Content as Frame;
            if (e.Handled || frame == null || !frame.CanGoBack)
                return;
            frame.GoBack();
            e.Handled = true;
        }

        private async void OnUnhandledException(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            // Закрыться молча — худшее, что можно сделать в пробной версии: ошибку никто не увидит.
            e.Handled = true;
            try
            {
                await new MessageDialog(e.Message, "Ошибка в приложении").ShowAsync();
            }
            catch (Exception)
            {
                // Другое сообщение уже на экране.
            }
        }
    }
}
