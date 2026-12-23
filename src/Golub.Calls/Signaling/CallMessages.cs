using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Golub.Calls
{
    /// <summary>Чем собеседники обмениваются, прежде чем соединиться напрямую. На проводе это JSON.</summary>
    internal abstract class CallMessage
    {
        public byte[] ToBytes()
        {
            return Encoding.UTF8.GetBytes(Json.Write(ToMap()));
        }

        protected abstract Dictionary<string, object> ToMap();

        /// <returns>null, если сообщение непонятно: собеседник может быть новее нас.</returns>
        public static CallMessage Read(byte[] data)
        {
            try
            {
                var map = Json.Read(Encoding.UTF8.GetString(data, 0, data.Length)) as Dictionary<string, object>;
                switch (Text(map, "@type"))
                {
                    case "InitialSetup":
                        return SetupMessage.Read(map);
                    case "NegotiateChannels":
                        return ChannelsMessage.Read(map);
                    case "Candidates":
                        return CandidatesMessage.Read(map);
                    case "MediaState":
                        return new StateMessage { IsMuted = Find(map, "muted") as bool? == true };
                    default:
                        return null;
                }
            }
            catch (FormatException)
            {
                return null;
            }
        }

        protected static object Find(Dictionary<string, object> map, string key)
        {
            object value = null;
            map?.TryGetValue(key, out value);
            return value;
        }

        protected static string Text(Dictionary<string, object> map, string key)
        {
            return Find(map, key) as string;
        }

        protected static List<Dictionary<string, object>> Maps(Dictionary<string, object> map, string key)
        {
            return ((Find(map, key) as List<object>) ?? new List<object>()).OfType<Dictionary<string, object>>().ToList();
        }

        protected static uint Number(Dictionary<string, object> map, string key)
        {
            // Большие числа передаются строкой.
            var value = Find(map, key);
            uint number;
            return value is double ? (uint)(long)(double)value : uint.TryParse(value as string, NumberStyles.None, CultureInfo.InvariantCulture, out number) ? number : 0;
        }
    }

    /// <summary>Как найти и узнать собеседника: имя и пароль ICE, отпечаток сертификата.</summary>
    internal sealed class SetupMessage : CallMessage
    {
        public string Name;
        public string Password;

        /// <summary>SHA-256 сертификата в виде «AB:CD:…».</summary>
        public string Fingerprint;

        /// <summary>Кто начинает DTLS: actpass, active или passive.</summary>
        public string Role;

        protected override Dictionary<string, object> ToMap()
        {
            return new Dictionary<string, object>
            {
                { "@type", "InitialSetup" }, { "ufrag", Name }, { "pwd", Password }, { "renomination", false },
                { "fingerprints", new List<object> { new Dictionary<string, object> { { "hash", "sha-256" }, { "setup", Role }, { "fingerprint", Fingerprint } } } },
            };
        }

        public static SetupMessage Read(Dictionary<string, object> map)
        {
            var fingerprint = Maps(map, "fingerprints").FirstOrDefault(f => Text(f, "hash") == "sha-256");
            if (Text(map, "ufrag") == null || Text(map, "pwd") == null || fingerprint == null)
                return null;
            return new SetupMessage { Name = Text(map, "ufrag"), Password = Text(map, "pwd"), Fingerprint = Text(fingerprint, "fingerprint") ?? "", Role = Text(fingerprint, "setup") ?? "" };
        }
    }

    /// <summary>Адреса, по которым отправителя можно найти.</summary>
    internal sealed class CandidatesMessage : CallMessage
    {
        public List<string> Lines = new List<string>();

        protected override Dictionary<string, object> ToMap()
        {
            return new Dictionary<string, object>
            {
                { "@type", "Candidates" }, { "candidates", Lines.Select(line => (object)new Dictionary<string, object> { { "sdpString", line } }).ToList() },
            };
        }

        public static CandidatesMessage Read(Dictionary<string, object> map)
        {
            return new CandidatesMessage { Lines = Maps(map, "candidates").Select(c => Text(c, "sdpString")).Where(line => line != null).ToList() };
        }
    }

    /// <summary>Выключен ли микрофон.</summary>
    internal sealed class StateMessage : CallMessage
    {
        public bool IsMuted;

        protected override Dictionary<string, object> ToMap()
        {
            return new Dictionary<string, object>
            {
                { "@type", "MediaState" }, { "muted", IsMuted }, { "lowBattery", false }, { "videoState", "inactive" }, { "videoRotation", 0 }, { "screencastState", "inactive" },
            };
        }
    }

    /// <summary>
    /// Что отправитель будет передавать или, в ответе с тем же номером, что из предложенного готов принять. Каждый предлагает
    /// своё сам.
    /// </summary>
    internal sealed class ChannelsMessage : CallMessage
    {
        /// <summary>Номер Opus в пакетах RTP: любой из свободных.</summary>
        public const int OpusType = 111;

        public uint Exchange;
        public List<Channel> Channels = new List<Channel>();

        internal sealed class Channel
        {
            public bool IsAudio;
            public uint Source;

            /// <summary>Под каким номером идёт Opus; 0 — его нет.</summary>
            public int Opus;
        }

        /// <summary>Предложение передавать звук.</summary>
        public static ChannelsMessage Offer(uint exchange, uint source)
        {
            return new ChannelsMessage { Exchange = exchange, Channels = { new Channel { IsAudio = true, Source = source, Opus = OpusType } } };
        }

        /// <summary>Ответ: звук принимаем, видео — нет.</summary>
        public ChannelsMessage Answer()
        {
            return new ChannelsMessage { Exchange = Exchange, Channels = Channels.Where(channel => channel.IsAudio && channel.Opus != 0).ToList() };
        }

        protected override Dictionary<string, object> ToMap()
        {
            return new Dictionary<string, object>
            {
                { "@type", "NegotiateChannels" }, { "exchangeId", Exchange.ToString(CultureInfo.InvariantCulture) },
                { "contents", Channels.Select(channel => (object)Describe(channel)).ToList() },
            };
        }

        private static Dictionary<string, object> Describe(Channel channel)
        {
            return new Dictionary<string, object>
            {
                { "type", "audio" }, { "ssrc", channel.Source.ToString(CultureInfo.InvariantCulture) },
                {
                    "payloadTypes", new List<object>
                    {
                        new Dictionary<string, object>
                        {
                            { "id", channel.Opus }, { "name", "opus" }, { "clockrate", 48000 }, { "channels", 2 }, { "feedbackTypes", new List<object>() },
                            { "parameters", new Dictionary<string, object> { { "minptime", "10" }, { "useinbandfec", "1" } } },
                        },
                    }
                },
                { "rtpExtensions", new List<object>() },
            };
        }

        public static ChannelsMessage Read(Dictionary<string, object> map)
        {
            return new ChannelsMessage
            {
                Exchange = Number(map, "exchangeId"),
                Channels = Maps(map, "contents").Select(content => new Channel
                {
                    IsAudio = Text(content, "type") == "audio",
                    Source = Number(content, "ssrc"),
                    Opus = (int)Maps(content, "payloadTypes").Where(type => Text(type, "name") == "opus").Select(type => Number(type, "id")).FirstOrDefault(),
                }).ToList(),
            };
        }
    }
}
