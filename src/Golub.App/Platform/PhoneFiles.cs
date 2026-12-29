using System;
using System.Collections.Generic;
using System.IO;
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
        private const string OwnKey = "isOwnPhoto";

        // Больше Telegram для фото профиля не хранит.
        private const uint MaxOwnSide = 800;

        private static readonly string[] PhotoTypes = { ".jpg", ".jpeg", ".png", ".bmp" };

        /// <summary>
        /// Открывает выбор файла. На время выбора система сворачивает приложение, а может и закрыть, поэтому ответ приходит
        /// не сюда, а в <see cref="App.OnActivated"/>.
        /// </summary>
        public static void Pick(PeerId chat, bool isPhoto)
        {
            var picker = new FileOpenPicker { ViewMode = isPhoto ? PickerViewMode.Thumbnail : PickerViewMode.List };
            foreach (var type in isPhoto ? PhotoTypes : new[] { "*" })
                picker.FileTypeFilter.Add(type);
            picker.ContinuationData[ChatKey] = chat.Value;
            picker.ContinuationData[PhotoKey] = isPhoto;
            if (isPhoto)
                picker.PickMultipleFilesAndContinue();
            else
                picker.PickSingleFileAndContinue();
        }

        /// <summary>То же для фото профиля.</summary>
        public static void PickOwnPhoto()
        {
            var picker = new FileOpenPicker { ViewMode = PickerViewMode.Thumbnail };
            foreach (var type in PhotoTypes)
                picker.FileTypeFilter.Add(type);
            picker.ContinuationData[OwnKey] = true;
            picker.PickSingleFileAndContinue();
        }

        /// <summary>Выбирали фото профиля, а не вложение.</summary>
        public static bool IsOwnPhoto(FileOpenPickerContinuationEventArgs e)
        {
            return e.ContinuationData.ContainsKey(OwnKey);
        }

        /// <summary>Разбирает ответ выбора файла.</summary>
        /// <returns>Пусто, если пользователь ничего не выбрал.</returns>
        public static IReadOnlyList<StorageFile> Picked(FileOpenPickerContinuationEventArgs e, out PeerId chat, out bool isPhoto)
        {
            chat = new PeerId((long)e.ContinuationData[ChatKey]);
            isPhoto = (bool)e.ContinuationData[PhotoKey];
            return e.Files;
        }

        /// <summary>Уменьшает фото и поворачивает его так, как держали телефон.</summary>
        /// <param name="isSquare">Оставить только квадрат посередине.</param>
        /// <returns>JPEG или null, если это не картинка.</returns>
        public static async Task<Stream> ShrinkAsync(StorageFile file, bool isSquare = false)
        {
            try
            {
                using (var source = await file.OpenReadAsync())
                {
                    var decoder = await BitmapDecoder.CreateAsync(source);
                    var scale = Math.Min(1.0, isSquare ? (double)MaxOwnSide / Math.Min(decoder.PixelWidth, decoder.PixelHeight)
                        : (double)MaxPhotoSide / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
                    var transform = new BitmapTransform
                    {
                        ScaledWidth = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * scale)),
                        ScaledHeight = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * scale)),
                        InterpolationMode = BitmapInterpolationMode.Fant,
                    };
                    var side = Math.Min(transform.ScaledWidth, transform.ScaledHeight);
                    if (isSquare)
                        transform.Bounds = new BitmapBounds { X = (transform.ScaledWidth - side) / 2, Y = (transform.ScaledHeight - side) / 2, Width = side, Height = side };
                    var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
                        ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
                    // После поворота на бок ширина и высота меняются местами.
                    var isTurned = decoder.OrientedPixelWidth != decoder.PixelWidth;
                    var width = isSquare ? side : isTurned ? transform.ScaledHeight : transform.ScaledWidth;
                    var height = isSquare ? side : isTurned ? transform.ScaledWidth : transform.ScaledHeight;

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
