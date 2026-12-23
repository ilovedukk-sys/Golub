using System;
using System.Threading;
using System.Threading.Tasks;
using Golub.Calls;
using Golub.Screens;
using Windows.Media.Devices;
using Windows.Phone.Media.Devices;

namespace Golub.App
{
    /// <summary>Микрофон, динамик и сеть для разговора.</summary>
    internal sealed class PhoneCallDevice : ICallDevice
    {
        private const int CaptureBuffer = 200;
        private const int RenderBuffer = 100;

        public IUdpSocket OpenSocket()
        {
            return new PhoneUdpSocket();
        }

        public async Task<IDisposable> StartAudioAsync(CallSession session)
        {
            var speaker = await Wasapi.OpenAsync(MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Communications), RenderBuffer);
            var microphone = await Wasapi.OpenAsync(MediaDevice.GetDefaultAudioCaptureId(AudioDeviceRole.Communications), CaptureBuffer);
            return new Pump(session, speaker, microphone);
        }

        public void SetSpeaker(bool isOn)
        {
            AudioRoutingManager.GetDefault().SetAudioEndpoint(isOn ? AudioRoutingEndpoint.Speakerphone : AudioRoutingEndpoint.Earpiece);
        }

        /// <summary>Перекачивает звук: из микрофона в разговор и из разговора в динамик.</summary>
        private sealed class Pump : IDisposable
        {
            private const int Interval = 10;

            private readonly ManualResetEvent _stop = new ManualResetEvent(false);
            private readonly CallSession _session;
            private readonly AudioStream _speaker;
            private readonly AudioStream _microphone;

            public Pump(CallSession session, AudioStream speaker, AudioStream microphone)
            {
                _session = session;
                _speaker = speaker;
                _microphone = microphone;
                Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            private void Run()
            {
                try
                {
                    var render = _speaker.GetService<IAudioRenderClient>();
                    var capture = _microphone.GetService<IAudioCaptureClient>();
                    var size = (int)_speaker.Client.GetBufferSize();
                    var sound = new short[size];
                    var voice = new short[_microphone.Client.GetBufferSize()];
                    Play(render, sound, size); // начинать нужно с полным буфером
                    _speaker.Client.Start();
                    _microphone.Client.Start();
                    while (!_stop.WaitOne(Interval))
                    {
                        Record(capture, voice);
                        Play(render, sound, size - (int)_speaker.Client.GetCurrentPadding());
                    }
                    _microphone.Client.Stop();
                    _speaker.Client.Stop();
                }
                catch (Exception)
                {
                    // Звук забрал обычный телефонный звонок, или отключили наушники. Разговор идёт, но молча.
                }
            }

            private void Record(IAudioCaptureClient capture, short[] voice)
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
                        _microphone.Read(data, voice, count);
                    capture.ReleaseBuffer(frames);
                    _session.Capture(voice, count, _microphone.Rate);
                }
            }

            private void Play(IAudioRenderClient render, short[] sound, int frames)
            {
                if (frames <= 0)
                    return;
                _session.Play(sound, frames, _speaker.Rate);
                var data = render.GetBuffer((uint)frames);
                _speaker.Write(sound, data, frames);
                render.ReleaseBuffer((uint)frames, 0);
            }

            public void Dispose()
            {
                _stop.Set();
            }
        }
    }
}
