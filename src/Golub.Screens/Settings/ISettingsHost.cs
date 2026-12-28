using System.Collections.Generic;
using System.Threading.Tasks;
using Golub.Client;

namespace Golub.Screens
{
    /// <summary>О чём спросить пользователя.</summary>
    public sealed class TextQuestion
    {
        public string Title { get; internal set; }

        /// <summary>Что уже стоит в поле.</summary>
        public string Value { get; internal set; } = "";

        /// <summary>Подсказка под полем или null.</summary>
        public string Note { get; internal set; }

        /// <summary>0 — без ограничения.</summary>
        public int MaxLength { get; internal set; }

        public bool IsPassword { get; internal set; }

        /// <summary>Номер телефона, код или дата: удобнее цифровая клавиатура.</summary>
        public bool IsNumber { get; internal set; }

        /// <summary>Адрес или ключ: клавиатура не должна исправлять слова и ставить заглавные буквы.</summary>
        public bool IsAddress { get; internal set; }
    }

    /// <summary>Место на карте.</summary>
    public sealed class Place
    {
        public Place(double latitude, double longitude)
        {
            Latitude = latitude;
            Longitude = longitude;
        }

        public double Latitude { get; }
        public double Longitude { get; }
    }

    /// <summary>Вопросы пользователю и переходы между страницами: их устраивает приложение.</summary>
    public interface ISettingsHost
    {
        /// <returns>null — передумал.</returns>
        Task<string> AskTextAsync(TextQuestion question);

        /// <param name="selected">Что выбрано сейчас; -1 — ничего.</param>
        /// <returns>Номер варианта; -1 — передумал.</returns>
        Task<int> ChooseAsync(string title, IReadOnlyList<string> options, int selected);

        /// <returns>Номера отмеченных; null — передумал.</returns>
        Task<IReadOnlyList<int>> ChooseManyAsync(string title, IReadOnlyList<string> options, IReadOnlyList<int> selected);

        /// <param name="action">Надпись на кнопке согласия.</param>
        Task<bool> ConfirmAsync(string title, string text, string action);

        Task TellAsync(string text);

        /// <returns>Где сейчас телефон; null — узнать не удалось или это запрещено в его настройках.</returns>
        Task<Place> FindPlaceAsync();

        /// <summary>Показывает текст так, чтобы его можно было выделить и скопировать: сама программа этого не может.</summary>
        Task ShowTextAsync(string text);

        void Open(SettingsSection section);

        /// <summary>Возвращает на предыдущую страницу.</summary>
        void Close();

        void OpenLink(string address);

        /// <summary>Открывает переписку.</summary>
        void OpenChat(PeerId chat);

        /// <summary>Предлагает выбрать новое фото профиля. Приложение поставит его само: на время выбора система его сворачивает.</summary>
        void PickPhoto();

        IPhoneSettings Phone { get; }
    }

    /// <summary>Настройки, которые хранятся только в этом телефоне.</summary>
    public interface IPhoneSettings
    {
        bool IsCheckOn { get; }

        /// <returns>false — телефон не разрешил работать в фоне.</returns>
        Task<bool> SetCheckAsync(bool isOn);

        /// <summary>Чем закончилась последняя фоновая проверка.</summary>
        string CheckReport { get; }

        /// <summary>Размер текста сообщений: номер из <see cref="ChatSettings.TextSizes"/>.</summary>
        int TextSize { get; set; }

        /// <summary>Загружать фото и через мобильную сеть.</summary>
        bool LoadsPhotosAnywhere { get; set; }

        /// <summary>«ru», «en» или null — как в телефоне.</summary>
        string Language { get; set; }

        string Version { get; }

        void OpenSpeedTest();
    }
}
