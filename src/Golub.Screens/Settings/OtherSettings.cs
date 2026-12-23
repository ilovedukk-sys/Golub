using System;
using System.Linq;
using System.Threading.Tasks;
using Golub.Client;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>Уведомления.</summary>
    public sealed class NotificationSettings : SettingsSection
    {
        private bool? _newContacts;
        private bool _isCheckDenied;

        public NotificationSettings(TelegramClient client, ISettingsHost host) : base(client, host, Texts.NotificationsTitle)
        {
        }

        protected override async Task LoadAsync()
        {
            _newContacts = await Client.Settings.GetNewContactsNoticeAsync(Closed);
        }

        protected override void Fill()
        {
            Note(Texts.NotificationsNote);
            var names = new[] { Texts.PrivateChats, Texts.KindGroups, Texts.KindChannels };
            for (var i = 0; i < names.Length; i++)
            {
                var scope = i;
                var known = Client.Settings.GetNotifications(scope);
                Header(names[i]);
                Toggle(Texts.NotifyAbout, null, (known.MuteUntil ?? 0) < Now(), isOn => Client.Settings.SetNotificationsAsync(scope, isOn, null, Closed));
                Toggle(Texts.ShowText, null, known.ShowPreviews ?? true, isOn => Client.Settings.SetNotificationsAsync(scope, null, isOn, Closed));
            }
            Header(Texts.OtherTitle);
            if (_newContacts != null)
                Toggle(Texts.NewContactsNotice, null, _newContacts.Value, SetNewContactsAsync);
            Toggle(Texts.CheckSwitch, _isCheckDenied ? Texts.CheckDenied : Host.Phone.CheckReport, Host.Phone.IsCheckOn, async isOn => _isCheckDenied = !await Host.Phone.SetCheckAsync(isOn));
        }

        private double Now()
        {
            return (Client.ServerTime - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private async Task SetNewContactsAsync(bool isOn)
        {
            await Client.Settings.SetNewContactsNoticeAsync(isOn, Closed);
            _newContacts = isOn;
        }
    }

    /// <summary>Где выполнен вход в аккаунт. Нажатие завершает чужой вход.</summary>
    public sealed class DeviceSettings : SettingsSection
    {
        private static readonly int[] Days = { 7, 30, 90, 180, 365 };

        private AccountAuthorizations _devices;

        public DeviceSettings(TelegramClient client, ISettingsHost host) : base(client, host, Texts.DevicesTitle)
        {
        }

        protected override async Task LoadAsync()
        {
            _devices = await Client.Settings.GetDevicesAsync(Closed);
        }

        protected override void Fill()
        {
            if (_devices == null)
                return;
            var others = _devices.Authorizations.Where(device => !device.Current).ToList();
            foreach (var device in _devices.Authorizations.Where(device => device.Current))
            {
                Header(Texts.ThisDevice);
                Link(device.DeviceModel, Describe(device), () => { });
            }
            if (others.Count > 0)
            {
                Link(Texts.LogOutOthers, null, LogOutOthersAsync);
                Header(Texts.OtherDevices);
                Note(Texts.OtherDevicesNote);
                foreach (var device in others)
                    Link(device.DeviceModel, Describe(device), () => LogOutAsync(device));
            }
            Header(Texts.OtherTitle);
            Link(Texts.DevicesLifetimeTitle, Texts.Period(_devices.AuthorizationTtlDays), ChooseLifetimeAsync);
        }

        private static string Describe(Authorization device)
        {
            var place = string.Join(", ", new[] { device.Country, device.Ip }.Where(part => !string.IsNullOrEmpty(part)));
            return (device.AppName + " " + device.AppVersion + ", " + device.Platform + " " + device.SystemVersion).Trim(' ', ',') + "\n" + place
                + (device.Current ? "" : "\n" + Texts.LastSeen(device.DateActive, DateTime.Now));
        }

        private async Task LogOutAsync(Authorization device)
        {
            if (!await Host.ConfirmAsync(device.DeviceModel, Describe(device), Texts.LogOutDevice))
                return;
            await Client.Settings.LogOutDeviceAsync(device, Closed);
            _devices = await Client.Settings.GetDevicesAsync(Closed);
        }

        private async Task LogOutOthersAsync()
        {
            if (!await Host.ConfirmAsync(Texts.LogOutOthers, Texts.LogOutOthersQuestion, Texts.LogOutDevice))
                return;
            await Client.Settings.LogOutOtherDevicesAsync(Closed);
            _devices = await Client.Settings.GetDevicesAsync(Closed);
        }

        private async Task ChooseLifetimeAsync()
        {
            var chosen = await ChooseAsync(Texts.DevicesLifetimeTitle, Days.Select(Texts.Period).ToArray(), Array.IndexOf(Days, _devices.AuthorizationTtlDays));
            if (chosen == null)
                return;
            await Client.Settings.SetDevicesLifetimeAsync(Days[chosen.Value], Closed);
            _devices.AuthorizationTtlDays = Days[chosen.Value];
        }
    }

    /// <summary>Как выглядит переписка.</summary>
    public sealed class ChatSettings : SettingsSection
    {
        /// <summary>Размеры текста сообщений, от мелкого к огромному.</summary>
        public static readonly double[] TextSizes = { 16, 18.5, 21.5, 25 };

        public ChatSettings(TelegramClient client, ISettingsHost host) : base(client, host, Texts.ChatSettingsTitle)
        {
        }

        protected override void Fill()
        {
            Link(Texts.TextSizeTitle, Texts.TextSizeName(Host.Phone.TextSize), ChooseTextSizeAsync);
            Link(Texts.StickersTitle, null, () => Host.Open(new StickerSettings(Client, Host)));
            Note(Texts.ThemeNote);
        }

        private async Task ChooseTextSizeAsync()
        {
            var chosen = await ChooseAsync(Texts.TextSizeTitle, Enumerable.Range(0, TextSizes.Length).Select(Texts.TextSizeName).ToArray(), Host.Phone.TextSize);
            if (chosen != null)
                Host.Phone.TextSize = chosen.Value;
        }
    }

    /// <summary>Установленные наборы стикеров.</summary>
    public sealed class StickerSettings : SettingsSection
    {
        private StickerSet[] _sets;

        public StickerSettings(TelegramClient client, ISettingsHost host) : base(client, host, Texts.StickersTitle)
        {
        }

        protected override async Task LoadAsync()
        {
            _sets = await Client.GetStickerSetsAsync(Closed);
        }

        protected override void Fill()
        {
            if (_sets == null)
                return;
            Note(_sets.Length == 0 ? Texts.NoStickers : Texts.StickersNote);
            foreach (var set in _sets)
                Link(set.Title, Texts.StickersCount(set.Count), () => EditAsync(set));
        }

        private async Task EditAsync(StickerSet set)
        {
            switch (await Host.ChooseAsync(set.Title, new[] { Texts.MoveFirst, Texts.DeleteAction }, -1))
            {
                case 0:
                    await Client.OrderStickerSetsAsync(new[] { set.Id }.Concat(_sets.Select(s => s.Id).Where(id => id != set.Id)).ToArray(), Closed);
                    break;
                case 1:
                    await Client.RemoveStickerSetAsync(set, Closed);
                    break;
                default:
                    return;
            }
            await LoadAsync();
        }
    }

    /// <summary>Место в памяти телефона и мобильная сеть.</summary>
    public sealed class DataSettings : SettingsSection
    {
        public DataSettings(TelegramClient client, ISettingsHost host) : base(client, host, Texts.DataTitle)
        {
        }

        protected override void Fill()
        {
            Link(Texts.ClearFiles, Texts.DownloadedFiles + ": " + Texts.FileSize(Client.FilesSize), () => Client.ClearFilesAsync());
            Toggle(Texts.PhotosAnywhere, Texts.PhotosAnywhereNote, Host.Phone.LoadsPhotosAnywhere, isOn =>
            {
                Host.Phone.LoadsPhotosAnywhere = isOn;
                return Task.FromResult(true);
            });
            Link(Texts.PhoneSpeed, null, () => Host.Phone.OpenSpeedTest());
        }
    }
}
