using System.Collections.Generic;

namespace Strizh.YouTube
{
    /// <summary>
    /// Клиенты, которым YouTube отдаёт прямые ссылки на H.264 и AAC без токенов и JavaScript. Если один перестал работать,
    /// приложение берёт следующего. Проверено в декабре 2026 года.
    /// </summary>
    internal sealed class PlayerClient
    {
        public static readonly PlayerClient[] All =
        {
            new PlayerClient("VISIONOS", 101, "1.02",
                "Mozilla/5.0 (Macintosh; Intel Mac OS X 15_7_3) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15",
                "Apple", "RealityDevice17,1", "visionOS", "26.5.23O471"),
            // Ему доступны и детские видео.
            new PlayerClient("IOS_PRODUCER", 92, "0.147.945",
                "com.google.ios.youtubeproducer/0.147.945 (iPhone16,2; U; CPU iOS 18_3_2 like Mac OS X;)",
                "Apple", "iPhone16,2", "iPhone", "18.3.2.22D82"),
        };

        private readonly string _maker, _model, _system, _systemVersion;

        private PlayerClient(string name, int number, string version, string userAgent, string maker, string model, string system, string systemVersion)
        {
            Name = name;
            Number = number;
            Version = version;
            UserAgent = userAgent;
            _maker = maker;
            _model = model;
            _system = system;
            _systemVersion = systemVersion;
        }

        public string Name { get; }

        public int Number { get; }

        public string Version { get; }

        public string UserAgent { get; }

        public Dictionary<string, object> Describe(string language, string region, string visitor)
        {
            return Json.Map("clientName", Name, "clientVersion", Version, "deviceMake", _maker, "deviceModel", _model, "osName", _system,
                "osVersion", _systemVersion, "userAgent", UserAgent, "hl", language, "gl", region, "visitorData", visitor);
        }
    }
}
