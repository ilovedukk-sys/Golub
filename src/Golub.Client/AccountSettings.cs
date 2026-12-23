using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.MTProto;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Client
{
    /// <summary>О чём спрашивает настройка приватности.</summary>
    public enum PrivacyKind
    {
        LastSeen,
        PhoneNumber,
        FoundByPhone,
        ProfilePhoto,
        About,
        Birthday,
        Forwards,
        Calls,
        DirectCalls,
        VoiceMessages,
        Groups,
    }

    public enum PrivacyAudience
    {
        Everyone,
        Contacts,
        Nobody,
    }

    /// <summary>Кому что-то разрешено: общее правило и люди, для которых оно другое.</summary>
    public sealed class PrivacySetting
    {
        private readonly PrivacyRuleBase[] _rules;

        internal PrivacySetting(PrivacyRuleBase[] rules)
        {
            _rules = rules;
            Audience = rules.Any(rule => rule is PrivacyValueAllowAll) ? PrivacyAudience.Everyone
                : rules.Any(rule => rule is PrivacyValueAllowContacts) ? PrivacyAudience.Contacts : PrivacyAudience.Nobody;
            Always = new HashSet<long>(rules.OfType<PrivacyValueAllowUsers>().SelectMany(rule => rule.Users));
            Never = new HashSet<long>(rules.OfType<PrivacyValueDisallowUsers>().SelectMany(rule => rule.Users));
        }

        public PrivacyAudience Audience { get; set; }

        /// <summary>Номера людей, которым разрешено всегда.</summary>
        public HashSet<long> Always { get; }
        public HashSet<long> Never { get; }

        /// <summary>Исключения, которые приложение не показывает: группы, боты, Premium. Они остаются как были.</summary>
        internal IEnumerable<InputPrivacyRuleBase> Others()
        {
            foreach (var rule in _rules)
            {
                var allowed = rule as PrivacyValueAllowChatParticipants;
                var denied = rule as PrivacyValueDisallowChatParticipants;
                if (allowed != null)
                    yield return new InputPrivacyValueAllowChatParticipants { Chats = allowed.Chats };
                else if (denied != null)
                    yield return new InputPrivacyValueDisallowChatParticipants { Chats = denied.Chats };
                else if (rule is PrivacyValueAllowCloseFriends)
                    yield return new InputPrivacyValueAllowCloseFriends();
                else if (rule is PrivacyValueAllowPremium)
                    yield return new InputPrivacyValueAllowPremium();
                else if (rule is PrivacyValueAllowBots)
                    yield return new InputPrivacyValueAllowBots();
                else if (rule is PrivacyValueDisallowBots)
                    yield return new InputPrivacyValueDisallowBots();
            }
        }
    }

    /// <summary>То о себе, чего нет в кратких сведениях о человеке.</summary>
    public sealed class OwnProfile
    {
        /// <summary>«О себе» или пустая строка.</summary>
        public string About { get; internal set; }

        /// <summary>null — не указан.</summary>
        public Birthday Birthday { get; internal set; }
    }

    /// <summary>Настройки аккаунта, которые хранит сервер. Каждая запрашивается и меняется отдельно; без связи ждёт её.</summary>
    public sealed class AccountSettings
    {
        private const int PhotoPart = 128 * 1024;

        private readonly object _sync;
        private readonly ApiConnection _api;
        private readonly Peers _peers;
        private readonly Dialogs _dialogs;
        private readonly UpdateHandler _handler;
        private readonly ICrypto _crypto;

        internal AccountSettings(object sync, ApiConnection api, Peers peers, Dialogs dialogs, UpdateHandler handler, ICrypto crypto)
        {
            _sync = sync;
            _api = api;
            _peers = peers;
            _dialogs = dialogs;
            _handler = handler;
            _crypto = crypto;
        }

        #region Профиль

        public async Task<OwnProfile> GetProfileAsync(CancellationToken cancellation = default(CancellationToken))
        {
            var answer = await _api.CallAsync(new UsersGetFullUser { Id = new InputUserSelf() }, cancellation).ConfigureAwait(false);
            Remember(answer.Users, answer.Chats);
            return new OwnProfile { About = answer.FullUser.About ?? "", Birthday = answer.FullUser.Birthday };
        }

        public async Task SetNameAsync(string firstName, string lastName, CancellationToken cancellation = default(CancellationToken))
        {
            Remember(await _api.CallAsync(new AccountUpdateProfile { FirstName = firstName, LastName = lastName }, cancellation).ConfigureAwait(false));
        }

        public async Task SetAboutAsync(string about, CancellationToken cancellation = default(CancellationToken))
        {
            Remember(await _api.CallAsync(new AccountUpdateProfile { About = about }, cancellation).ConfigureAwait(false));
        }

        /// <param name="username">Без собаки; пустое — убрать.</param>
        /// <returns>false — такое имя уже занято.</returns>
        public async Task<bool> SetUsernameAsync(string username, CancellationToken cancellation = default(CancellationToken))
        {
            try
            {
                if (username != "" && !await _api.CallAsync(new AccountCheckUsername { Username = username }, cancellation).ConfigureAwait(false))
                    return false;
                Remember(await _api.CallAsync(new AccountUpdateUsername { Username = username }, cancellation).ConfigureAwait(false));
            }
            catch (RpcException e) when (e.Type == "USERNAME_NOT_MODIFIED")
            {
                // Имя и так такое.
            }
            catch (RpcException e) when (e.Type == "USERNAME_OCCUPIED")
            {
                return false;
            }
            return true;
        }

        /// <param name="birthday">null — убрать.</param>
        public Task SetBirthdayAsync(Birthday birthday, CancellationToken cancellation = default(CancellationToken))
        {
            return _api.CallAsync(new AccountUpdateBirthday { Birthday = birthday }, cancellation);
        }

        /// <summary>Ставит новое фото профиля; прежние остаются в истории.</summary>
        /// <param name="photo">JPEG, лучше квадратный.</param>
        public async Task SetPhotoAsync(Stream photo, CancellationToken cancellation = default(CancellationToken))
        {
            var content = new MemoryStream();
            await photo.CopyToAsync(content).ConfigureAwait(false);
            var bytes = content.ToArray();
            var id = _crypto.RandomInt64();
            var parts = (bytes.Length + PhotoPart - 1) / PhotoPart;
            for (var i = 0; i < parts; i++)
            {
                var part = new byte[Math.Min(PhotoPart, bytes.Length - i * PhotoPart)];
                Array.Copy(bytes, i * PhotoPart, part, 0, part.Length);
                if (!await _api.CallFileAsync(_api.HomeDc, new UploadSaveFilePart { FileId = id, FilePart = i, Bytes = part }, cancellation).ConfigureAwait(false))
                    throw new IOException("Сервер не принял часть файла");
            }
            var file = new InputFile { Id = id, Parts = parts, Name = "photo.jpg", Md5Checksum = "" };
            await _api.CallAsync(new PhotosUploadProfilePhoto { File = file }, cancellation).ConfigureAwait(false);
            await RefreshSelfAsync(cancellation).ConfigureAwait(false);
        }

        /// <summary>Удаляет нынешнее фото. Если были прежние, видимым станет предыдущее.</summary>
        public async Task DeletePhotoAsync(CancellationToken cancellation = default(CancellationToken))
        {
            var answer = await _api.CallAsync(new PhotosGetUserPhotos { UserId = new InputUserSelf(), Limit = 1 }, cancellation).ConfigureAwait(false);
            var photo = ((answer as PhotosPhotos)?.Photos ?? (answer as PhotosPhotosSlice)?.Photos ?? new PhotoBase[0]).OfType<Photo>().FirstOrDefault();
            if (photo != null)
                await _api.CallAsync(new PhotosDeletePhotos
                {
                    Id = new InputPhotoBase[] { new InputPhoto { Id = photo.Id, AccessHash = photo.AccessHash, FileReference = photo.FileReference } },
                }, cancellation).ConfigureAwait(false);
            await RefreshSelfAsync(cancellation).ConfigureAwait(false);
        }

        /// <summary>Отправляет код на новый номер.</summary>
        public async Task<AuthSentCode> SendPhoneCodeAsync(string phone, CancellationToken cancellation = default(CancellationToken))
        {
            var code = await _api.CallAsync(new AccountSendChangePhoneCode { PhoneNumber = phone, Settings = new CodeSettings() }, cancellation).ConfigureAwait(false) as AuthSentCode;
            if (code == null)
                throw new NotSupportedException("Неизвестный способ прислать код");
            return code;
        }

        public async Task ChangePhoneAsync(string phone, AuthSentCode sent, string code, CancellationToken cancellation = default(CancellationToken))
        {
            Remember(await _api.CallAsync(new AccountChangePhone { PhoneNumber = phone, PhoneCodeHash = sent.PhoneCodeHash, PhoneCode = code }, cancellation).ConfigureAwait(false));
        }

        private async Task RefreshSelfAsync(CancellationToken cancellation)
        {
            var users = await _api.CallAsync(new UsersGetUsers { Id = new InputUserBase[] { new InputUserSelf() } }, cancellation).ConfigureAwait(false);
            Remember(users, new ChatBase[0]);
        }

        #endregion

        #region Приватность

        public async Task<PrivacySetting> GetPrivacyAsync(PrivacyKind kind, CancellationToken cancellation = default(CancellationToken))
        {
            return Read(await _api.CallAsync(new AccountGetPrivacy { Key = KeyOf(kind) }, cancellation).ConfigureAwait(false));
        }

        /// <returns>Настройка в том виде, в котором её сохранил сервер.</returns>
        public async Task<PrivacySetting> SetPrivacyAsync(PrivacyKind kind, PrivacySetting setting, CancellationToken cancellation = default(CancellationToken))
        {
            var rules = new List<InputPrivacyRuleBase>();
            lock (_sync)
            {
                // Общее правило стоит последним: сервер применяет первое подходящее.
                var always = InputUsers(setting.Audience == PrivacyAudience.Everyone ? Enumerable.Empty<long>() : setting.Always);
                var never = InputUsers(setting.Audience == PrivacyAudience.Nobody ? Enumerable.Empty<long>() : setting.Never);
                if (always.Length > 0)
                    rules.Add(new InputPrivacyValueAllowUsers { Users = always });
                if (never.Length > 0)
                    rules.Add(new InputPrivacyValueDisallowUsers { Users = never });
            }
            rules.AddRange(setting.Others());
            if (setting.Audience == PrivacyAudience.Contacts)
                rules.Add(new InputPrivacyValueAllowContacts());
            rules.Add(setting.Audience == PrivacyAudience.Everyone ? (InputPrivacyRuleBase)new InputPrivacyValueAllowAll() : new InputPrivacyValueDisallowAll());
            return Read(await _api.CallAsync(new AccountSetPrivacy { Key = KeyOf(kind), Rules = rules.ToArray() }, cancellation).ConfigureAwait(false));
        }

        private InputUserBase[] InputUsers(IEnumerable<long> ids)
        {
            return ids.Select(id => _peers.InputUser(PeerId.User(id))).Where(user => user != null).ToArray();
        }

        private PrivacySetting Read(AccountPrivacyRules answer)
        {
            Remember(answer.Users, answer.Chats);
            return new PrivacySetting(answer.Rules);
        }

        private static InputPrivacyKeyBase KeyOf(PrivacyKind kind)
        {
            switch (kind)
            {
                case PrivacyKind.LastSeen:
                    return new InputPrivacyKeyStatusTimestamp();
                case PrivacyKind.PhoneNumber:
                    return new InputPrivacyKeyPhoneNumber();
                case PrivacyKind.FoundByPhone:
                    return new InputPrivacyKeyAddedByPhone();
                case PrivacyKind.ProfilePhoto:
                    return new InputPrivacyKeyProfilePhoto();
                case PrivacyKind.About:
                    return new InputPrivacyKeyAbout();
                case PrivacyKind.Birthday:
                    return new InputPrivacyKeyBirthday();
                case PrivacyKind.Forwards:
                    return new InputPrivacyKeyForwards();
                case PrivacyKind.Calls:
                    return new InputPrivacyKeyPhoneCall();
                case PrivacyKind.DirectCalls:
                    return new InputPrivacyKeyPhoneP2P();
                case PrivacyKind.VoiceMessages:
                    return new InputPrivacyKeyVoiceMessages();
                default:
                    return new InputPrivacyKeyChatInvite();
            }
        }

        /// <summary>Отметки о прочтении и незнакомцы.</summary>
        public Task<GlobalPrivacySettings> GetGlobalPrivacyAsync(CancellationToken cancellation = default(CancellationToken))
        {
            return _api.CallAsync(new AccountGetGlobalPrivacySettings(), cancellation);
        }

        /// <param name="settings">Прежний ответ сервера с изменениями: остальное в нём нужно вернуть как было.</param>
        public Task<GlobalPrivacySettings> SetGlobalPrivacyAsync(GlobalPrivacySettings settings, CancellationToken cancellation = default(CancellationToken))
        {
            return _api.CallAsync(new AccountSetGlobalPrivacySettings { Settings = settings }, cancellation);
        }

        /// <summary>Через сколько дней без входов аккаунт удалится сам.</summary>
        public async Task<int> GetAccountLifetimeAsync(CancellationToken cancellation = default(CancellationToken))
        {
            return (await _api.CallAsync(new AccountGetAccountTTL(), cancellation).ConfigureAwait(false)).Days;
        }

        public Task SetAccountLifetimeAsync(int days, CancellationToken cancellation = default(CancellationToken))
        {
            return _api.CallAsync(new AccountSetAccountTTL { Ttl = new AccountDaysTTL { Days = days } }, cancellation);
        }

        /// <summary>Через сколько секунд исчезают сообщения в новых чатах; 0 — не исчезают.</summary>
        public async Task<int> GetMessagesLifetimeAsync(CancellationToken cancellation = default(CancellationToken))
        {
            return (await _api.CallAsync(new MessagesGetDefaultHistoryTTL(), cancellation).ConfigureAwait(false)).Period;
        }

        public Task SetMessagesLifetimeAsync(int seconds, CancellationToken cancellation = default(CancellationToken))
        {
            return _api.CallAsync(new MessagesSetDefaultHistoryTTL { Period = seconds }, cancellation);
        }

        /// <summary>Чёрный список, первая сотня.</summary>
        public async Task<PeerId[]> GetBlockedAsync(CancellationToken cancellation = default(CancellationToken))
        {
            var answer = await _api.CallAsync(new ContactsGetBlocked { Limit = 100 }, cancellation).ConfigureAwait(false);
            var part = answer as ContactsBlockedSlice;
            var all = answer as ContactsBlocked;
            Remember(part?.Users ?? all.Users, part?.Chats ?? all.Chats);
            return (part?.Blocked ?? all.Blocked).Select(item => PeerId.From(item.PeerId)).ToArray();
        }

        public Task SetBlockedAsync(PeerId id, bool isBlocked, CancellationToken cancellation = default(CancellationToken))
        {
            InputPeerBase peer;
            lock (_sync)
                peer = _peers.InputPeer(id);
            return isBlocked ? _api.CallAsync(new ContactsBlock { Id = peer }, cancellation) : _api.CallAsync(new ContactsUnblock { Id = peer }, cancellation);
        }

        #endregion

        #region Облачный пароль

        public Task<AccountPassword> GetPasswordAsync(CancellationToken cancellation = default(CancellationToken))
        {
            return _api.CallAsync(new AccountGetPassword(), cancellation);
        }

        /// <summary>
        /// Ставит, меняет или убирает облачный пароль. Почта для восстановления, если она была указана, остаётся.
        /// </summary>
        /// <param name="current">Нынешний пароль; null, если его нет.</param>
        /// <param name="fresh">Новый пароль; пустой — убрать.</param>
        /// <exception cref="NotSupportedException">К паролю привязаны документы Telegram Passport: без них он сменился бы, а документы пропали.</exception>
        public async Task SetPasswordAsync(string current, string fresh, string hint, CancellationToken cancellation = default(CancellationToken))
        {
            var state = await GetPasswordAsync(cancellation).ConfigureAwait(false);
            if (state.HasSecureValues)
                throw new NotSupportedException("Telegram Passport");
            // Вычисление занимает на телефоне секунды.
            var proof = state.HasPassword
                ? (InputCheckPasswordSRPBase)await Task.Run(() => PasswordProof.Create(state, current ?? "", _crypto), cancellation).ConfigureAwait(false)
                : new InputCheckPasswordEmpty();
            var settings = new AccountPasswordInputSettings { NewAlgo = new PasswordKdfAlgoUnknown(), NewPasswordHash = new byte[0], Hint = "" };
            if (fresh != "")
                settings = await Task.Run(() => PasswordProof.CreateNew(state, fresh, hint, _crypto), cancellation).ConfigureAwait(false);
            await _api.CallAsync(new AccountUpdatePasswordSettings { Password = proof, NewSettings = settings }, cancellation).ConfigureAwait(false);
        }

        #endregion

        #region Устройства

        /// <summary>Все входы в аккаунт, этот — первым.</summary>
        public async Task<AccountAuthorizations> GetDevicesAsync(CancellationToken cancellation = default(CancellationToken))
        {
            var answer = await _api.CallAsync(new AccountGetAuthorizations(), cancellation).ConfigureAwait(false);
            answer.Authorizations = answer.Authorizations.OrderByDescending(device => device.Current).ThenByDescending(device => device.DateActive).ToArray();
            return answer;
        }

        public Task LogOutDeviceAsync(Authorization device, CancellationToken cancellation = default(CancellationToken))
        {
            return _api.CallAsync(new AccountResetAuthorization { Hash = device.Hash }, cancellation);
        }

        public Task LogOutOtherDevicesAsync(CancellationToken cancellation = default(CancellationToken))
        {
            return _api.CallAsync(new AuthResetAuthorizations(), cancellation);
        }

        /// <summary>Через сколько дней неиспользуемые входы завершаются сами.</summary>
        public Task SetDevicesLifetimeAsync(int days, CancellationToken cancellation = default(CancellationToken))
        {
            return _api.CallAsync(new AccountSetAuthorizationTTL { AuthorizationTtlDays = days }, cancellation);
        }

        #endregion

        #region Уведомления

        /// <param name="scope">0 — личные чаты, 1 — группы, 2 — каналы.</param>
        public PeerNotifySettings GetNotifications(int scope)
        {
            lock (_sync)
                return _dialogs.GetNotifyDefaults(scope);
        }

        /// <summary>Меняет общие настройки уведомлений. null — оставить как есть.</summary>
        public async Task SetNotificationsAsync(int scope, bool? isOn, bool? hasPreview, CancellationToken cancellation = default(CancellationToken))
        {
            var until = isOn == null ? (int?)null : isOn.Value ? 0 : int.MaxValue;
            await _api.CallAsync(new AccountUpdateNotifySettings
            {
                Peer = NotifyDefaults.Inputs[scope],
                Settings = new InputPeerNotifySettings { MuteUntil = until, ShowPreviews = hasPreview },
            }, cancellation).ConfigureAwait(false);
            lock (_sync)
            {
                _api.Closed.ThrowIfCancellationRequested();
                var known = GetNotifications(scope);
                _handler.Apply(new UpdateNotifySettings
                {
                    Peer = NotifyDefaults.Scopes[scope],
                    NotifySettings = new PeerNotifySettings
                    {
                        MuteUntil = until ?? known.MuteUntil, ShowPreviews = hasPreview ?? known.ShowPreviews, Silent = known.Silent, OtherSound = known.OtherSound,
                    },
                });
            }
        }

        /// <summary>Сообщать ли, что человек из контактов появился в Telegram.</summary>
        public async Task<bool> GetNewContactsNoticeAsync(CancellationToken cancellation = default(CancellationToken))
        {
            return !await _api.CallAsync(new AccountGetContactSignUpNotification(), cancellation).ConfigureAwait(false);
        }

        public Task SetNewContactsNoticeAsync(bool isOn, CancellationToken cancellation = default(CancellationToken))
        {
            return _api.CallAsync(new AccountSetContactSignUpNotification { Silent = !isOn }, cancellation);
        }

        #endregion

        private void Remember(UserBase self)
        {
            Remember(new[] { self }, new ChatBase[0]);
        }

        private void Remember(UserBase[] users, ChatBase[] groups)
        {
            lock (_sync)
            {
                _api.Closed.ThrowIfCancellationRequested();
                _handler.MergePeers(users, groups);
            }
        }
    }
}
