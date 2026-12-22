using System;
using System.Diagnostics;
using Windows.Foundation.Collections;
using Windows.Storage;
using Windows.System;

namespace Golub.App
{
    /// <summary>
    /// Как прошла последняя фоновая проверка. Увидеть её иначе нельзя: задача работает, когда приложение закрыто,
    /// а если ей не хватит памяти, система просто остановит её.
    /// </summary>
    internal sealed class CheckReport
    {
        private const string TimeKey = "checkTime";
        private const string ErrorKey = "checkError";
        private const string SecondsKey = "checkSeconds";
        private const string MemoryKey = "checkMemory";
        private const string LimitKey = "checkMemoryLimit";
        private const string Unfinished = "?";

        private static readonly DateTime UnixStart = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static IPropertySet Settings
        {
            get { return ApplicationData.Current.LocalSettings.Values; }
        }

        /// <summary>Секунды с 1970 года; 0 — проверок ещё не было.</summary>
        public int Time { get; private set; }

        /// <summary>null — всё получилось, пустая строка — система остановила задачу на полпути.</summary>
        public string Error { get; private set; }

        public double Seconds { get; private set; }
        public int MemoryMegabytes { get; private set; }
        public int LimitMegabytes { get; private set; }

        public static CheckReport Read()
        {
            var error = Settings[ErrorKey] as string;
            return new CheckReport
            {
                Time = Settings[TimeKey] as int? ?? 0,
                Error = error == Unfinished ? "" : error,
                Seconds = Settings[SecondsKey] as double? ?? 0,
                MemoryMegabytes = Settings[MemoryKey] as int? ?? 0,
                LimitMegabytes = Settings[LimitKey] as int? ?? 0,
            };
        }

        public static void Start()
        {
            Settings[TimeKey] = (int)(DateTime.UtcNow - UnixStart).TotalSeconds;
            Settings[ErrorKey] = Unfinished;
        }

        public static void Finish(Stopwatch watch, string error)
        {
            Settings[ErrorKey] = error;
            Settings[SecondsKey] = watch.Elapsed.TotalSeconds;
            Settings[MemoryKey] = (int)(MemoryManager.AppMemoryUsage / 1048576);
            Settings[LimitKey] = (int)(MemoryManager.AppMemoryUsageLimit / 1048576);
        }
    }
}
