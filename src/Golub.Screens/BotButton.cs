using System.Linq;
using Golub.TL;
using Golub.TL.Api;

namespace Golub.Screens
{
    public enum BotButtonLook
    {
        Plain,
        Primary,
        Success,
        Danger,
    }

    /// <summary>Кнопка бота: под сообщением или вместо клавиатуры.</summary>
    public sealed class BotButton : Observable
    {
        private bool _isBusy;

        private BotButton(string text, KeyboardButtonStyle style, TLObject action)
        {
            Text = text;
            Action = action;
            Look = style == null ? BotButtonLook.Plain : style.BgDanger ? BotButtonLook.Danger : style.BgSuccess ? BotButtonLook.Success
                : style.BgPrimary ? BotButtonLook.Primary : BotButtonLook.Plain;
        }

        public string Text { get; }
        public BotButtonLook Look { get; }

        /// <summary>Кнопку нажали, и бот ещё не ответил.</summary>
        public bool IsBusy
        {
            get { return _isBusy; }
            internal set { Set(ref _isBusy, value); }
        }

        /// <summary>false — это просто надпись: нажать её нельзя.</summary>
        public bool IsEnabled
        {
            get { return !(Action is InlineButtonTypeDisabled); }
        }

        /// <summary>Что делает кнопка: InlineButtonType или ButtonType.</summary>
        internal TLObject Action { get; }

        /// <summary>Кнопки по рядам.</summary>
        internal static BotButton[][] Of(ReplyInlineMarkup markup)
        {
            return Rows(markup.Rows.Select(row => row.Buttons.Select(b => new BotButton(b.Text, b.Style, b.Type)).ToArray()).ToArray());
        }

        internal static BotButton[][] Of(ReplyKeyboardMarkup markup)
        {
            return Rows(markup.Rows.Select(row => row.Buttons.Select(b => new BotButton(b.Text, b.Style, b.Type)).ToArray()).ToArray());
        }

        private static BotButton[][] Rows(BotButton[][] rows)
        {
            rows = rows.Where(row => row.Length > 0).ToArray();
            return rows.Length == 0 ? null : rows;
        }
    }
}
