using System.Security.Cryptography;
using Golub.Client;
using Golub.TL;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Tests;

// Настройки аккаунта.
sealed partial class FakeTelegram
{
    readonly Dictionary<uint, InputPrivacyRuleBase[]> _privacy = [];

    public string About = "о себе";
    public Birthday Birthday;
    public GlobalPrivacySettings GlobalPrivacy = new() { KeepArchivedUnmuted = true };
    public int AccountDays = 365, MessageSeconds, DeviceDays = 180;
    public bool IsContactNoticeSilent;
    public HashSet<long> Blocked { get; } = [];
    public List<(long Id, byte[] Content)> OwnPhotos { get; } = [];
    public string PhoneInChange;
    public List<Authorization> Devices { get; } =
    [
        Device(1, "Компьютер", isCurrent: false, 1_600_000_000), Device(0, "Lumia", isCurrent: true, 1_500_000_000), Device(2, "Планшет", isCurrent: false, 1_650_000_000),
    ];

    /// <summary>Правила, которые сохранил клиент, в том порядке, в котором их применит сервер.</summary>
    public string PrivacyOf(InputPrivacyKeyBase key) => _server.Locked(() => string.Join(" ", _privacy[key.Constructor].Select(rule => rule switch
    {
        InputPrivacyValueAllowUsers u => "+" + string.Join(",", u.Users.Select(IdOf)),
        InputPrivacyValueDisallowUsers u => "-" + string.Join(",", u.Users.Select(IdOf)),
        _ => rule.GetType().Name["InputPrivacyValue".Length..],
    })));

    public void SetPrivacy(InputPrivacyKeyBase key, params InputPrivacyRuleBase[] rules) => _privacy[key.Constructor] = rules;

    static Authorization Device(long hash, string model, bool isCurrent, int active) => new()
    {
        Hash = hash, DeviceModel = model, Platform = "Windows", SystemVersion = "8.1", AppName = "Голубь", AppVersion = "0.1", Current = isCurrent, DateActive = active,
        Ip = "1.2.3.4", Country = "Россия", Region = "",
    };

    long IdOf(InputUserBase user)
    {
        if (user is InputUserSelf)
            return SelfId;
        var known = (InputUser)user;
        Assert.Equal(Users[known.UserId].AccessHash, known.AccessHash);
        return known.UserId;
    }

    User ChangeSelf(Action<User> change)
    {
        var self = Copy(Users[SelfId]);
        change(self);
        return Users[SelfId] = self;
    }

    AccountPrivacyRules Rules(uint key) => new()
    {
        Users = [.. Users.Values], Chats = [],
        Rules = [.. _privacy.GetValueOrDefault(key, [new InputPrivacyValueAllowAll()]).Select(rule => (PrivacyRuleBase)(rule switch
        {
            InputPrivacyValueAllowAll => new PrivacyValueAllowAll(),
            InputPrivacyValueDisallowAll => new PrivacyValueDisallowAll(),
            InputPrivacyValueAllowContacts => new PrivacyValueAllowContacts(),
            InputPrivacyValueAllowPremium => new PrivacyValueAllowPremium(),
            InputPrivacyValueAllowUsers u => new PrivacyValueAllowUsers { Users = [.. u.Users.Select(IdOf)] },
            InputPrivacyValueDisallowUsers u => new PrivacyValueDisallowUsers { Users = [.. u.Users.Select(IdOf)] },
            InputPrivacyValueAllowChatParticipants c => new PrivacyValueAllowChatParticipants { Chats = c.Chats },
            _ => throw new NotSupportedException(rule.ToString()),
        }))],
    };

