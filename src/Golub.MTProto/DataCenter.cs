namespace Golub.MTProto
{
    /// <summary>Адрес дата-центра Telegram.</summary>
    public sealed class DataCenter
    {
        public DataCenter(int id, string host, int port = 443, bool isTest = false)
        {
            Id = id;
            Host = host;
            Port = port;
            IsTest = isTest;
        }

        public int Id { get; }
        public string Host { get; }
        public int Port { get; }
        public bool IsTest { get; }

        /// <summary>Начальные адреса (из TDLib, ConnectionCreator.cpp). Свежие сервер присылает в help.getConfig.</summary>
        public static DataCenter[] Defaults(bool isTest)
        {
            return isTest
                ? new[]
                {
                    new DataCenter(1, "149.154.175.10", isTest: true),
                    new DataCenter(2, "149.154.167.40", isTest: true),
                    new DataCenter(3, "149.154.175.117", isTest: true),
                }
                : new[]
                {
                    new DataCenter(1, "149.154.175.50"),
                    new DataCenter(2, "149.154.167.51"),
                    new DataCenter(3, "149.154.175.100"),
                    new DataCenter(4, "149.154.167.91"),
                    new DataCenter(5, "149.154.171.5"),
                };
        }
    }
}
