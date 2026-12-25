using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Windows.Security.ExchangeActiveSyncProvisioning;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Golub.Tls.Sample
{
    /// <summary>Открывает адрес и показывает, каким было соединение. Вторая кнопка сама проверяет библиотеку на этом телефоне.</summary>
    public sealed partial class MainPage : Page
    {
        private static readonly bool IsRussian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";

        // Один на всё приложение: он помнит открытые соединения и разобранные корневые сертификаты.
        private readonly HttpClient _http = new HttpClient(new TlsHttpHandler(PhoneTls.Platform));

        public MainPage()
        {
            InitializeComponent();
            OpenButton.Content = T("открыть", "open");
            CheckButton.Content = T("проверить всё", "check all");
        }

        private static string T(string russian, string english)
        {
            return IsRussian ? russian : english;
        }

        private async void OnOpen(object sender, RoutedEventArgs e)
        {
            Uri address;
            ResultText.Text = "";
            if (!Uri.TryCreate(AddressBox.Text.Trim(), UriKind.Absolute, out address))
            {
                ResultText.Text = T("Это не адрес. Пример: https://example.com/", "This is not an address. Example: https://example.com/");
                return;
            }
            await RunAsync(async () => Show(await LoadAsync(address)));
        }

        private async Task RunAsync(Func<Task> action)
        {
            OpenButton.IsEnabled = CheckButton.IsEnabled = false;
            Progress.Visibility = Visibility.Visible;
            try
            {
                await action();
            }
            catch (Exception e)
            {
                Show(T("Не вышло: ", "Failed: ") + e.GetType().Name + ": " + e.Message); // пример не должен закрываться из-за ошибки
            }
            Progress.Visibility = Visibility.Collapsed;
            OpenButton.IsEnabled = CheckButton.IsEnabled = true;
        }

        private void Show(string text)
        {
            ResultText.Text += text + "\n\n";
        }

        /// <summary>Загружает страницу и описывает соединение или причину отказа.</summary>
        private async Task<string> LoadAsync(Uri address)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                using (var response = await _http.GetAsync(address))
                {
                    var body = await response.Content.ReadAsByteArrayAsync();
                    var info = TlsHttpHandler.ConnectionOf(response);
                    return (int)response.StatusCode + " " + response.ReasonPhrase + ", " + body.Length / 1024 + T(" КБ", " KB")
                        + "\n" + info.Version + "\n" + info.CipherSuite
                        + "\n" + T("соединение: ", "connection: ") + Ms(info.ConnectTime) + T(", рукопожатие TLS: ", ", TLS handshake: ") + Ms(info.HandshakeTime)
                        + "\n" + T("всего: ", "total: ") + Ms(watch.Elapsed);
                }
            }
            catch (HttpRequestException e)
            {
                var reason = e.InnerException as TlsException;
                return T("Отказ: ", "Refused: ") + (reason == null ? "" : reason.Error + ". ") + e.Message;
            }
        }

        private static string Ms(TimeSpan time)
        {
            return time.TotalMilliseconds.ToString("0") + T(" мс", " ms");
        }

        #region Самопроверка

        private async void OnCheck(object sender, RoutedEventArgs e)
        {
            var device = new EasClientDeviceInformation();
            ResultText.Text = "";
            await RunAsync(async () =>
            {
                Show(device.SystemManufacturer + " " + device.SystemProductName);
                await RefusesAsync("expired.badssl.com", TlsError.CertificateExpired);
                await RefusesAsync("wrong.host.badssl.com", TlsError.WrongHost);
                await RefusesAsync("self-signed.badssl.com", TlsError.UntrustedCertificate);
                await RefusesAsync("untrusted-root.badssl.com", TlsError.UntrustedCertificate);
                await OpensAsync("https://tls-v1-2.badssl.com:1012/", "TLSv1.2");
                await OpensAsync("https://www.cloudflare.com/", "TLSv1.3");
                await OpensAsync("https://www.cloudflare.com/", "TLSv1.3"); // то же соединение, без рукопожатия
                await OpensAsync("https://wikipedia.org/", "TLSv1.3"); // переход и сжатие
                await MeasureAsync();
                Show(T("память: ", "memory: ") + MemoryManager.AppMemoryUsage / 1048576 + T(" из ", " of ") + MemoryManager.AppMemoryUsageLimit / 1048576 + T(" МБ", " MB"));
            });
        }

        private async Task RefusesAsync(string host, TlsError expected)
        {
            try
            {
                using (await _http.GetAsync("https://" + host + "/", HttpCompletionOption.ResponseHeadersRead))
                    Show("✗ " + host + T(": сертификат принят, а не должен", ": the certificate was accepted, and it must not be"));
            }
            catch (HttpRequestException e)
            {
                var reason = e.InnerException as TlsException;
                Show((reason?.Error == expected ? "✓ " : "✗ ") + host + ": " + (reason == null ? e.Message : reason.Error.ToString()));
            }
        }

        private async Task OpensAsync(string address, string version)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                using (var response = await _http.GetAsync(address))
                {
                    var info = TlsHttpHandler.ConnectionOf(response);
                    Show((response.IsSuccessStatusCode && info.Version == version ? "✓ " : "✗ ") + address + "\n" + (int)response.StatusCode + ", " + info.Version + ", " + info.CipherSuite
                        + "\n" + T("рукопожатие: ", "handshake: ") + Ms(info.HandshakeTime) + T(", всего: ", ", total: ") + Ms(watch.Elapsed));
                }
            }
            catch (HttpRequestException e)
            {
                Show("✗ " + address + "\n" + e.Message);
            }
        }

        /// <summary>Скорость загрузки: на слабом телефоне её может ограничивать не сеть, а шифрование.</summary>
        private async Task MeasureAsync()
        {
            const string address = "https://speed.cloudflare.com/__down?bytes=4000000";
            try
            {
                using (var response = await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead))
                using (var body = await response.Content.ReadAsStreamAsync())
                {
                    var watch = Stopwatch.StartNew();
                    var size = await Task.Run(() => CountAsync(body));
                    Show((size == 4000000 ? "✓ " : "✗ ") + T("загрузка 4 МБ: ", "download of 4 MB: ") + (size / 1024 / watch.Elapsed.TotalSeconds).ToString("0") + T(" КБ/с, ", " KB/s, ")
                        + TlsHttpHandler.ConnectionOf(response).CipherSuite);
                }
            }
            catch (Exception e) when (e is HttpRequestException || e is IOException)
            {
                Show("✗ " + address + "\n" + e.Message);
            }
        }

        private static async Task<long> CountAsync(Stream body)
        {
            var buffer = new byte[16 * 1024];
            var size = 0L;
            int read;
            while ((read = await body.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                size += read;
            return size;
        }

        #endregion
    }
}
