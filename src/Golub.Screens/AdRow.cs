using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Golub.Client;
using Golub.TL.Api;

namespace Golub.Screens
{
    /// <summary>Причина жалобы на рекламу.</summary>
    public sealed class AdComplaint
    {
        internal AdComplaint(string text, byte[] option)
        {
            Text = text;
            Option = option;
        }

        public string Text { get; }
        internal byte[] Option { get; }

        public override string ToString()
        {
            return Text;
        }
    }

    /// <summary>Что ответил Telegram на жалобу.</summary>
    public sealed class AdAnswer
    {
        /// <summary>Вопрос или итог.</summary>
        public string Title { get; internal set; }

        /// <summary>Из чего выбрать дальше; пусто — вопросов больше нет.</summary>
        public AdComplaint[] Options { get; internal set; }

        /// <summary>Жалоба принята, и рекламу нужно убрать.</summary>
        public bool IsAccepted { get; internal set; }
    }

    /// <summary>Реклама на экране: под последним постом канала или над чатом с ботом.</summary>
    public sealed class AdRow
    {
        // Этим адресам Telegram доверяет: по ним переходят без вопроса. Список — из правил показа рекламы.
        private static readonly Regex Trusted = new Regex(@"(^|\.)(telegram\.(org|me|dog)|t\.me|te\.?legra\.ph|graph\.org|fragment\.com|telesco\.pe)$");

        private readonly TelegramClient _client;
        private readonly PeerId _chat;
        private readonly ChatAd _ad;

        internal AdRow(TelegramClient client, PeerId chat, ChatAd ad)
        {
            _client = client;
            _chat = chat;
            _ad = ad;
            Text = TextPart.Split(ad.Source.Message, ad.Source.Entities);
            Target = TextPart.Of(ad.Source.Url);
            Preview = new MessageRow(ad.Content);
            Preview.ShowMedia(ad.Content);
        }

        /// <summary>«Реклама» или «Рекомендуем»: эта пометка обязательна.</summary>
        public string Label
        {
            get { return _ad.Source.Recommended ? Texts.Recommended : Texts.Sponsored; }
        }

        public string Title
        {
            get { return _ad.Source.Title; }
        }

        public TextPart[] Text { get; }

        public string Button
        {
            get { return _ad.Source.ButtonText; }
        }

        public RemoteFile Photo
        {
            get { return _ad.Photo; }
        }

        /// <summary>Картинка вложения: размеры и файл. Остальное в этой строке пусто.</summary>
        public MessageRow Preview { get; }

        /// <summary>Кто заплатил за рекламу; null — об этом ничего не сказано.</summary>
        public string Info
        {
            get
            {
                var info = string.Join("\n\n", new[] { _ad.Source.SponsorInfo, _ad.Source.AdditionalInfo }.Where(part => !string.IsNullOrEmpty(part)));
                return info == "" ? null : info;
            }
        }

        public bool CanReport
        {
            get { return _ad.Source.CanReport; }
        }

        /// <summary>Куда ведёт кнопка; null — адрес, который открывать небезопасно.</summary>
        public TextPart Target { get; }

        /// <summary>Перед переходом нужно показать адрес и переспросить.</summary>
        public static bool NeedsQuestion(TextPart link)
        {
            return link.Link != null && !Trusted.IsMatch(link.Link.Host);
        }

        /// <summary>Весь текст на экране. Можно вызывать сколько угодно раз.</summary>
        public async void Seen()
        {
            await IgnoreAsync(() => _client.AdSeenAsync(_ad));
        }

        public async void Clicked(bool isMedia)
        {
            await IgnoreAsync(() => _client.AdClickedAsync(_ad, isMedia));
        }

        /// <param name="complaint">Выбранная причина; null — с чего начать.</param>
        public async Task<AdAnswer> ReportAsync(AdComplaint complaint)
        {
            try
            {
                var result = await _client.ReportAdAsync(_chat, _ad, complaint?.Option ?? new byte[0], CancellationToken.None);
                var choice = result as ChannelsSponsoredMessageReportResultChooseOption;
                return new AdAnswer
                {
                    IsAccepted = choice == null,
                    Title = choice?.Title ?? Texts.AdReported,
                    Options = choice == null ? new AdComplaint[0] : choice.Options.Select(option => new AdComplaint(option.Text, option.Option)).ToArray(),
                };
            }
            catch (Exception e)
            {
                return new AdAnswer { Title = Texts.Explain(e), Options = new AdComplaint[0] };
            }
        }

        // Отчёт для Telegram пользователя не касается: ошибку в нём показывать незачем.
        private static async Task IgnoreAsync(Func<Task> report)
        {
            try
            {
                await report();
            }
            catch (Exception)
            {
                // Нет связи или вышли из аккаунта.
            }
        }
    }
}
