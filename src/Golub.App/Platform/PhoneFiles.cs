using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Golub.Client;
using Golub.Screens;
using Windows.ApplicationModel.Activation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Popups;

namespace Golub.App
{
    /// <summary>Обмен файлами с телефоном: выбор, открытие в других программах, уменьшение фото.</summary>
    internal static class PhoneFiles
    {
        // Такой размер и качество выбирают официальные приложения: на экране разницы не видно, а грузится вдесятеро быстрее.
        private const uint MaxPhotoSide = 1280;
        private const float PhotoQuality = 0.87f;

        private const string ChatKey = "chat";
        private const string PhotoKey = "isPhoto";

        /// <summary>
        /// Открывает выбор файла. На время выбора система сворачивает приложение, а может и закрыть, поэтому ответ приходит
        /// не сюда, а в <see cref="App.OnActivated"/>.
        /// </summary>
        public static void Pick(PeerId chat, bool isPhoto)
        {
            var picker = new FileOpenPicker { ViewMode = isPhoto ? PickerViewMode.Thumbnail : PickerViewMode.List };
            foreach (var type in isPhoto ? new[] { ".jpg", ".jpeg", ".png", ".bmp" } : new[] { "*" })
                picker.FileTypeFilter.Add(type);
            picker.ContinuationData[ChatKey] = chat.Value;
            picker.ContinuationData[PhotoKey] = isPhoto;
            picker.PickSingleFileAndContinue();
        }

        /// <summary>Разбирает ответ выбора файла.</summary>
        /// <returns>null, если пользователь ничего не выбрал.</returns>
        public static StorageFile Picked(FileOpenPickerContinuationEventArgs e, out PeerId chat, out bool isPhoto)
        {
            chat = new PeerId((long)e.ContinuationData[ChatKey]);
            isPhoto = (bool)e.ContinuationData[PhotoKey];
            return e.Files.FirstOrDefault();
        }

        /// <summary>Уменьшает фото и поворачивает его так, как держали телефон.</summary>
        /// <returns>JPEG или null, если это не картинка.</returns>
        public static async Task<Stream> ShrinkAsync(StorageFile file)
        {
            try
            {
                using (var source = await file.OpenReadAsync())
                {
                    var decoder = await BitmapDecoder.CreateAsync(source);
                    var scale = Math.Min(1.0, (double)MaxPhotoSide / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
                    var transform = new BitmapTransform
                    {
                        ScaledWidth = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * scale)),
                        ScaledHeight = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * scale)),
                        InterpolationMode = BitmapInterpolationMode.Fant,
                    };
                    var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
                        ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
                    // После поворота на бок ширина и высота меняются местами.
                    var isTurned = decoder.OrientedPixelWidth != decoder.PixelWidth;
                    var width = isTurned ? transform.ScaledHeight : transform.ScaledWidth;
                    var height = isTurned ? transform.ScaledWidth : transform.ScaledHeight;

                    var result = new InMemoryRandomAccessStream();
                    var quality = new BitmapPropertySet { { "ImageQuality", new BitmapTypedValue(PhotoQuality, Windows.Foundation.PropertyType.Single) } };
                    var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, result, quality);
                    encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96, pixels.DetachPixelData());
                    await encoder.FlushAsync();
                    result.Seek(0);
                    return result.AsStream();
                }
            }
            catch (Exception)
            {
                return null; // файл повреждён, или такого формата телефон не знает
            }
        }

        /// <summary>Открывает файл в программе, которая его понимает.</summary>
        /// <param name="name">Безопасное имя с расширением: по нему система выбирает программу.</param>
        public static async Task LaunchAsync(Stream content, string name)
        {
            // Файлы в кэше названы номерами и заняты приложением, поэтому другой программе достаётся копия.
            var copy = await ApplicationData.Current.TemporaryFolder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
            using (var target = await copy.OpenStreamForWriteAsync())
                await content.CopyToAsync(target);
            if (!await Launcher.LaunchFileAsync(copy))
                await new MessageDialog(Texts.CannotOpenFile).ShowAsync();
        }

        /// <summary>Сохраняет фото в альбом телефона.</summary>
        public static async Task SavePhotoAsync(Stream content, string name)
        {
            var file = await KnownFolders.SavedPictures.CreateFileAsync(name, CreationCollisionOption.GenerateUniqueName);
            using (var target = await file.OpenStreamForWriteAsync())
                await content.CopyToAsync(target);
        }
    }
}