    TLObject AnswerSettings(ServerCall call)
    {
        switch (call.Method)
        {
            case AccountUpdateProfile.TLId:
                var profile = AccountUpdateProfile.ReadBody(call.Body);
                if (profile.FirstName == "")
                    return Error(400, "FIRSTNAME_INVALID");
                About = profile.About ?? About;
                return ChangeSelf(user => (user.FirstName, user.LastName) = (profile.FirstName ?? user.FirstName, profile.LastName == null ? user.LastName : profile.LastName == "" ? null : profile.LastName));
            case AccountCheckUsername.TLId:
                var wanted = AccountCheckUsername.ReadBody(call.Body).Username;
                return wanted.Length < 5 ? Error(400, "USERNAME_INVALID") : Bool(Users.Values.All(u => u.Username != wanted || u.Id == SelfId));
            case AccountUpdateUsername.TLId:
                var username = AccountUpdateUsername.ReadBody(call.Body).Username;
                if (username == (Users[SelfId].Username ?? ""))
                    return Error(400, "USERNAME_NOT_MODIFIED");
                return ChangeSelf(user => user.Username = username == "" ? null : username);
            case AccountUpdateBirthday.TLId:
                Birthday = AccountUpdateBirthday.ReadBody(call.Body).Birthday;
                return Bool(true);
            case AccountSendChangePhoneCode.TLId:
                PhoneInChange = AccountSendChangePhoneCode.ReadBody(call.Body).PhoneNumber;
                return new AuthSentCode { PhoneCodeHash = "смена", Type = new AuthSentCodeTypeSms { Length = 5 } };
            case AccountChangePhone.TLId:
                var change = AccountChangePhone.ReadBody(call.Body);
                return change.PhoneCode != Code || change.PhoneCodeHash != "смена" || change.PhoneNumber != PhoneInChange
                    ? Error(400, "PHONE_CODE_INVALID") : ChangeSelf(user => user.Phone = change.PhoneNumber.TrimStart('+'));
            case PhotosUploadProfilePhoto.TLId:
                var file = (InputFile)PhotosUploadProfilePhoto.ReadBody(call.Body).File;
                var parts = _uploads[file.Id];
                Assert.Equal(file.Parts, parts.Count);
                _uploads.Remove(file.Id);
                OwnPhotos.Insert(0, (file.Id, [.. parts.Values.SelectMany(p => p)]));
                ShowOwnPhoto();
                return new PhotosPhoto { Photo = OwnPhoto(OwnPhotos[0].Id), Users = [] };
            case PhotosGetUserPhotos.TLId:
                return new PhotosPhotos { Photos = [.. OwnPhotos.Take(PhotosGetUserPhotos.ReadBody(call.Body).Limit).Select(p => OwnPhoto(p.Id))], Users = [] };
            case PhotosDeletePhotos.TLId:
                foreach (var photo in PhotosDeletePhotos.ReadBody(call.Body).Id.Cast<InputPhoto>())
                    OwnPhotos.RemoveAll(p => p.Id == photo.Id && photo.AccessHash == 5);
                ShowOwnPhoto();
                return new TLOpaque([.. BitConverter.GetBytes(0x1cb5c415), 0, 0, 0, 0]);
            case UsersGetUsers.TLId:
                return Vector(UsersGetUsers.ReadBody(call.Body).Id.Select(id => Users[IdOf(id)]));

            case AccountGetPrivacy.TLId:
                return Rules(AccountGetPrivacy.ReadBody(call.Body).Key.Constructor);
            case AccountSetPrivacy.TLId:
                var set = AccountSetPrivacy.ReadBody(call.Body);
                if (set.Key is InputPrivacyKeyVoiceMessages)
                    return Error(403, "PREMIUM_ACCOUNT_REQUIRED");
                _privacy[set.Key.Constructor] = set.Rules;
                return Rules(set.Key.Constructor);
            case AccountGetGlobalPrivacySettings.TLId:
                return GlobalPrivacy;
            case AccountSetGlobalPrivacySettings.TLId:
                return GlobalPrivacy = AccountSetGlobalPrivacySettings.ReadBody(call.Body).Settings;
            case AccountGetAccountTTL.TLId:
                return new AccountDaysTTL { Days = AccountDays };
            case AccountSetAccountTTL.TLId:
                AccountDays = AccountSetAccountTTL.ReadBody(call.Body).Ttl.Days;
                return Bool(true);
            case MessagesGetDefaultHistoryTTL.TLId:
                return new DefaultHistoryTTL { Period = MessageSeconds };
            case MessagesSetDefaultHistoryTTL.TLId:
                MessageSeconds = MessagesSetDefaultHistoryTTL.ReadBody(call.Body).Period;
                return Bool(true);
            case ContactsGetBlocked.TLId:
                return new ContactsBlocked { Blocked = [.. Blocked.Select(id => new PeerBlocked { PeerId = new PeerUser { UserId = id }, Date = Now })], Users = [.. Users.Values], Chats = [] };
            case ContactsBlock.TLId:
                Blocked.Add(ChatOf(ContactsBlock.ReadBody(call.Body).Id).Id.Id);
                return Bool(true);
            case ContactsUnblock.TLId:
                Blocked.Remove(ChatOf(ContactsUnblock.ReadBody(call.Body).Id).Id.Id);
                return Bool(true);

            case AccountGetPassword.TLId:
                return PasswordParameters();
            case AccountUpdatePasswordSettings.TLId:
                return UpdatePassword(AccountUpdatePasswordSettings.ReadBody(call.Body));

            case AccountGetAuthorizations.TLId:
                return new AccountAuthorizations { AuthorizationTtlDays = DeviceDays, Authorizations = [.. Devices] };
            case AccountResetAuthorization.TLId:
                return Bool(Devices.RemoveAll(d => d.Hash == AccountResetAuthorization.ReadBody(call.Body).Hash) == 1);
            case AuthResetAuthorizations.TLId:
                Devices.RemoveAll(d => !d.Current);
                return Bool(true);
            case AccountSetAuthorizationTTL.TLId:
                DeviceDays = AccountSetAuthorizationTTL.ReadBody(call.Body).AuthorizationTtlDays;
                return Bool(true);
            case AccountGetContactSignUpNotification.TLId:
                return Bool(IsContactNoticeSilent);
            case AccountSetContactSignUpNotification.TLId:
                IsContactNoticeSilent = AccountSetContactSignUpNotification.ReadBody(call.Body).Silent;
                return Bool(true);

            case MessagesGetSuggestedDialogFilters.TLId:
                return Vector(Folders.OfType<DialogFilter>().Any(f => f.Title.Text == "Личное") ? [] :
                    [new DialogFilterSuggested { Description = "Только люди", Filter = new DialogFilter { Title = Plain("Личное"), Contacts = true, NonContacts = true, PinnedPeers = [], IncludePeers = [], ExcludePeers = [] } }]);
            case MessagesUpdateDialogFilter.TLId:
                var update = MessagesUpdateDialogFilter.ReadBody(call.Body);
                if (update.Filter == null)
                {
                    Folders = [.. Folders.Where(f => FolderId(f) != update.Id)];
                    return Bool(true);
                }
                var filter = (DialogFilter)update.Filter;
                if (filter.Title.Text == "")
                    return Error(400, "FILTER_TITLE_EMPTY");
                if (filter.PinnedPeers.Length + filter.IncludePeers.Length == 0 && !filter.Contacts && !filter.NonContacts && !filter.Groups && !filter.Broadcasts && !filter.Bots)
                    return Error(400, "FILTER_INCLUDE_EMPTY");
                Assert.InRange(update.Id, 2, 255);
                Assert.Equal(update.Id, filter.Id);
                foreach (var peer in filter.PinnedPeers.Concat(filter.IncludePeers).Concat(filter.ExcludePeers))
                    ChatOf(peer);
                Folders = Folders.Any(f => FolderId(f) == update.Id) ? [.. Folders.Select(f => FolderId(f) == update.Id ? filter : f)] : [.. Folders, filter];
                return Bool(true);
            case MessagesUpdateDialogFiltersOrder.TLId:
                var order = MessagesUpdateDialogFiltersOrder.ReadBody(call.Body).Order;
                Folders = [.. order.Select(id => id == 0 ? new DialogFilterDefault() : Folders.First(f => FolderId(f) == id))];
                return Bool(true);

            case MessagesUninstallStickerSet.TLId:
                return Bool(_stickers.Remove(((InputStickerSetID)MessagesUninstallStickerSet.ReadBody(call.Body).Stickerset).Id));
            case MessagesReorderStickerSets.TLId:
                var sets = MessagesReorderStickerSets.ReadBody(call.Body).Order.Select(id => (id, _stickers[id])).ToList();
                _stickers.Clear();
                foreach (var (id, value) in sets)
                    _stickers.Add(id, value);
                return Bool(true);
            default:
                return null;
        }
    }

