using System.Linq;
using System.Threading.Tasks;
using Golub.Client;

namespace Golub.Screens
{
    /// <summary>Первая страница настроек.</summary>
    public sealed class MainSettings : SettingsSection
    {
        private const string Faq = "https://telegram.org/faq";
        private const string Policy = "https://telegram.org/privacy";
        private const string Source = "github.com/ilovedukk-sys/Golub";
        private const string Channel = "@ilvwp81";
        private const string Forum = "https://4pda.to/forum/index.php?showtopic=1132572";

        public MainSettings(TelegramClient client, ISettingsHost host) : base(client, host, Texts.Settings)
        {
        }

        protected override void Fill()
        {
            var self = Client.Self;
            Link(Texts.Title(Client.GetTitle(PeerId.User(self.Id))), ProfileSettings.PhoneOf(self) + (string.IsNullOrEmpty(self.Username) ? "" : "\n@" + self.Username),
                () => Host.Open(new ProfileSettings(Client, Host)));
            Link(Texts.FoldersTitle, Texts.FoldersNote, () => Host.Open(new FolderListSettings(Client, Host)));
            Link(Texts.NotificationsTitle, null, () => Host.Open(new NotificationSettings(Client, Host)));
            Link(Texts.PrivacyTitle, null, () => Host.Open(new PrivacySettings(Client, Host)));
            Link(Texts.DevicesTitle, null, () => Host.Open(new DeviceSettings(Client, Host)));
            Link(Texts.ChatSettingsTitle, Texts.ChatSettingsNote, () => Host.Open(new ChatSettings(Client, Host)));
            Link(Texts.DataTitle, Texts.DownloadedFiles + ": " + Texts.FileSize(Client.FilesSize), () => Host.Open(new DataSettings(Client, Host)));
            Link(Texts.ProxyTitle, Client.Proxies.Active?.ToString() ?? Texts.ProxyOff, () => Host.Open(new ProxySettings(Client, Host)));
            Link(Texts.LanguageTitle, Texts.LanguageName(Host.Phone.Language), ChooseLanguageAsync);
            Header(Texts.HelpTitle);
            Link(Texts.FaqTitle, null, () => Host.OpenLink(Faq));
            Link(Texts.PolicyTitle, null, () => Host.OpenLink(Policy));
            Header(Texts.AppName);
            Link(Texts.ChannelTitle, Channel, async () => Host.OpenChat(await Client.ResolveUsernameAsync(Channel, Closed)));
            Link(Texts.ForumTitle, "4pda.to", () => Host.OpenLink(Forum));
            // Адрес виден и текстом: современный сайт браузер телефона может и не открыть.
            Link(Texts.SourceTitle, Source, () => Host.OpenLink("https://" + Source));
            Link(Texts.LogOut, null, LogOutAsync);
            Note(Texts.AppName + " " + Host.Phone.Version + "\n" + Texts.Unofficial);
        }

        private async Task ChooseLanguageAsync()
        {
            var languages = new[] { null, "ru", "en" };
            var chosen = await ChooseAsync(Texts.LanguageTitle, languages.Select(Texts.LanguageName).ToArray(), System.Array.IndexOf(languages, Host.Phone.Language));
            if (chosen != null)
                Host.Phone.Language = languages[chosen.Value];
        }

        private async Task LogOutAsync()
        {
            if (await Host.ConfirmAsync(Texts.LogOutTitle, Texts.LogOutExplanation, Texts.LogOut))
                await Client.LogOutAsync();
        }
    }
}
