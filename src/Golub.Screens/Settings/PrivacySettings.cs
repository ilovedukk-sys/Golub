using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Golub.Client;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>Приватность и безопасность.</summary>
    public sealed class PrivacySettings : SettingsSection
    {
        private static readonly PrivacyKind[] Kinds =
        {
            PrivacyKind.PhoneNumber, PrivacyKind.FoundByPhone, PrivacyKind.LastSeen, PrivacyKind.ProfilePhoto, PrivacyKind.About, PrivacyKind.Birthday,
            PrivacyKind.Forwards, PrivacyKind.Calls, PrivacyKind.DirectCalls, PrivacyKind.VoiceMessages, PrivacyKind.Groups,
        };

        private static readonly int[] AccountDays = { 30, 90, 180, 365, 548, 730 };
        private static readonly int[] MessageSeconds = { 0, 86400, 7 * 86400, 31 * 86400 };

        private readonly Dictionary<PrivacyKind, PrivacySetting> _rules = new Dictionary<PrivacyKind, PrivacySetting>();
        private GlobalPrivacySettings _global;
        private AccountPassword _password;
        private int? _blocked;
        private int? _accountDays;
        private int? _messageSeconds;

        public PrivacySettings(TelegramClient client, ISettingsHost host) : base(client, host, Texts.PrivacyTitle)
        {
        }

        protected override async Task LoadAsync()
        {
            var settings = Client.Settings;
            var rules = Kinds.ToDictionary(kind => kind, kind => settings.GetPrivacyAsync(kind, Closed));
            var password = settings.GetPasswordAsync(Closed);
            var blocked = settings.GetBlockedAsync(Closed);
            var global = settings.GetGlobalPrivacyAsync(Closed);
            var accountDays = settings.GetAccountLifetimeAsync(Closed);
            var messageSeconds = settings.GetMessagesLifetimeAsync(Closed);
            await Task.WhenAll(rules.Values.Concat(new Task[] { password, blocked, global, accountDays, messageSeconds }));
            foreach (var pair in rules)
                _rules[pair.Key] = pair.Value.Result;
            _password = password.Result;
            _blocked = blocked.Result.Length;
            _global = global.Result;
            _accountDays = accountDays.Result;
            _messageSeconds = messageSeconds.Result;
        }

        protected override void Fill()
        {
            Header(Texts.SecurityTitle);
            Link(Texts.CloudPasswordTitle, _password == null ? null : _password.HasPassword ? Texts.IsOnText : Texts.IsOffText, () => Host.Open(new PasswordSettings(Client, Host)));
            Link(Texts.BlockedTitle, _blocked == null ? null : _blocked == 0 ? Texts.None : _blocked.ToString(), () => Host.Open(new BlockedSettings(Client, Host)));
            Link(Texts.MessagesLifetimeTitle, _messageSeconds == null ? null : Texts.Period(_messageSeconds.Value / 86400), ChooseMessagesLifetimeAsync);

            Header(Texts.WhoSeesTitle);
            foreach (var kind in Kinds)
            {
                PrivacySetting rule;
                _rules.TryGetValue(kind, out rule);
                Link(Texts.Name(kind), rule == null ? null : Texts.Describe(rule), () =>
                {
                    if (rule != null)
                        Host.Open(new PrivacyRuleSettings(Client, Host, kind));
                });
            }

            if (_global == null)
                return;
            Header(Texts.OtherTitle);
            Toggle(Texts.HideReadMarks, Texts.HideReadMarksNote, _global.HideReadMarks, isOn => ChangeAsync(settings => settings.HideReadMarks = isOn));
            Toggle(Texts.ArchiveStrangers, Texts.ArchiveStrangersNote, _global.ArchiveAndMuteNewNoncontactPeers, isOn => ChangeAsync(settings => settings.ArchiveAndMuteNewNoncontactPeers = isOn));
            Link(Texts.AccountLifetimeTitle, Texts.Period(_accountDays.Value), ChooseAccountLifetimeAsync);
        }

        private async Task ChangeAsync(Action<GlobalPrivacySettings> change)
        {
            // Если сервер откажет (например, нужна Premium), на экране должно остаться прежнее.
            var fresh = await Client.Settings.GetGlobalPrivacyAsync(Closed);
            change(fresh);
            _global = await Client.Settings.SetGlobalPrivacyAsync(fresh, Closed);
        }

        private async Task ChooseAccountLifetimeAsync()
        {
            var chosen = await ChooseAsync(Texts.AccountLifetimeTitle, AccountDays.Select(Texts.Period).ToArray(), Array.IndexOf(AccountDays, _accountDays.Value));
            if (chosen == null)
                return;
            await Client.Settings.SetAccountLifetimeAsync(AccountDays[chosen.Value], Closed);
            _accountDays = AccountDays[chosen.Value];
        }

        private async Task ChooseMessagesLifetimeAsync()
        {
            if (_messageSeconds == null)
                return;
            var chosen = await ChooseAsync(Texts.MessagesLifetimeTitle, MessageSeconds.Select(seconds => Texts.Period(seconds / 86400)).ToArray(), Array.IndexOf(MessageSeconds, _messageSeconds.Value));
            if (chosen == null)
                return;
            await Client.Settings.SetMessagesLifetimeAsync(MessageSeconds[chosen.Value], Closed);
            _messageSeconds = MessageSeconds[chosen.Value];
        }
    }

    /// <summary>Одно правило: кому разрешено и для кого сделаны исключения.</summary>
    public sealed class PrivacyRuleSettings : SettingsSection
    {
        private readonly PrivacyKind _kind;
        private PrivacySetting _rule;

        public PrivacyRuleSettings(TelegramClient client, ISettingsHost host, PrivacyKind kind) : base(client, host, Texts.Name(kind))
        {
            _kind = kind;
        }

        protected override async Task LoadAsync()
        {
            _rule = await Client.Settings.GetPrivacyAsync(_kind, Closed);
        }

        protected override void Fill()
        {
            if (_rule == null)
                return;
            // «Никто» для поиска по номеру сервер не принимает.
            var audiences = _kind == PrivacyKind.FoundByPhone ? new[] { PrivacyAudience.Everyone, PrivacyAudience.Contacts }
                : new[] { PrivacyAudience.Everyone, PrivacyAudience.Contacts, PrivacyAudience.Nobody };
            foreach (var audience in audiences)
                Toggle(Texts.Name(audience), null, _rule.Audience == audience, isOn => SetAsync(audience));
            var note = Texts.Note(_kind);
            if (note != null)
                Note(note);
            if (_kind == PrivacyKind.FoundByPhone)
                return;
            Header(Texts.ExceptionsTitle);
            if (_rule.Audience != PrivacyAudience.Everyone)
                Link(Texts.AlwaysAllow, Names(_rule.Always), () => ChooseAsync(Texts.AlwaysAllow, _rule.Always, _rule.Never));
            if (_rule.Audience != PrivacyAudience.Nobody)
                Link(Texts.NeverAllow, Names(_rule.Never), () => ChooseAsync(Texts.NeverAllow, _rule.Never, _rule.Always));
        }

        private async Task SetAsync(PrivacyAudience audience)
        {
            var old = _rule.Audience;
            if (audience == old)
                return;
            _rule.Audience = audience;
            await SaveAsync(() => _rule.Audience = old);
        }

        private string Names(ICollection<long> people)
        {
            return people.Count == 0 ? Texts.None : string.Join(", ", people.Select(id => Texts.Title(Client.GetTitle(PeerId.User(id)))));
        }

        private async Task ChooseAsync(string title, HashSet<long> chosen, HashSet<long> opposite)
        {
            var contacts = await Client.GetContactsAsync(Closed);
            var people = chosen.Concat(contacts.Select(contact => contact.Id)).Distinct().ToList();
            var answer = await Host.ChooseManyAsync(title, people.Select(id => Texts.Title(Client.GetTitle(PeerId.User(id)))).ToArray(), Enumerable.Range(0, chosen.Count).ToArray());
            if (answer == null)
                return;
            chosen.Clear();
            foreach (var index in answer)
            {
                chosen.Add(people[index]);
                opposite.Remove(people[index]);
            }
            await SaveAsync(null);
        }

        private async Task SaveAsync(Action undo)
        {
            try
            {
                _rule = await Client.Settings.SetPrivacyAsync(_kind, _rule, Closed);
            }
            catch (Exception)
            {
                undo?.Invoke();
                throw;
            }
        }
    }

    /// <summary>Чёрный список. Нажатие убирает из него.</summary>
    public sealed class BlockedSettings : SettingsSection
    {
        private PeerId[] _blocked;

        public BlockedSettings(TelegramClient client, ISettingsHost host) : base(client, host, Texts.BlockedTitle)
        {
        }

        protected override async Task LoadAsync()
        {
            _blocked = await Client.Settings.GetBlockedAsync(Closed);
        }

        protected override void Fill()
        {
            Note(Texts.BlockedNote);
            if (_blocked == null)
                return;
            if (_blocked.Length == 0)
                Note(Texts.None);
            foreach (var id in _blocked)
                Link(Texts.Title(Client.GetTitle(id)), null, () => UnblockAsync(id));
        }

        private async Task UnblockAsync(PeerId id)
        {
            if (!await Host.ConfirmAsync(Texts.Title(Client.GetTitle(id)), Texts.UnblockQuestion, Texts.Unblock))
                return;
            await Client.Settings.SetBlockedAsync(id, false, Closed);
            _blocked = await Client.Settings.GetBlockedAsync(Closed);
        }
    }

    /// <summary>Облачный пароль, который спрашивают при входе вместе с кодом.</summary>
    public sealed class PasswordSettings : SettingsSection
    {
        private AccountPassword _state;

        public PasswordSettings(TelegramClient client, ISettingsHost host) : base(client, host, Texts.CloudPasswordTitle)
        {
        }

        protected override async Task LoadAsync()
        {
            _state = await Client.Settings.GetPasswordAsync(Closed);
        }

        protected override void Fill()
        {
            Note(Texts.PasswordNote);
            if (_state == null)
                return;
            if (_state.HasSecureValues)
            {
                Note(Texts.PassportNote);
                return;
            }
            Link(_state.HasPassword ? Texts.ChangePassword : Texts.SetPassword, null, ChangeAsync);
            if (_state.HasPassword)
                Link(Texts.RemovePassword, null, RemoveAsync);
            if (_state.HasPassword && !_state.HasRecovery)
                Note(Texts.NoRecoveryNote);
        }

        private async Task ChangeAsync()
        {
            string current = null;
            if (_state.HasPassword)
            {
                current = await AskCurrentAsync();
                if (current == null)
                    return;
            }
            var fresh = await Host.AskTextAsync(new TextQuestion { Title = Texts.NewPassword, IsPassword = true });
            if (string.IsNullOrEmpty(fresh))
                return;
            string note = null;
            while (true)
            {
                var again = await Host.AskTextAsync(new TextQuestion { Title = Texts.RepeatPassword, Note = note, IsPassword = true });
                if (again == null)
                    return;
                if (again == fresh)
                    break;
                note = Texts.PasswordsDiffer;
            }
            var hint = await Host.AskTextAsync(new TextQuestion { Title = Texts.NewPasswordHint, Note = Texts.PasswordHintNote });
            if (hint == null)
                return;
            if (hint == fresh)
                hint = ""; // подсказку видит любой, кто пытается войти
            await Client.Settings.SetPasswordAsync(current, fresh, hint, Closed);
            _state = await Client.Settings.GetPasswordAsync(Closed);
            await Host.TellAsync(Texts.PasswordSaved);
        }

        private async Task RemoveAsync()
        {
            var current = await AskCurrentAsync();
            if (current == null)
                return;
            await Client.Settings.SetPasswordAsync(current, "", "", Closed);
            _state = await Client.Settings.GetPasswordAsync(Closed);
        }

        private Task<string> AskCurrentAsync()
        {
            return Host.AskTextAsync(new TextQuestion { Title = Texts.CurrentPassword, Note = string.IsNullOrEmpty(_state.Hint) ? null : Texts.NewPasswordHint + ": " + _state.Hint, IsPassword = true });
        }
    }
}
