using System;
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
        public IUdpSocket OpenSocket()
        {
            return new PhoneUdpSocket();
        }

        public async Task<IDisposable> StartAudioAsync(CallSession session, Action<Exception> failed)
        {
            return await CallAudio.StartAsync(session, MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Communications),
                MediaDevice.GetDefaultAudioCaptureId(AudioDeviceRole.Communications), failed);
        }

        public void SetSpeaker(bool isOn)
        {
            AudioRoutingManager.GetDefault().SetAudioEndpoint(isOn ? AudioRoutingEndpoint.Speakerphone : AudioRoutingEndpoint.Earpiece);
        }
    }
}
