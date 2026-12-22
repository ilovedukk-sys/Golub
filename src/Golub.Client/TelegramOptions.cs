using Golub.MTProto;

namespace Golub.Client
{
    public sealed class TelegramOptions
    {
        /// <summary>Сведения о приложении и платформенные части. Поле Store клиент заполняет сам.</summary>
        public ClientOptions Connection;

        /// <summary>Выдаётся на my.telegram.org вместе с api_id.</summary>
        public string ApiHash;

        /// <summary>Папка для кэша: переписка, имена, счётчики обновлений.</summary>
        public IStorage Cache;

        /// <summary>
        /// Папка для ключей. Они дают полный доступ к аккаунту, поэтому это хранилище обязано шифровать файлы
        /// или закрывать их от других программ.
        /// </summary>
        public IStorage Secrets;

        internal ClientTimings Timings = new ClientTimings();
    }
}
