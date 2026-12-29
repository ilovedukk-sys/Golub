using System;
using System.Linq;
using System.Threading.Tasks;
using Golub.Calls;
using Golub.Client;
using Golub.Screens;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Networking.Connectivity;
using Windows.Phone.UI.Input;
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
            Texts.IsRussian = PhoneOptions.Language == "ru";
        }

        /// <summary>Клиент один на всё приложение. До первого экрана он уже открыт.</summary>
        internal static TelegramClient Client { get; private set; }

        internal static Frame Frame
        {
            get { return (Frame)Window.Current.Content; }
        }

        /// <summary>Приложение запустили или нажали на уведомление, когда оно уже открыто.</summary>
        protected override async void OnLaunched(LaunchActivatedEventArgs e)
        {
            await StartAsync();
            var chat = NotificationXml.ChatOf(e.Arguments);
            if (!chat.IsEmpty && Client?.IsLoggedIn == true)
                OpenChat(chat);
        }

        /// <summary>Пользователь выбрал файл. Пока он выбирал, система могла закрыть приложение, и тогда это новый запуск.</summary>
        protected override async void OnActivated(IActivatedEventArgs e)
        {
            await StartAsync();
            var answer = e as FileOpenPickerContinuationEventArgs;
            if (answer == null || Client?.IsLoggedIn != true)
                return;
            if (PhoneFiles.IsOwnPhoto(answer))
            {
                if (answer.Files.Count > 0)
                    await SettingsHost.Current.SetPhotoAsync(answer.Files[0]);
                return;
            }
            PeerId chat;
            bool isPhoto;
            var files = PhoneFiles.Picked(answer, out chat, out isPhoto);
            OpenChat(chat);
            if (files.Count > 0)
                await ((ChatPage)Frame.Content).SendAsync(files, isPhoto);
        }

        private static void ShowIncoming(TelegramCall call)
        {
            if (call.Stage == CallStage.Incoming)
                Frame.Navigate(typeof(CallPage), new CallAddress(call.Peer, call));
        }

        private static void OpenChat(PeerId chat)
        {
            if ((Frame.Content as ChatPage)?.Chat != chat)
                Frame.Navigate(typeof(ChatPage), new ChatAddress(chat));
        }

        private static async Task StartAsync()
        {
            AppPresence.Set(true);
            try
            {
                if (Window.Current.Content == null)
                {
                    Window.Current.Content = new Frame { CacheSize = 3, ContentTransitions = new TransitionCollection { new NavigationThemeTransition() } };
                    Client = await OpenAsync();
                    var dispatcher = Window.Current.Dispatcher;
                    // Выйти могли и с другого устройства, какая бы страница ни была открыта.
                    Client.Events.LoggedOut += async reason => await dispatcher.RunAsync(CoreDispatcherPriority.Normal, ShowStart);
                    Client.Events.CallChanged += async (call, stage) =>
                    {
                        if (stage == CallStage.Incoming)
                            await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => ShowIncoming(call));
                    };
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
            if (Client.IsLoggedIn)
            {
                Client.Calls.Versions = CallSession.Versions;
                LiveTile.ClearNews();
            }
            else
            {
                Pictures.Forget();
                LiveTile.Forget();
            }
            var ignored = BackgroundCheck.UpdateAsync();
            Frame.Navigate(Client.IsLoggedIn ? typeof(ChatsPage) : typeof(LoginPage));
            Frame.BackStack.Clear();
        }

        private static async Task<TelegramClient> OpenAsync()
        {
            return await TelegramClient.OpenAsync(new TelegramOptions
            {
                Connection = PhoneOptions.Connection(),
                ApiHash = ApiKey.Hash,
                Cache = await PhoneStorage.OpenFolderAsync("cache"),
                Files = await PhoneStorage.OpenFolderAsync("files"),
                Secrets = await PhoneOptions.OpenSecretsAsync(),
            });
        }

        // Система даёт на это несколько секунд, потом замораживает приложение, а может и закрыть его совсем.
        private async void OnSuspending(object sender, SuspendingEventArgs e)
        {
            var deferral = e.SuspendingOperation.GetDeferral();
            try
            {
                if (Client != null)
                {
                    if (Client.IsLoggedIn && Client.Calls.Current != null)
                    {
                        // Свёрнутое приложение система замораживает: разговор всё равно оборвётся, так пусть собеседник узнает сразу.
                        Client.Calls.HangUp(Client.Calls.Current);
                        await Task.Delay(700);
                    }
                    // Без связи приложение знает меньше, чем уже показала на плитке фоновая проверка.
                    var isUpToDate = Client.IsLoggedIn && !Client.IsSyncing;
                    await Client.SuspendAsync();
                    if (isUpToDate)
                        LiveTile.Show(Client.GetUnread(), false);
                }
            }
            finally
            {
                AppPresence.Set(false);
                deferral.Complete();
            }
        }

        private void OnResuming(object sender, object e)
        {
            AppPresence.Set(true);
            LiveTile.ClearNews();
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
