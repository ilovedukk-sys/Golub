using System;
using Concentus.Enums;
using Concentus.Structs;

namespace Golub.Calls
{
    /// <summary>Сжимает свой голос и раскладывает его по пакетам RTP.</summary>
    internal sealed class VoiceSender
    {
        /// <summary>Частота, на которой кодируется голос.</summary>
        public const int Rate = 16000;

        // Реже пакеты — меньше работы телефону, но больше задержка.
        private const int FrameMilliseconds = 40;
        private const int FrameSize = Rate / 1000 * FrameMilliseconds;
        private const int ClockPerFrame = 48 * FrameMilliseconds;
        private const int Bitrate = 24000;
        private const int Complexity = 2;
        private const int ExpectedLoss = 5;
        private const int HeaderSize = 12;
        private const int MaxPacket = 1275;

        private readonly OpusEncoder _encoder;
        private readonly short[] _frame = new short[FrameSize];
        private readonly byte[] _packet = new byte[MaxPacket];
        private readonly uint _source;
        private int _filled;
        private ushort _sequence;
        private uint _time;

        public VoiceSender(uint source, int firstSequence, uint firstTime)
        {
            _source = source;
            _sequence = (ushort)firstSequence;
            _time = firstTime;
            _encoder = OpusEncoder.Create(Rate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
            _encoder.Bitrate = Bitrate;
            _encoder.Complexity = Complexity;
            _encoder.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;
            _encoder.UseInbandFEC = true; // потерянный пакет собеседник восстановит из следующего
            _encoder.PacketLossPercent = ExpectedLoss;
        }

        /// <param name="payloadType">Под каким номером собеседник ждёт Opus.</param>
        /// <param name="send">Получает каждый готовый пакет.</param>
        public void Add(short[] samples, int payloadType, Action<byte[]> send)
        {
            for (var from = 0; from < samples.Length;)
            {
                var count = Math.Min(FrameSize - _filled, samples.Length - from);
                Array.Copy(samples, from, _frame, _filled, count);
                from += count;
                _filled += count;
                if (_filled < FrameSize)
                    return;
                _filled = 0;
                var length = _encoder.Encode(_frame, 0, FrameSize, _packet, 0, _packet.Length);
                var packet = new byte[HeaderSize + length];
                packet[0] = 0x80;
                packet[1] = (byte)payloadType;
                Bits.Write16(packet, 2, _sequence++);
                Bits.Write32(packet, 4, _time);
                Bits.Write32(packet, 8, _source);
                Array.Copy(_packet, 0, packet, HeaderSize, length);
                _time += ClockPerFrame;
                send(packet);
            }
        }

        /// <summary>Микрофон был выключен: время шло, а пакетов не было.</summary>
        public void Skip(TimeSpan pause)
        {
            _filled = 0;
            _time += (uint)(pause.TotalMilliseconds * 48);
        }
    }
}
