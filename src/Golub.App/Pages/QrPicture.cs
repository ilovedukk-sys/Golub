using System.Runtime.InteropServices.WindowsRuntime;
using Golub.Client;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace Golub.App
{
    /// <summary>Рисует QR-код. Белое поле вокруг него — дело разметки.</summary>
    internal static class QrPicture
    {
        /// <param name="side">Сторона в точках разметки. Код займёт столько, сколько поместится целых клеток.</param>
        public static ImageSource Draw(string text, int side)
        {
            var code = QrCode.Create(text);
            var cell = side / code.Size;
            var picture = new WriteableBitmap(code.Size * cell, code.Size * cell);
            var pixels = new byte[4 * picture.PixelWidth * picture.PixelHeight];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var x = i / 4 % picture.PixelWidth / cell;
                var y = i / 4 / picture.PixelWidth / cell;
                var shade = code[x, y] ? (byte)0 : (byte)255;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = shade;
                pixels[i + 3] = 255;
            }
            pixels.CopyTo(0, picture.PixelBuffer, 0, pixels.Length);
            picture.Invalidate();
            return picture;
        }
    }
}
