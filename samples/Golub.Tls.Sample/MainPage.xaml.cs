using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Windows.Security.ExchangeActiveSyncProvisioning;
using Windows.System;
using Windows.System.UserProfile;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Golub.Tls.Sample
{
    /// <summary>Открывает адрес и показывает, каким было соединение. Вторая кнопка сама проверяет библиотеку на этом телефоне.</summary>
    public sealed partial class MainPage : Page
    {
        // Язык телефона, а не приложения: в манифесте язык один.
        private static readonly bool IsRussian = GlobalizationPreferences.Languages[0].StartsWith("ru", StringComparison.OrdinalIgnoreCase);

        // Один на всё приложение: он помнит открытые соединения и разобранные корневые сертификаты.
        private readonly HttpClient _http = new HttpClient(new TlsHttpHandler(PhoneTls.Platform));

        private int _passed;
        private int _checked;

        public MainPage()
        {
            InitializeComponent();
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("Golub.Tls.Sample/1.0"); // без этого некоторые сайты, например Википедия, отвечают 403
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
            _passed = _checked = 0;
            ResultText.Text = "";
            await RunAsync(async () =>
            {
                await RefusesAsync("expired.badssl.com", TlsError.CertificateExpired);
                await RefusesAsync("wrong.host.badssl.com", TlsError.WrongHost);
                await RefusesAsync("self-signed.badssl.com", TlsError.UntrustedCertificate);
                await RefusesAsync("untrusted-root.badssl.com", TlsError.UntrustedCertificate);
                await OpensAsync("https://tls-v1-2.badssl.com:1012/", "TLSv1.2");
                await OpensAsync("https://www.cloudflare.com/", "TLSv1.3");
                await OpensAsync("https://wikipedia.org/", "TLSv1.3"); // переход и сжатие
                await RepeatAsync("https://www.cloudflare.com/cdn-cgi/trace");
                await DownloadAsync("https://speed.cloudflare.com/__down?bytes=4000000", 4000000);

                // Итог — сверху: так он весь попадает на один снимок экрана.
                var device = new EasClientDeviceInformation();
                ResultText.Text = (_passed == _checked ? "✓ " : "✗ ") + _passed + T(" из ", " of ") + _checked + ", " + device.SystemManufacturer + " " + device.SystemProductName
                    + T(", память ", ", memory ") + MemoryManager.AppMemoryUsage / 1048576 + T(" из ", " of ") + MemoryManager.AppMemoryUsageLimit / 1048576 + T(" МБ", " MB")
                    + "\n\n" + ResultText.Text;
            });
        }

        private void Report(bool isRight, string text)
        {
            _checked++;
            _passed += isRight ? 1 : 0;
            ResultText.Text += (isRight ? "✓ " : "✗ ") + text + "\n";
        }

        private async Task RefusesAsync(string host, TlsError expected)
        {
            try
            {
                using (await _http.GetAsync("https://" + host + "/", HttpCompletionOption.ResponseHeadersRead))
                    Report(false, host + T(": сертификат принят, а не должен", ": the certificate was accepted, and it must not be"));
            }
            catch (HttpRequestException e)
            {
                var reason = e.InnerException as TlsException;
                Report(reason?.Error == expected, host + ": " + (reason == null ? e.Message : reason.Error.ToString()));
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
                    Report(response.IsSuccessStatusCode && info.Version == version, new Uri(address).Host + ": " + (int)response.StatusCode + ", " + info.Version + ", " + info.CipherSuite
                        + T(", рукопожатие ", ", handshake ") + Ms(info.HandshakeTime) + T(", всего ", ", total ") + Ms(watch.Elapsed));
                }
            }
            catch (HttpRequestException e)
            {
                Report(false, address + ": " + e.Message);
            }
        }

        /// <summary>Несколько запросов подряд к крошечной странице: второй и следующие идут по готовому соединению.</summary>
        private async Task RepeatAsync(string address)
        {
            var times = "";
            try
            {
                for (var i = 0; i < 5; i++)
                {
                    var watch = Stopwatch.StartNew();
                    await _http.GetStringAsync(address);
                    times += (i == 0 ? "" : ", ") + watch.ElapsedMilliseconds;
                }
                Report(true, T("пять запросов подряд, мс: ", "five requests in a row, ms: ") + times);
            }
            catch (HttpRequestException e)
            {
                Report(false, address + ": " + e.Message);
            }
        }

        /// <summary>Скорость загрузки: на слабом телефоне её может ограничивать не сеть, а шифрование.</summary>
        private async Task DownloadAsync(string address, long expected)
        {
            try
            {
                using (var response = await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead))
                using (var body = await response.Content.ReadAsStreamAsync())
                {
                    var watch = Stopwatch.StartNew();
                    var size = await Task.Run(() => CountAsync(body));
                    Report(size == expected, T("загрузка: ", "download: ") + (size / 1024 / watch.Elapsed.TotalSeconds).ToString("0") + T(" КБ/с, ", " KB/s, ")
                        + TlsHttpHandler.ConnectionOf(response).CipherSuite);
                }
            }
            catch (Exception e) when (e is HttpRequestException || e is IOException)
            {
                Report(false, address + ": " + e.Message);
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
