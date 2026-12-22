using System;
using Golub.Client;
using Golub.Screens;
using Windows.Data.Xml.Dom;
using Windows.Foundation.Collections;
using Windows.Storage;
using Windows.UI.Notifications;

namespace Golub.App
{
    /// <summary>Плитка, число на ней и центр уведомлений. Их обновляют и приложение, и фоновая задача.</summary>
    internal static class LiveTile
    {
        private const string SinceKey = "noticedUntil";

        private static IPropertySet Settings
        {
            get { return ApplicationData.Current.LocalSettings.Values; }
        }

        /// <param name="withNews">Уведомить о том, чего пользователь ещё не видел. Когда приложение открыто, он всё видит сам.</param>
        public static void Show(Unread unread, bool withNews)
        {
            var alerts = new Alerts(unread, Settings[SinceKey] as int? ?? 0);
            Settings[SinceKey] = alerts.Since;
            if (alerts.Count == 0)
            {
                Clear();
                return;
            }
            TileUpdateManager.CreateTileUpdaterForApplication().Update(new TileNotification(Parse(NotificationXml.Tile(alerts))));
            BadgeUpdateManager.CreateBadgeUpdaterForApplication().Update(new BadgeNotification(Parse(NotificationXml.Badge(alerts))));
            if (!withNews)
                return;
            var notifier = ToastNotificationManager.CreateToastNotifier();
            foreach (var alert in alerts.News)
                // Новое уведомление о том же чате встаёт на место прежнего.
                notifier.Show(new ToastNotification(Parse(NotificationXml.Toast(alert))) { Tag = alert.Chat.Value.ToString(), SuppressPopup = !alert.PopsUp });
        }

        /// <summary>Всё прочитано.</summary>
        public static void Clear()
        {
            TileUpdateManager.CreateTileUpdaterForApplication().Clear();
            BadgeUpdateManager.CreateBadgeUpdaterForApplication().Clear();
            ClearNews();
        }

        /// <summary>Приложение открыли: уведомления своё дело сделали.</summary>
        public static void ClearNews()
        {
            ToastNotificationManager.History.Clear();
        }

        /// <summary>Из аккаунта вышли: следующий начнёт заново.</summary>
        public static void Forget()
        {
            Settings.Remove(SinceKey);
            Clear();
        }

        private static XmlDocument Parse(string xml)
        {
            var document = new XmlDocument();
            document.LoadXml(xml);
            return document;
        }
    }
}
