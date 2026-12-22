using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Golub.Client;
using Golub.MTProto;
using Golub.Screens;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Networking.Connectivity;
using Windows.Phone.UI.Input;
using Windows.Security.ExchangeActiveSyncProvisioning;
using Windows.UI.Core;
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
            Texts.IsRussian = Language == "ru";
        }

        /// <summary>Клиент один на всё приложение. До первого экрана он уже открыт.</summary>
        internal static TelegramClient Client { get; private set; }

        internal static Frame Frame
        {
            get { return (Frame)Window.Current.Content; }
        }

        private static string Language
        {
            get { return Windows.System.UserProfile.GlobalizationPreferences.Languages[0].Split('-')[0]; }
        }

        protected override async void OnLaunched(LaunchActivatedEventArgs e)
        {
            await StartAsync();
        }

        /// <summary>Пользователь выбрал файл. Пока он выбирал, система могла закрыть приложение, и тогда это новый запуск.</summary>
        protected override async void OnActivated(IActivatedEventArgs e)
        {
            await StartAsync();
            var answer = e as FileOpenPickerContinuationEventArgs;
            if (answer == null || Client?.IsLoggedIn != true)
                return;
            PeerId chat;
            bool isPhoto;
            var file = PhoneFiles.Picked(answer, out chat, out isPhoto);
            if ((Frame.Content as ChatPage)?.Chat != chat)
                Frame.Navigate(typeof(ChatPage), new ChatAddress(chat));
            if (file != null)
                await ((ChatPage)Frame.Content).SendAsync(file, isPhoto);
        }

        private static async Task StartAsync()
        {
            try
            {
                if (Window.Current.Content == null)
                {
                    Window.Current.Content = new Frame { CacheSize = 3, ContentTransitions = new TransitionCollection { new NavigationThemeTransition() } };
                    Client = await OpenAsync();
                    var dispatcher = Window.Current.Dispatcher;
                    // Выйти могли и с другого устройства, какая бы страница ни была открыта.
                    Client.Events.LoggedOut += async reason => await dispatcher.RunAsync(CoreDispatcherPriority.Normal, ShowStart);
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
            if (!Client.IsLoggedIn)
                Pictures.Forget();
            Frame.Navigate(Client.IsLoggedIn ? typeof(ChatsPage) : typeof(LoginPage));
            Frame.BackStack.Clear();
        }

        private static async Task<TelegramClient> OpenAsync()
        {
            var device = new EasClientDeviceInformation();
            var version = typeof(App).GetTypeInfo().Assembly.GetName().Version;
            return await TelegramClient.OpenAsync(new TelegramOptions
            {
                Connection = new ClientOptions
                {
                    ApiId = ApiKey.Id,
                    DeviceModel = device.SystemManufacturer + " " + device.SystemProductName,
                    SystemVersion = "Windows Phone 8.1",
                    AppVersion = version.Major + "." + version.Minor,
                    SystemLanguage = Language,
                    Language = Language,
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
                await new MessageDialog(e.Message, Texts.AppError).ShowAsync();
            }
            catch (Exception)
            {
                // Другое сообщение уже на экране.
            }
        }
    }
}
