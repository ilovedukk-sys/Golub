using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Core;
using Windows.UI.Xaml.Media.Imaging;

namespace Golub.Media
{
    /// <summary>Картинки WebP для элемента Image.</summary>
    public static class WebPBitmap
    {
        /// <summary>
        /// Раскодирует картинку. Сама работа идёт в фоновом потоке, но вызывать метод нужно из главного: только в нём
        /// система позволяет создать WriteableBitmap.
        /// </summary>
        /// <param name="data">Файл целиком. Пока картинка раскодируется, менять его нельзя.</param>
        /// <param name="options">null — настройки по умолчанию.</param>
        /// <param name="cancellation">Отмена срабатывает и посреди работы.</param>
        /// <exception cref="MediaFormatException">Файл повреждён, слишком большой, или это не WebP.</exception>
        /// <exception cref="InvalidOperationException">Метод вызван не из главного потока.</exception>
        public static async Task<WriteableBitmap> DecodeAsync(byte[] data, WebPOptions options = null, CancellationToken cancellation = default(CancellationToken))
        {
            if (CoreWindow.GetForCurrentThread() == null)
                throw new InvalidOperationException("WebPBitmap.DecodeAsync must be called on the UI thread.");
            var picture = await WebPDecoder.DecodeAsync(data, options, cancellation);
            var bitmap = new WriteableBitmap(picture.Width, picture.Height);
            picture.Pixels.CopyTo(bitmap.PixelBuffer);
            bitmap.Invalidate();
            return bitmap;
        }
    }
}
