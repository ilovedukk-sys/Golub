using System;
using System.Threading.Tasks;
using Golub.Client;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>Свой профиль: имя, фото, «о себе», номер.</summary>
    public sealed class ProfileSettings : SettingsSection
    {
        private const int MaxName = 64;
        private const int MaxUsername = 32;
        private const int MaxAbout = 70;
        private const int MaxPremiumAbout = 140;

        private OwnProfile _profile;

        public ProfileSettings(TelegramClient client, ISettingsHost host) : base(client, host, Texts.ProfileTitle)
        {
        }

        internal static string PhoneOf(User self)
        {
            return "+" + (self.Phone ?? "").TrimStart('+');
        }

        protected override async Task LoadAsync()
        {
            _profile = await Client.Settings.GetProfileAsync(Closed);
        }

        protected override void Fill()
        {
            var self = Client.Self;
            Link(Texts.ChangePhoto, null, () => Host.PickPhoto());
            if (self.Photo is UserProfilePhoto)
                Link(Texts.DeletePhoto, null, DeletePhotoAsync);
            Link(Texts.FirstName, self.FirstName, () => ChangeNameAsync(true));
            Link(Texts.LastName, self.LastName ?? Texts.NotSet, () => ChangeNameAsync(false));
            Link(Texts.UsernameTitle, string.IsNullOrEmpty(self.Username) ? Texts.NotSet : "@" + self.Username, ChangeUsernameAsync);
            Link(Texts.NumberTitle, PhoneOf(self), ChangePhoneAsync);
            if (_profile == null)
                return;
            Link(Texts.AboutTitle, _profile.About == "" ? Texts.NotSet : _profile.About, ChangeAboutAsync);
            Link(Texts.BirthdayTitle, _profile.Birthday == null ? Texts.NotSet : Texts.Birthday(_profile.Birthday), ChangeBirthdayAsync);
        }

        private async Task DeletePhotoAsync()
        {
            if (await Host.ConfirmAsync(Texts.DeletePhoto, Texts.DeletePhotoQuestion, Texts.DeleteAction))
                await Client.Settings.DeletePhotoAsync(Closed);
        }

        private async Task ChangeNameAsync(bool isFirst)
        {
            var self = Client.Self;
            var name = await Host.AskTextAsync(new TextQuestion { Title = isFirst ? Texts.FirstName : Texts.LastName, Value = (isFirst ? self.FirstName : self.LastName) ?? "", MaxLength = MaxName });
            if (name == null || isFirst && name.Trim() == "")
                return;
            await Client.Settings.SetNameAsync(isFirst ? name.Trim() : self.FirstName ?? "", isFirst ? self.LastName ?? "" : name.Trim(), Closed);
        }

        private async Task ChangeUsernameAsync()
        {
            var username = Client.Self.Username ?? "";
            string note = Texts.UsernameNote;
            while (true)
            {
                username = await Host.AskTextAsync(new TextQuestion { Title = Texts.UsernameTitle, Value = username, Note = note, MaxLength = MaxUsername + 1 });
                if (username == null)
                    return;
                username = username.Trim().TrimStart('@');
                // Неподходящее имя можно сразу поправить, не набирая заново.
                try
                {
                    if (await Client.Settings.SetUsernameAsync(username, Closed))
                        return;
                    note = Texts.UsernameTaken;
                }
                catch (MTProto.RpcException e) when (e.Type == "USERNAME_INVALID" || e.Type == "USERNAME_PURCHASE_AVAILABLE")
                {
                    note = e.Type == "USERNAME_INVALID" ? Texts.UsernameNote : Texts.Explain(e);
                }
            }
        }

        private async Task ChangeAboutAsync()
        {
            var about = await Host.AskTextAsync(new TextQuestion { Title = Texts.AboutTitle, Value = _profile.About, Note = Texts.AboutNote, MaxLength = Client.Self.Premium ? MaxPremiumAbout : MaxAbout });
            if (about == null)
                return;
            await Client.Settings.SetAboutAsync(about.Trim(), Closed);
            _profile = await Client.Settings.GetProfileAsync(Closed);
        }

        private async Task ChangeBirthdayAsync()
        {
            var text = _profile.Birthday == null ? "" : Write(_profile.Birthday);
            string error = null;
            while (true)
            {
                text = await Host.AskTextAsync(new TextQuestion { Title = Texts.BirthdayTitle, Value = text, Note = error ?? Texts.BirthdayNote, IsNumber = true });
                if (text == null)
                    return;
                Birthday birthday;
                if (Read(text, DateTime.Now, out birthday))
                {
                    await Client.Settings.SetBirthdayAsync(birthday, Closed);
                    _profile = await Client.Settings.GetProfileAsync(Closed);
                    return;
                }
                error = Texts.BirthdayWrong;
            }
        }

        private async Task ChangePhoneAsync()
        {
            if (!await Host.ConfirmAsync(Texts.NumberTitle, Texts.ChangePhoneNote, Texts.Next))
                return;
            var phone = await Host.AskTextAsync(new TextQuestion { Title = Texts.NewPhone, Value = "+", IsNumber = true });
            if (phone == null)
                return;
            var sent = await Client.Settings.SendPhoneCodeAsync(phone, Closed);
            var code = await Host.AskTextAsync(new TextQuestion { Title = Texts.NewNumberCode, Note = Texts.CodeSentTo(phone), IsNumber = true });
            if (code != null)
                await Client.Settings.ChangePhoneAsync(phone, sent, code.Trim(), Closed);
        }

        private static string Write(Birthday birthday)
        {
            return birthday.Day.ToString("00") + "." + birthday.Month.ToString("00") + (birthday.Year == null ? "" : "." + birthday.Year);
        }

        /// <summary>Понимает «7.3», «07.03.1999» и пустую строку — тогда день рождения убирается.</summary>
        internal static bool Read(string text, DateTime now, out Birthday birthday)
        {
            birthday = null;
            var parts = text.Split(new[] { '.', '/', '-', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                return true;
            int day, month, year = 0;
            if (parts.Length > 3 || parts.Length < 2 || !int.TryParse(parts[0], out day) || !int.TryParse(parts[1], out month) || parts.Length == 3 && !int.TryParse(parts[2], out year))
                return false;
            // Год не указан: 29 февраля должно подойти, поэтому проверяем по високосному.
            var known = parts.Length == 3 ? year : 2000;
            if (month < 1 || month > 12 || known < now.Year - 150 || known > now.Year || day < 1 || day > DateTime.DaysInMonth(known, month) || new DateTime(known, month, day) > now)
                return false;
            birthday = new Birthday { Day = day, Month = month, Year = parts.Length == 3 ? year : (int?)null };
            return true;
        }
    }
}
