using System;
using System.IO;
using System.Text;
using System.Threading;
using Concentus.Enums;
using Concentus.Structs;

namespace Golub.Screens
{
    /// <summary>Готовое голосовое сообщение.</summary>
    public sealed class VoiceRecording
    {
        internal VoiceRecording(byte[] content, int seconds, byte[] waveform)
        {
            Content = content;
            Seconds = seconds;
            Waveform = waveform;
        }

        /// <summary>Файл Ogg Opus.</summary>
        public byte[] Content { get; }

        public int Seconds { get; }

        /// <summary>Рисунок громкости в том виде, в каком его хранит Telegram.</summary>
        public byte[] Waveform { get; }
    }

    /// <summary>Делает из записи с микрофона голосовое сообщение.</summary>
    public static class VoiceWriter
    {
        private const int Rate = 16000;
        private const int FullRate = 48000;
        private const int FrameSize = Rate / 50; // 20 мс
        private const int PacketsInPage = 50;
        private const int MaxPacket = 1275;

        // Речь при таком потоке разборчива, а более тщательный подбор телефону не по силам.
        private const int Bitrate = 24000;
        private const int Complexity = 3;

        /// <param name="wave">Файл WAV с несжатым звуком: 16 бит, один или два канала.</param>
        /// <exception cref="FormatException">Это не такой файл или в нём нет звука.</exception>
        public static VoiceRecording Encode(byte[] wave, CancellationToken cancellation)
        {
            int rate;
            var samples = Resample(ReadWave(wave, out rate), rate);
            if (samples.Length < FrameSize)
                throw new FormatException("Запись пуста");
            return new VoiceRecording(Encode(samples, cancellation), Math.Max(1, (samples.Length + Rate / 2) / Rate), Waveform.Of(samples));
        }

        private static byte[] Encode(short[] samples, CancellationToken cancellation)
        {
            var encoder = OpusEncoder.Create(Rate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
            encoder.Bitrate = Bitrate;
            encoder.Complexity = Complexity;
            encoder.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;
            var scale = FullRate / Rate;
            var delay = encoder.Lookahead;

            var file = new OggWriter(samples.Length);
            WriteHead(file, delay * scale);
            var frame = new short[FrameSize];
            var packet = new byte[MaxPacket];
            var frames = (samples.Length + delay + FrameSize - 1) / FrameSize;
            for (var i = 0; i < frames; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                Array.Clear(frame, 0, FrameSize);
                var from = i * FrameSize;
                if (from < samples.Length)
                    Array.Copy(samples, from, frame, 0, Math.Min(FrameSize, samples.Length - from));
                var length = encoder.Encode(frame, 0, FrameSize, packet, 0, packet.Length);
                file.Add(packet, length);
                var isLast = i == frames - 1;
                if (isLast)
                    file.EndPage((long)(samples.Length + delay) * scale, true); // тишину, добавленную в конец, проигрыватель отбросит
                else if (i % PacketsInPage == PacketsInPage - 1 || !file.HasRoom(MaxPacket))
                    file.EndPage((long)(i + 1) * FrameSize * scale, false);
            }
            return file.ToArray();
        }

        private static void WriteHead(OggWriter file, int skip)
        {
            var head = new byte[19];
            Encoding.UTF8.GetBytes("OpusHead").CopyTo(head, 0);
            head[8] = 1;
            head[9] = 1;
            BitConverter.GetBytes((ushort)skip).CopyTo(head, 10);
            BitConverter.GetBytes(Rate).CopyTo(head, 12);
            file.Add(head, head.Length);
            file.EndPage(0, false);

            const string program = "Golub";
            var tags = new byte[8 + 4 + program.Length + 4];
            Encoding.UTF8.GetBytes("OpusTags").CopyTo(tags, 0);
            BitConverter.GetBytes(program.Length).CopyTo(tags, 8);
            Encoding.UTF8.GetBytes(program).CopyTo(tags, 12);
            file.Add(tags, tags.Length);
            file.EndPage(0, false);
        }

        #region Исходная запись

        private static short[] ReadWave(byte[] wave, out int rate)
        {
            if (wave.Length < 12 || Name(wave, 0) != "RIFF" || Name(wave, 8) != "WAVE")
                throw new FormatException("Это не WAV");
            rate = 0;
            var channels = 0;
            for (var at = 12; at + 8 <= wave.Length;)
            {
                var name = Name(wave, at);
                var start = at + 8;
                var length = BitConverter.ToInt32(wave, at + 4);
                // Пока запись идёт, её длина неизвестна, и вместо неё может стоять что угодно.
                if (length < 0 || length > wave.Length - start)
                    length = wave.Length - start;
                if (name == "fmt " && length >= 16)
                {
                    channels = BitConverter.ToInt16(wave, start + 2);
                    rate = BitConverter.ToInt32(wave, start + 4);
                    if (BitConverter.ToInt16(wave, start + 14) != 16 || channels < 1 || channels > 2 || rate < 8000 || rate > 192000)
                        throw new FormatException("Неподходящий вид звука");
                }
                else if (name == "data" && channels > 0)
                {
                    var samples = new short[length / 2 / channels];
                    for (var i = 0; i < samples.Length; i++)
                        samples[i] = channels == 1 ? BitConverter.ToInt16(wave, start + i * 2)
                            : (short)((BitConverter.ToInt16(wave, start + i * 4) + BitConverter.ToInt16(wave, start + i * 4 + 2)) / 2);
                    return samples;
                }
                at = start + length + (length & 1);
            }
            throw new FormatException("В файле нет звука");
        }

        private static string Name(byte[] data, int at)
        {
            return Encoding.UTF8.GetString(data, at, 4);
        }

        // Каждый новый отсчёт — среднее за свой промежуток времени: это заодно убирает частоты, которых он не передаст.
        private static short[] Resample(short[] samples, int rate)
        {
            if (rate == Rate)
                return samples;
            var result = new short[(long)samples.Length * Rate / rate];
            var step = (double)rate / Rate;
            for (var i = 0; i < result.Length; i++)
            {
                double from = i * step, to = Math.Min(samples.Length, from + Math.Max(1, step)), sum = 0;
                for (var j = (int)from; j < to; j++)
                    sum += samples[j] * (Math.Min(to, j + 1) - Math.Max(from, j));
                result[i] = (short)(sum / (to - from));
            }
            return result;
        }

        #endregion
    }
}
