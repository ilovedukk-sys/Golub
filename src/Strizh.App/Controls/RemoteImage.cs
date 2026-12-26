using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Display;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace Strizh.App
{
    /// <summary>
    /// Картинка из интернета. Обычный Image загружал бы её средствами системы, а та не знает нынешних сертификатов Google.
    /// </summary>
    public sealed class RemoteImage : ContentControl
    {
        public static readonly DependencyProperty AddressProperty =
            DependencyProperty.Register("Address", typeof(string), typeof(RemoteImage), new PropertyMetadata(null, OnAddressChanged));

        // Последние картинки остаются в памяти, чтобы при прокрутке назад не мигали. Одна занимает около 200 КБ.
        private const int MaxKnown = 50;

        // Больше соединений сразу слабому телефону только мешает: каждое начинается с рукопожатия TLS.
        private static readonly SemaphoreSlim Loading = new SemaphoreSlim(3);
        private static readonly Dictionary<string, BitmapImage> Known = new Dictionary<string, BitmapImage>();
        private static readonly Queue<string> Order = new Queue<string>();

        private readonly Image _image = new Image { Stretch = Stretch.UniformToFill };
        private CancellationTokenSource _current;

        public RemoteImage()
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            VerticalContentAlignment = VerticalAlignment.Stretch;
            Content = _image;
        }

        public string Address
        {
            get { return (string)GetValue(AddressProperty); }
            set { SetValue(AddressProperty, value); }
        }

        private static async void OnAddressChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var control = (RemoteImage)sender;
            control._current?.Cancel(); // строку списка уже отдали другому видео
            var current = control._current = new CancellationTokenSource();
            control._image.Source = null;
            var address = e.NewValue as string;
            if (string.IsNullOrEmpty(address))
                return;
            try
            {
                var picture = await LoadAsync(address, control.Width, current.Token);
                if (!current.IsCancellationRequested)
                    control._image.Source = picture;
            }
            catch (Exception)
            {
                // Останется серый прямоугольник: картинка не важнее списка.
            }
        }

        private static async Task<BitmapImage> LoadAsync(string address, double width, CancellationToken cancellation)
        {
            BitmapImage picture;
            if (Known.TryGetValue(address, out picture))
                return picture;
            byte[] data;
            await Loading.WaitAsync(cancellation);
            try
            {
                using (var response = await Services.Http.GetAsync(address, cancellation))
                {
                    response.EnsureSuccessStatusCode();
                    data = await response.Content.ReadAsByteArrayAsync();
                }
            }
            finally
            {
                Loading.Release();
            }
            picture = new BitmapImage();
            if (width > 0) // NaN, если ширина не задана
                picture.DecodePixelWidth = (int)(width * DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel);
            await picture.SetSourceAsync(new MemoryStream(data).AsRandomAccessStream());
            if (!Known.ContainsKey(address))
            {
                Known.Add(address, picture);
                Order.Enqueue(address);
                if (Order.Count > MaxKnown)
                    Known.Remove(Order.Dequeue());
            }
            return picture;
        }
    }
}
