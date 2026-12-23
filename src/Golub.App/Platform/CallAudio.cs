using System;
using System.Threading;
using System.Threading.Tasks;
using Golub.Calls;

namespace Golub.App
{
    /// <summary>
    /// Звук разговора: из микрофона в разговор и из разговора в динамик. Микрофоном и динамиком целиком занимается один
    /// фоновый поток: система привязывает их к потоку, в котором они созданы.
    /// </summary>
    internal sealed class CallAudio : IDisposable
    {
        private const int CaptureBuffer = 200;
        private const int RenderBuffer = 100;
        private const int Interval = 10;

        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private readonly TaskCompletionSource<bool> _started = new TaskCompletionSource<bool>();
        private readonly CallSession _session;
        private readonly Action<Exception> _failed;

        private CallAudio(CallSession session, Action<Exception> failed)
        {
            _session = session;
            _failed = failed;
        }

        /// <summary>Включает звук. Вызывать в потоке интерфейса.</summary>
        /// <param name="failed">Звук прервался посреди разговора. Вызывается в фоновом потоке.</param>
        /// <exception cref="Exception">Микрофон или динамик не включился.</exception>
        public static async Task<CallAudio> StartAsync(CallSession session, string speaker, string microphone, Action<Exception> failed)
        {
            var speakerPointer = await RequestAsync(speaker, "speaker");
            var microphonePointer = await RequestAsync(microphone, "microphone");
            var audio = new CallAudio(session, failed);
            var ignored = Task.Factory.StartNew(() => audio.Run(speakerPointer, microphonePointer), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            await audio._started.Task;
            return audio;
        }

        private static async Task<IntPtr> RequestAsync(string device, string name)
        {
            try
            {
                return await Wasapi.RequestAsync(device);
            }
            catch (Exception e)
            {
                throw Explain(name + ", access", e);
            }
        }

        // На телефоне отладчика нет: пусть по сообщению будет видно, на каком шаге не вышло.
        private static Exception Explain(string step, Exception e)
        {
            return new InvalidOperationException("[" + step + "] " + e.Message + " 0x" + e.HResult.ToString("X8"), e);
        }

        private void Run(IntPtr speakerPointer, IntPtr microphonePointer)
        {
            var step = "speaker";
            AudioStream speaker = null, microphone = null;
            try
            {
                speaker = Wasapi.Open(speakerPointer, RenderBuffer);
                step = "microphone";
                microphone = Wasapi.Open(microphonePointer, CaptureBuffer);
                step = "start";
                var render = speaker.GetService<IAudioRenderClient>();
                var capture = microphone.GetService<IAudioCaptureClient>();
                var size = (int)speaker.Client.GetBufferSize();
                var sound = new short[size];
                var voice = new short[microphone.Client.GetBufferSize()];
                Play(speaker, render, sound, size); // начинать нужно с полным буфером
                speaker.Client.Start();
                microphone.Client.Start();
                _started.TrySetResult(true);
                step = "talk";
                while (!_stop.WaitOne(Interval))
                {
                    Record(microphone, capture, voice);
                    Play(speaker, render, sound, size - (int)speaker.Client.GetCurrentPadding());
                }
                microphone.Client.Stop();
                speaker.Client.Stop();
            }
            catch (Exception e)
            {
                // Если звук уже шёл, его мог забрать обычный телефонный звонок, или отключили наушники.
                if (!_started.TrySetException(Explain(step, e)))
                    _failed(Explain(step, e));
            }
            finally
            {
                speaker?.Close();
                microphone?.Close();
            }
        }

        private void Record(AudioStream microphone, IAudioCaptureClient capture, short[] voice)
        {
            while (capture.GetNextPacketSize() > 0)
            {
                IntPtr data;
                uint frames, flags;
                ulong position, time;
                capture.GetBuffer(out data, out frames, out flags, out position, out time);
                var count = Math.Min((int)frames, voice.Length);
                if ((flags & Wasapi.SilentFlag) != 0)
                    Array.Clear(voice, 0, count);
                else
                    microphone.Read(data, voice, count);
                capture.ReleaseBuffer(frames);
                _session.Capture(voice, count, microphone.Rate);
            }
        }

        private void Play(AudioStream speaker, IAudioRenderClient render, short[] sound, int frames)
        {
            if (frames <= 0)
                return;
            _session.Play(sound, frames, speaker.Rate);
            var data = render.GetBuffer((uint)frames);
            speaker.Write(sound, data, frames);
            render.ReleaseBuffer((uint)frames, 0);
        }

        public void Dispose()
        {
            _stop.Set();
        }
    }
}
