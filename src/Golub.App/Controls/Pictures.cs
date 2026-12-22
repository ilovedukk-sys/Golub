using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Golub.Client;
using Windows.Graphics.Display;
using Windows.UI.Xaml.Media.Imaging;

namespace Golub.App
{
    /// <summary>
    /// Загружает картинки и держит в памяти последние: при прокрутке назад они появляются сразу. Картинка раскодируется
    /// ровно в том размере, в каком показывается, иначе телефону с 512 МБ не хватило бы памяти.
    /// </summary>
    internal static class Pictures
    {
        // Раскодированная картинка занимает 4 байта на точку, сколько бы ни весил её файл.
        private const long MaxSize = 32 * 1024 * 1024;

        private static readonly Dictionary<string, LinkedListNode<Entry>> Known = new Dictionary<string, LinkedListNode<Entry>>();
        private static readonly LinkedList<Entry> Recent = new LinkedList<Entry>();
        private static long _size;

        /// <param name="width">Ширина на экране в точках разметки.</param>
        /// <returns>null, если картинки нет, загрузка отменена или не удалась.</returns>
        public static async Task<BitmapImage> LoadAsync(RemoteFile file, double width, CancellationToken cancellation)
        {
            var pixels = (int)(width * DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel);
            var name = file.Identity + " " + pixels;
            var image = Find(name);
            if (image != null)
                return image;
            try
            {
                using (var stream = await App.Client.OpenFileAsync(file, null, cancellation))
                {
                    image = await DecodeAsync(stream, file.Width > 0 && file.Width < pixels ? 0 : pixels);
                    if (cancellation.IsCancellationRequested)
                        return null;
                    Remember(name, image);
                    return image;
                }
            }
            catch (Exception)
            {
                return null; // останется заглушка; причину покажет открытие картинки целиком
            }
        }

        /// <param name="width">Ширина в точках экрана; 0 — как есть.</param>
        public static async Task<BitmapImage> DecodeAsync(Stream stream, int width)
        {
            var image = new BitmapImage();
            if (width > 0)
                image.DecodePixelWidth = width;
            await image.SetSourceAsync(stream.AsRandomAccessStream());
            return image;
        }

        /// <summary>После выхода из аккаунта в памяти ничего не остаётся.</summary>
        public static void Forget()
        {
            Known.Clear();
            Recent.Clear();
            _size = 0;
        }

        private static BitmapImage Find(string name)
        {
            LinkedListNode<Entry> node;
            if (!Known.TryGetValue(name, out node))
                return null;
            Recent.Remove(node);
            Recent.AddFirst(node);
            return node.Value.Image;
        }

        private static void Remember(string name, BitmapImage image)
        {
            if (Known.ContainsKey(name))
                return;
            var entry = new Entry { Name = name, Image = image, Size = 4L * image.PixelWidth * image.PixelHeight };
            Known.Add(name, Recent.AddFirst(entry));
            _size += entry.Size;
            while (_size > MaxSize && Recent.Count > 1)
            {
                var oldest = Recent.Last.Value;
                Recent.RemoveLast();
                Known.Remove(oldest.Name);
                _size -= oldest.Size;
            }
        }

        private sealed class Entry
        {
            public string Name;
            public BitmapImage Image;
            public long Size;
        }
    }
}
