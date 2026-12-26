using System;
using System.Diagnostics;
using Windows.UI.Xaml.Media;

namespace Strizh.App
{
    /// <summary>Замеры просмотра: как быстро началось, сколько раз остановилось и не отстаёт ли от часов.</summary>
    internal sealed class Measurements
    {
        private readonly Stopwatch _opening = new Stopwatch();
        private readonly Stopwatch _waiting = new Stopwatch();
        private readonly Stopwatch _playing = new Stopwatch();
        private TimeSpan _answer;
        private TimeSpan _opened;
        private TimeSpan _origin; // место на экране, от которого идёт сравнение с часами
        private TimeSpan _shown;
        private TimeSpan _watched;
        private bool _hasOrigin;
        private bool _isExpected; // остановка после перемотки или запуска — не сбой
        private int _stops;

        public bool IsOpened { get; private set; }

        public void Open()
        {
            _opening.Restart();
            _waiting.Reset();
            _watched += _playing.Elapsed;
            _playing.Reset();
            _answer = _opened = TimeSpan.Zero;
            _stops = 0;
            _hasOrigin = false;
            _isExpected = true;
            IsOpened = false;
        }

        public void Answered()
        {
            _answer = _opening.Elapsed;
        }

        public void Opened()
        {
            _opened = _opening.Elapsed;
            IsOpened = true;
        }

        public void Seek()
        {
            _isExpected = true;
            Forget();
        }

        public void Stop()
        {
            Forget();
            _waiting.Stop();
        }

        public void Change(MediaElementState state)
        {
            if (state == MediaElementState.Playing)
            {
                _isExpected = false;
                _waiting.Stop();
                return;
            }
            Forget();
            if (state == MediaElementState.Buffering && IsOpened && !_isExpected)
            {
                _stops++;
                _waiting.Start();
            }
        }

        /// <summary>Вызывается, пока видео идёт.</summary>
        public void Play(TimeSpan position)
        {
            if (!_hasOrigin)
            {
                _hasOrigin = true;
                _origin = position;
                _playing.Start();
            }
            _shown = position - _origin;
        }

        // После остановки сравнение начинается заново, а просмотренное остаётся.
        private void Forget()
        {
            _watched += _playing.Elapsed;
            _playing.Reset();
            _shown = TimeSpan.Zero;
            _hasOrigin = false;
        }

        public string Describe()
        {
            return (_answer > TimeSpan.Zero ? "ответ YouTube " + _answer.TotalSeconds.ToString("0.0") + " с, " : "") + "начало через " + _opened.TotalSeconds.ToString("0.0") + " с"
                + "\nпросмотрено " + PlayerPage.Clock(_watched + _playing.Elapsed) + ", остановок " + _stops + " на " + _waiting.Elapsed.TotalSeconds.ToString("0.0") + " с"
                + "\nподряд идёт " + PlayerPage.Clock(_playing.Elapsed) + ", расхождение с часами " + (_shown - _playing.Elapsed).TotalSeconds.ToString("+0.0;-0.0;0.0") + " с";
        }
    }
}
