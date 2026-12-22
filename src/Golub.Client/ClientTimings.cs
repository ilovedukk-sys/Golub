using System;

namespace Golub.Client
{
    /// <summary>Интервалы. В тестах они короче.</summary>
    internal sealed class ClientTimings
    {
        /// <summary>Сколько ждать пропущенное обновление: сервер мог просто поменять их местами.</summary>
        public TimeSpan Gap = TimeSpan.FromSeconds(0.5);

        /// <summary>Первая пауза после неудачного запроса; дальше она удваивается.</summary>
        public TimeSpan Retry = TimeSpan.FromSeconds(1);
        public TimeSpan MaxRetry = TimeSpan.FromMinutes(1);

        /// <summary>Если обновлений нет так долго, нужно проверить, не потерялись ли они.</summary>
        public TimeSpan Idle = TimeSpan.FromMinutes(15);

        /// <summary>За это время изменения копятся, чтобы реже писать на диск.</summary>
        public TimeSpan Flush = TimeSpan.FromSeconds(1);

        /// <summary>Длина секунды в паузах, которые назначает сервер.</summary>
        public TimeSpan Second = TimeSpan.FromSeconds(1);

        public TimeSpan Seconds(int count)
        {
            return TimeSpan.FromTicks(Second.Ticks * Math.Max(1, count));
        }
    }
}
