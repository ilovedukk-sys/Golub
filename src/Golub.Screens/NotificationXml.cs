using System.Collections.Generic;
using System.Linq;
using System.Text;
using Golub.Client;

namespace Golub.Screens
{
    /// <summary>
    /// Разметка плитки и уведомлений. Имена шаблонов — из каталога Windows Phone 8.1. Всё сообщение не должно превышать
    /// 5 КБ, поэтому длинные тексты обрезаются.
    /// </summary>
    public static class NotificationXml
    {
        private const string ChatArgument = "chat=";
        private const int MaxOneDigit = 9;
        private const int MaxTwoDigits = 99;
        private const int MaxTitle = 60;
        private const int MaxText = 200;

        public static string Tile(Alerts alerts)
        {
            var lines = string.Concat(alerts.Lines.Select((line, i) => "<text id=\"" + (i + 1) + "\">" + Escape(line, MaxText) + "</text>"));
            // Число рисует система, и чем оно длиннее, тем меньше места голубю. Вместо чисел от ста она пишет «99+».
            var signs = alerts.Count <= MaxOneDigit ? 1 : alerts.Count <= MaxTwoDigits ? 2 : 3;
            return "<tile><visual version=\"3\">"
                + "<binding template=\"TileSquare71x71IconWithBadge\"><image id=\"1\" src=\"" + Dove("Small", signs) + "\"/></binding>"
                + "<binding template=\"TileSquare150x150IconWithBadge\"><image id=\"1\" src=\"" + Dove("Medium", signs) + "\"/></binding>"
                + "<binding template=\"TileWide310x150IconWithBadgeAndText\"><image id=\"1\" src=\"" + Dove("Medium", 1) + "\"/>" + lines + "</binding>"
                + "</visual></tile>";
        }

        private static string Dove(string tile, int signs)
        {
            return "ms-appx:///Assets/Dove" + tile + signs + ".png";
        }

        public static string Badge(Alerts alerts)
        {
            return "<badge value=\"" + alerts.Count + "\"/>";
        }

        public static string Toast(Alert alert)
        {
            return "<toast launch=\"" + ChatArgument + alert.Chat.Value + "\"><visual><binding template=\"ToastText02\">"
                + "<text id=\"1\">" + Escape(alert.Title, MaxTitle) + "</text><text id=\"2\">" + Escape(alert.Text, MaxText) + "</text>"
                + "</binding></visual>" + (alert.IsSilent ? "<audio silent=\"true\"/>" : "") + "</toast>";
        }

        /// <summary>Какой чат открыть, если приложение запустили нажатием на уведомление.</summary>
        /// <returns>Пустой, если его запустили иначе.</returns>
        public static PeerId ChatOf(string launchArguments)
        {
            long value;
            return launchArguments != null && launchArguments.StartsWith(ChatArgument) && long.TryParse(launchArguments.Substring(ChatArgument.Length), out value)
                ? new PeerId(value) : default(PeerId);
        }

        // Текст пишут чужие люди. Знаки, которых в XML быть не может, система не простила бы: уведомление пропало бы целиком.
        private static string Escape(string text, int limit)
        {
            var result = new StringBuilder();
            var length = System.Math.Min(text.Length, limit);
            for (var i = 0; i < length; i++)
            {
                var c = text[i];
                string name;
                if (Names.TryGetValue(c, out name))
                    result.Append(name);
                else if (char.IsHighSurrogate(c) && i + 1 < length && char.IsLowSurrogate(text[i + 1]))
                    result.Append(c).Append(text[++i]);
                else if (!char.IsSurrogate(c) && (c >= ' ' || c == '\t' || c == '\n') && c < '\uFFFE')
                    result.Append(c);
            }
            return text.Length > limit ? result.Append('…').ToString() : result.ToString();
        }

        private static readonly Dictionary<char, string> Names = new Dictionary<char, string>
        {
            { '<', "&lt;" }, { '>', "&gt;" }, { '&', "&amp;" }, { '"', "&quot;" }, { '\'', "&apos;" },
        };
    }
}
