using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Golub.Client;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>Список папок: создать, открыть, взять готовую.</summary>
    public sealed class FolderListSettings : SettingsSection
    {
        private DialogFilterSuggested[] _suggested = new DialogFilterSuggested[0];

        public FolderListSettings(TelegramClient client, ISettingsHost host) : base(client, host, Texts.FoldersTitle)
        {
        }

        protected override async Task LoadAsync()
        {
            _suggested = await Client.GetSuggestedFoldersAsync(Closed);
        }

        protected override void Fill()
        {
            Note(Texts.FoldersExplanation);
            foreach (var folder in Client.GetFolders().Where(folder => folder.Id != 0))
                Link(folder.Title, null, () => Host.Open(new FolderSettings(Client, Host, folder.Id)));
            Link(Texts.NewFolder, null, () => Host.Open(new FolderSettings(Client, Host, 0)));
            if (_suggested.Length == 0)
                return;
            Header(Texts.SuggestedFolders);
            foreach (var suggested in _suggested)
                Link("+ " + ((suggested.Filter as DialogFilter)?.Title.Text ?? ""), suggested.Description, () => AddAsync(suggested));
        }

        private async Task AddAsync(DialogFilterSuggested suggested)
        {
            var source = suggested.Filter as DialogFilter;
            if (source == null)
                return;
            var draft = Client.EditFolder(0);
            draft.Title = source.Title.Text;
            draft.Contacts = source.Contacts;
            draft.NonContacts = source.NonContacts;
            draft.Groups = source.Groups;
            draft.Channels = source.Broadcasts;
            draft.Bots = source.Bots;
            draft.HidesMuted = source.ExcludeMuted;
            draft.HidesRead = source.ExcludeRead;
            draft.HidesArchived = source.ExcludeArchived;
            await Client.SaveFolderAsync(draft, Closed);
            _suggested = await Client.GetSuggestedFoldersAsync(Closed);
        }
    }

    /// <summary>Одна папка: название и что в ней показывать.</summary>
    public sealed class FolderSettings : SettingsSection
    {
        private const int MaxTitle = 12;

        private readonly FolderDraft _draft;
        private readonly bool _isNew;

        /// <param name="id">0 — новая папка.</param>
        public FolderSettings(TelegramClient client, ISettingsHost host, int id) : base(client, host, id == 0 ? Texts.NewFolder : Texts.FolderTitle)
        {
            _isNew = id == 0;
            _draft = client.EditFolder(id);
        }

        protected override void Fill()
        {
            if (_draft.IsShared)
            {
                Note(_draft.Title + "\n" + Texts.SharedFolderNote);
            }
            else
            {
                Link(Texts.FolderName, _draft.Title == "" ? Texts.NotSet : _draft.Title, RenameAsync);
                Header(Texts.FolderIncludes);
                Kind(Texts.KindContacts, _draft.Contacts, isOn => _draft.Contacts = isOn);
                Kind(Texts.KindNonContacts, _draft.NonContacts, isOn => _draft.NonContacts = isOn);
                Kind(Texts.KindGroups, _draft.Groups, isOn => _draft.Groups = isOn);
                Kind(Texts.KindChannels, _draft.Channels, isOn => _draft.Channels = isOn);
                Kind(Texts.KindBots, _draft.Bots, isOn => _draft.Bots = isOn);
                Link(Texts.FolderChats, Names(_draft.Included), () => ChooseChatsAsync(Texts.FolderChats, _draft.Included));
                Header(Texts.FolderExcludes);
                Kind(Texts.HideMuted, _draft.HidesMuted, isOn => _draft.HidesMuted = isOn);
                Kind(Texts.HideRead, _draft.HidesRead, isOn => _draft.HidesRead = isOn);
                Kind(Texts.HideArchived, _draft.HidesArchived, isOn => _draft.HidesArchived = isOn);
                Link(Texts.FolderHiddenChats, Names(_draft.Excluded), () => ChooseChatsAsync(Texts.FolderHiddenChats, _draft.Excluded));
                Header("");
                Link(Texts.SaveFolder, null, SaveAsync);
            }
            if (_isNew)
                return;
            if (Client.GetFolders().Count > 2)
            {
                Link(Texts.MoveUp, null, () => MoveAsync(-1));
                Link(Texts.MoveDown, null, () => MoveAsync(1));
            }
            Link(Texts.DeleteFolder, null, DeleteAsync);
        }

        private void Kind(string title, bool isOn, System.Action<bool> change)
        {
            Toggle(title, null, isOn, value =>
            {
                change(value);
                return Task.FromResult(true);
            });
        }

        private string Names(ICollection<PeerId> chats)
        {
            return chats.Count == 0 ? Texts.None : string.Join(", ", chats.Select(chat => Texts.Title(Client.GetTitle(chat))));
        }

        private async Task RenameAsync()
        {
            var title = await Host.AskTextAsync(new TextQuestion { Title = Texts.FolderName, Value = _draft.Title, MaxLength = MaxTitle });
            if (title != null)
                _draft.Title = title.Trim();
        }

        private async Task ChooseChatsAsync(string title, HashSet<PeerId> chosen)
        {
            var chats = chosen.Concat(Client.GetChats().Concat(Client.GetChats(1)).Select(chat => chat.Id)).Distinct().ToList();
            var answer = await Host.ChooseManyAsync(title, chats.Select(chat => Texts.Title(Client.GetTitle(chat))).ToArray(), Enumerable.Range(0, chosen.Count).ToArray());
            if (answer == null)
                return;
            chosen.Clear();
            foreach (var index in answer)
                chosen.Add(chats[index]);
        }

        private async Task SaveAsync()
        {
            if (_draft.Title == "")
                await RenameAsync();
            if (_draft.Title == "")
                return;
            await Client.SaveFolderAsync(_draft, Closed);
            Host.Close();
        }

        private async Task MoveAsync(int step)
        {
            var ids = Client.GetFolders().Select(folder => folder.Id).ToList();
            var from = ids.IndexOf(_draft.Id);
            var to = from + step;
            if (to < 0 || to >= ids.Count)
                return;
            ids.RemoveAt(from);
            ids.Insert(to, _draft.Id);
            await Client.OrderFoldersAsync(ids.ToArray(), Closed);
        }

        private async Task DeleteAsync()
        {
            if (!await Host.ConfirmAsync(Texts.DeleteFolder, Texts.DeleteFolderQuestion, Texts.DeleteAction))
                return;
            await Client.DeleteFolderAsync(_draft.Id, Closed);
            Host.Close();
        }
    }
}
