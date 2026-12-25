using Windows.ApplicationModel.Activation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Golub.Tls.Sample
{
    public sealed partial class App : Application
    {
        public App()
        {
            InitializeComponent();
        }

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            var frame = Window.Current.Content as Frame;
            if (frame == null)
                Window.Current.Content = frame = new Frame();
            if (frame.Content == null)
                frame.Navigate(typeof(MainPage));
            Window.Current.Activate();
        }
    }
}
