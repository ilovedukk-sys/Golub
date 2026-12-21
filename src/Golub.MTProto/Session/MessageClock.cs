using System;

namespace Golub.MTProto
{
    /// <summary>Выдаёт идентификаторы сообщений: время сервера * 2^32, строго по возрастанию, кратно четырём.</summary>
    internal sealed class MessageClock
    {
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private readonly Func<DateTime> _utcNow;
        private long _last;

        public MessageClock(int offset, Func<DateTime> utcNow)
        {
            Offset = offset;
            _utcNow = utcNow;
        }

        /// <summary>На сколько секунд часы сервера опережают часы телефона.</summary>
        public int Offset { get; private set; }

        public long Next()
        {
            var ticks = (_utcNow() - Epoch).Ticks + Offset * TimeSpan.TicksPerSecond;
            var seconds = ticks / TimeSpan.TicksPerSecond;
            var fraction = (ticks % TimeSpan.TicksPerSecond << 32) / TimeSpan.TicksPerSecond;
            var id = (seconds << 32 | fraction) & ~3L;
            _last = Math.Max(id, _last + 4);
            return _last;
        }

        /// <summary>
        /// Сервер не присылает сообщения из будущего. Если время сообщения больше нашего, наши часы отстают.
        /// </summary>
        public void Observe(long serverMessageId)
        {
            var offset = OffsetTo(serverMessageId >> 32);
            if (offset > Offset)
                Offset = offset;
        }

        /// <summary>Ставит время сервера. После перевода назад нужна новая сессия: идентификаторы станут меньше.</summary>
        public void Set(long serverSeconds)
        {
            Offset = OffsetTo(serverSeconds);
            _last = 0;
        }

        private int OffsetTo(long serverSeconds)
        {
            return (int)(serverSeconds - (_utcNow() - Epoch).Ticks / TimeSpan.TicksPerSecond);
        }
    }
}
