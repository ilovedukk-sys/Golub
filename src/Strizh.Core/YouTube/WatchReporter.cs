using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace Strizh.YouTube
{
    /// <summary>
    /// Рассказывает YouTube, что смотрят, — только то, что действительно показано на экране. Из этого складывается лента. Не дошло
    /// сообщение — не беда: оно важно не настолько, чтобы мешать просмотру.
    /// </summary>
    public sealed class WatchReporter
    {
        private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

        // Если место на экране прыгнуло дальше, чем могло уйти само, значит, видео перемотали.
        private static readonly TimeSpan MaxStep = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

        private readonly YouTubeClient _client;
        private readonly Video _video;
        private readonly string _playback;
        private Task _last = Task.FromResult(true);
        private TimeSpan _start;
        private TimeSpan _end;
        private bool _isStarted;

        public WatchReporter(YouTubeClient client, Video video)
        {
            _client = client;
            _video = video;
            var random = new Random();
            var name = new char[16];
            for (var i = 0; i < name.Length; i++)
                name[i] = Letters[random.Next(Letters.Length)];
            _playback = new string(name);
        }

        /// <summary>Сколько сообщений дошло.</summary>
        public int Sent { get; private set; }

        /// <summary>Вызывается примерно раз в секунду, пока видео идёт.</summary>
        public void Show(TimeSpan position)
        {
            if (!_isStarted)
            {
                _isStarted = true;
                _start = _end = position;
                Send(_video.PlaybackUrl, "");
                return;
            }
            if (position < _end || position - _end > MaxStep)
            {
                Flush(false);
                _start = position;
            }
            _end = position;
            if (_end - _start >= Interval)
                Flush(false);
        }

        /// <summary>Просмотр окончен.</summary>
        public Task FinishAsync()
        {
            if (_isStarted)
                Flush(true);
            return _last;
        }

        private void Flush(bool isFinal)
        {
            if (_end > _start)
                Send(_video.WatchtimeUrl, "&cmt=" + Seconds(_end) + "&st=" + Seconds(_start) + "&et=" + Seconds(_end) + (isFinal ? "&final=1" : ""));
            _start = _end;
        }

        private void Send(string address, string parameters)
        {
            if (address != null)
                _last = SendAsync(_last, address + (address.IndexOf('?') < 0 ? "?" : "&") + "ver=2&c=WEB&cpn=" + _playback + parameters);
        }

        private async Task SendAsync(Task previous, string address)
        {
            await previous.ConfigureAwait(false); // по порядку: сначала начало просмотра
            try
            {
                await _client.ReportAsync(address, CancellationToken.None).ConfigureAwait(false);
                Sent++;
            }
            catch (Exception)
            {
            }
        }

        private static string Seconds(TimeSpan time)
        {
            return time.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }
}
