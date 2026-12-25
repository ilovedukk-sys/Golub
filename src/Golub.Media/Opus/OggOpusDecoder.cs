using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Golub.Media
{
    /// <summary>Раскодирует короткую запись Ogg Opus целиком. Длинные читайте по частям: <see cref="OggOpusReader"/>.</summary>
    public static class OggOpusDecoder
    {
        /// <summary>Раскодирует запись в фоновом потоке.</summary>
        /// <param name="data">Файл целиком. Пока запись раскодируется, менять его нельзя.</param>
        /// <param name="options">null — настройки по умолчанию.</param>
        /// <param name="cancellation">Отмена срабатывает и посреди работы.</param>
        /// <exception cref="MediaFormatException">Файл повреждён, слишком длинный, или это не Ogg Opus.</exception>
        public static Task<PcmSound> DecodeAsync(byte[] data, OggOpusOptions options = null, CancellationToken cancellation = default(CancellationToken))
        {
            return Task.Run(() => Decode(data, options, cancellation), cancellation);
        }

        /// <summary>То же, но сразу, в вызвавшем потоке. В главном потоке приложение на это время замрёт.</summary>
        /// <param name="data">Файл целиком.</param>
        /// <param name="options">null — настройки по умолчанию.</param>
        /// <param name="cancellation">Отмена срабатывает и посреди работы.</param>
        /// <exception cref="MediaFormatException">Файл повреждён, слишком длинный, или это не Ogg Opus.</exception>
        public static PcmSound Decode(byte[] data, OggOpusOptions options = null, CancellationToken cancellation = default(CancellationToken))
        {
            if (data == null)
                throw new ArgumentNullException(nameof(data));
            options = options ?? new OggOpusOptions();
            var reader = new OggOpusReader(new MemoryStream(data), options);
            try
            {
                return new PcmSound(reader.Channels, reader.ReadAll(options.MaxDuration, cancellation));
            }
            catch (OutOfMemoryException e)
            {
                throw new MediaFormatException(MediaError.TooLarge, "Not enough memory to decode the recording.", e);
            }
        }
    }
}
