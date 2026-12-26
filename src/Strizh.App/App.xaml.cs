using System;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Phone.UI.Input;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Strizh.App
{
    public sealed partial class App : Application
    {
        public App()
        {
            InitializeComponent();
            Suspending += OnSuspending;
            UnhandledException += OnUnhandledException;
            HardwareButtons.BackPressed += OnBackPressed;
        }

        protected override async void OnLaunched(LaunchActivatedEventArgs e)
        {
            var frame = Window.Current.Content as Frame;
            if (frame == null)
                Window.Current.Content = frame = new Frame();
            Window.Current.Activate();
            if (frame.Content != null)
                return;
            await Services.StartAsync();
            frame.Navigate(typeof(MainPage));
        }

        // Система даёт на это несколько секунд, потом замораживает приложение, а может и закрыть его совсем.
        private async void OnSuspending(object sender, SuspendingEventArgs e)
        {
            var deferral = e.SuspendingOperation.GetDeferral();
            try
            {
                await Services.SaveAsync();
            }
            finally
            {
                deferral.Complete();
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
                await new MessageDialog(e.Message, "Ошибка в «Стриже»").ShowAsync();
            }
            catch (Exception)
            {
                // Другое сообщение уже на экране.
            }
        }
    }
}
