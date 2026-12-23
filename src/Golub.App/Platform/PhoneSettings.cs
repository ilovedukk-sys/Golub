using System;
using System.Threading.Tasks;
using Golub.Screens;
using Windows.ApplicationModel;
using Windows.Foundation.Collections;
using Windows.Networking.Connectivity;
using Windows.Storage;

namespace Golub.App
{
    /// <summary>Настройки, которые хранятся только в этом телефоне.</summary>
    internal sealed class PhoneSettings : IPhoneSettings
    {
        private const string TextSizeKey = "textSize";
        private const string PhotosKey = "noMobilePhotos";
        private const int NormalSize = 1;

        public static readonly PhoneSettings Current = new PhoneSettings();

        private static IPropertySet Values
        {
            get { return ApplicationData.Current.LocalSettings.Values; }
        }

        public bool IsCheckOn
        {
            get { return BackgroundCheck.IsEnabled; }
        }

        public async Task<bool> SetCheckAsync(bool isOn)
        {
            BackgroundCheck.IsEnabled = isOn;
            return await BackgroundCheck.UpdateAsync();
        }

        public string CheckReport
        {
            get
            {
                var report = Golub.App.CheckReport.Read();
                return IsCheckOn ? Texts.CheckNote + "\n" + Texts.LastCheck(report.Time, report.Error, DateTime.Now) : Texts.CheckNote;
            }
        }

        public int TextSize
        {
            get { return Values[TextSizeKey] as int? ?? NormalSize; }
            set { Values[TextSizeKey] = value; }
        }

        /// <summary>Размер текста сообщений в точках разметки.</summary>
        public double FontSize
        {
            get { return ChatSettings.TextSizes[TextSize]; }
        }

        public bool LoadsPhotosAnywhere
        {
            get { return Values[PhotosKey] as bool? != true; }
            set { Values[PhotosKey] = !value; }
        }

        /// <summary>Фото можно загружать сразу, не дожидаясь нажатия.</summary>
        public bool LoadsPhotosNow
        {
            get { return LoadsPhotosAnywhere || !IsMobile(); }
        }

        public string Language
        {
            get { return PhoneOptions.ChosenLanguage; }
            set
            {
                PhoneOptions.ChosenLanguage = value;
                Texts.IsRussian = PhoneOptions.Language == "ru";
                App.ShowStart(); // страницы, которые уже открыты, остались бы на прежнем языке
            }
        }

        public string Version
        {
            get
            {
                var version = Package.Current.Id.Version;
                return version.Major + "." + version.Minor + "." + version.Revision;
            }
        }

        public void OpenSpeedTest()
        {
            App.Frame.Navigate(typeof(SpeedPage));
        }

        private static bool IsMobile()
        {
            try
            {
                return NetworkInformation.GetInternetConnectionProfile()?.IsWwanConnectionProfile == true;
            }
            catch (Exception)
            {
                return false; // система иногда не может ответить в момент переключения
            }
        }
    }
}