    public static TextWithEntities Plain(string text) => new() { Text = text, Entities = [] };

    static int FolderId(DialogFilterBase filter) => filter switch { DialogFilter f => f.Id, DialogFilterChatlist f => f.Id, _ => 0 };

    static Photo OwnPhoto(long id) => new() { Id = id, AccessHash = 5, FileReference = [1], Date = Now, DcId = 2, Sizes = [] };

    void ShowOwnPhoto() => ChangeSelf(user => user.Photo = OwnPhotos.Count == 0 ? null : new UserProfilePhoto { PhotoId = OwnPhotos[0].Id, DcId = HomeDc });

    TLObject UpdatePassword(AccountUpdatePasswordSettings request)
    {
        if (HasPassword ? request.Password is not InputCheckPasswordSRP proof || !IsPasswordRight(proof) : request.Password is not InputCheckPasswordEmpty)
            return Error(400, "PASSWORD_HASH_INVALID");
        Password = null;
        _verifier = null;
        if (request.NewSettings.NewAlgo is PasswordKdfAlgoSHA256SHA256PBKDF2HMACSHA512iter100000SHA256ModPow algorithm)
        {
            Assert.Equal(_salt1, algorithm.Salt1[..^32]); // своя соль дописывается к присланной
            Assert.Equal(_salt2, algorithm.Salt2);
            Assert.Equal(256, request.NewSettings.NewPasswordHash.Length);
            _currentSalt1 = algorithm.Salt1;
            _verifier = Number(request.NewSettings.NewPasswordHash);
            PasswordHint = request.NewSettings.Hint;
        }
        return Bool(true);
    }

    public string PasswordHint = "подсказка";
    public bool HasPassword => Password != null || _verifier != null;
}
