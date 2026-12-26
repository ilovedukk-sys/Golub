using System;
using System.Net.Http;
using System.Threading.Tasks;
using Golub.Tls;
using Strizh.Google;
using Strizh.YouTube;
using Windows.System.UserProfile;

namespace Strizh.App
{
    /// <summary>Всё, что в приложении одно: соединения, сеанс YouTube и аккаунт Google.</summary>
    internal static class Services
    {
        private static readonly SecretFile SessionFile = new SecretFile("session");
        private static readonly SecretFile AccountFile = new SecretFile("account");
        private static volatile bool _isChanged;

        /// <summary>Система не знает нынешних сертификатов Google, поэтому все соединения, даже за картинками, идут через Golub.Tls.</summary>
        public static HttpClient Http { get; } = new HttpClient(new TlsHttpHandler(PhoneTls.Platform));

        public static YouTubeClient YouTube { get; private set; }

        /// <summary>null, если приложение собрано без ключа Google.</summary>
        public static GoogleAccount Google { get; private set; }

        public static async Task StartAsync()
        {
            if (YouTube != null)
                return;
            var session = YouTubeSession.Load(await SessionFile.ReadAsync());
            session.Changed += () => _isChanged = true;
            var language = GlobalizationPreferences.Languages[0].Split('-')[0];
            YouTube = new YouTubeClient(Http, session, language, GlobalizationPreferences.HomeGeographicRegion);
            if (GoogleKey.Id.Length > 0)
                Google = new GoogleAccount(Http, GoogleKey.Id, GoogleKey.Secret, await AccountFile.ReadAsync());
        }

        /// <summary>Сохраняет сеанс, если он изменился. Ошибка записи не повод закрываться: в худшем случае лента начнётся заново.</summary>
        public static async Task SaveAsync()
        {
            if (!_isChanged)
                return;
            _isChanged = false;
            try
            {
                await SessionFile.WriteAsync(YouTube.Session.Save());
            }
            catch (Exception)
            {
                _isChanged = true;
            }
        }

        /// <summary>Сохраняет вход в Google или забывает его после выхода.</summary>
        public static Task SaveAccountAsync()
        {
            return AccountFile.WriteAsync(Google.RefreshToken);
        }
    }
}
