using System;
using System.Threading.Tasks;
using Golub.MTProto;
using Golub.Screens;
using Windows.Security.ExchangeActiveSyncProvisioning;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Golub.App
{
    /// <summary>Замеры скорости: по ним видно, что в приложении нужно ускорять.</summary>
    public sealed partial class SpeedPage : Page
    {
        public SpeedPage()
        {
            InitializeComponent();
            TitleText.Text = Texts.PhoneSpeed;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            var device = new EasClientDeviceInformation();
            ResultsText.Text = device.SystemManufacturer + " " + device.SystemProductName;
            foreach (var test in SpeedTest.Tests(new PhoneCrypto()))
            {
                var action = test.Value;
                await Task.Run(() => SpeedTest.Measure(action)); // первый запуск включает компиляцию кода и в счёт не идёт
                var time = await Task.Run(() => SpeedTest.Measure(action));
                ResultsText.Text += "\n\n" + Texts.Name(test.Key) + "\n" + time.TotalMilliseconds.ToString("0") + Texts.Milliseconds;
            }
            ResultsText.Text += "\n\n" + Texts.AppMemory + "\n" + MemoryManager.AppMemoryUsage / 1048576 + Texts.Of + MemoryManager.AppMemoryUsageLimit / 1048576 + Texts.Megabytes;
            var check = CheckReport.Read();
            if (check.Time != 0)
                ResultsText.Text += "\n\n" + Texts.CheckCost + "\n" + check.Seconds.ToString("0.0") + Texts.Seconds + ", "
                    + check.MemoryMegabytes + Texts.Of + check.LimitMegabytes + Texts.Megabytes;
            Progress.Visibility = Visibility.Collapsed;
        }
    }
}
