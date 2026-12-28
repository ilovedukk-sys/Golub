using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using Golub.Screens;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace Golub.App
{
    public delegate void MessageHandler(MessageView view, MessageRow row);
    public delegate void LinkHandler(TextPart link);

    public delegate void ReactionHandler(MessageRow row, ReactionRow reaction);

    public delegate void MessageButtonHandler(MessageRow row, BotButton button);

    /// <param name="option">Нажатый ответ; null — нажато «голосовать».</param>
    public delegate void PollHandler(MessageRow row, PollOption option);

    /// <param name="share">С какого места слушать, от 0 до 1; null — продолжить или остановить.</param>
    public delegate void VoiceHandler(MessageRow row, double? share);

    /// <summary>
    /// Одно сообщение в переписке. Список использует такие элементы повторно: при прокрутке тот же элемент получает другую
    /// строку, поэтому показ каждый раз заполняется целиком.
    /// </summary>
    public sealed partial class MessageView : UserControl
    {
        /// <summary>Что показывать: <see cref="MessageRow"/>.</summary>
        public static readonly DependencyProperty RowProperty =
            DependencyProperty.Register("Row", typeof(object), typeof(MessageView), new PropertyMetadata(null, OnRowChanged));

        private const double SideMargin = 12;
        private const double OppositeMargin = 52;

        private static readonly Brush White = new SolidColorBrush(Colors.White);
        private static readonly Brush Clear = new SolidColorBrush(Colors.Transparent);
        private static readonly Brush Shade = new SolidColorBrush(Color.FromArgb(0x33, 0, 0, 0));

        private CancellationTokenSource _loading = new CancellationTokenSource();
        private string _picture;

        public MessageView()
        {
            InitializeComponent();
            UnreadText.Text = Texts.NewMessages;
            AlbumBlock.Chosen += part => FileRequested?.Invoke(this, part);
            PollBlock.OptionChosen += option => PollRequested?.Invoke((MessageRow)Row, option);
            PollBlock.VoteRequested += () => PollRequested?.Invoke((MessageRow)Row, null);
        }

        /// <summary>Сообщение удерживают: нужно показать меню.</summary>
        public event MessageHandler MenuRequested;

        /// <summary>Нажата картинка или файл.</summary>
        public event MessageHandler FileRequested;

        /// <summary>Нажата цитата: нужно показать исходное сообщение.</summary>
        public event MessageHandler ReplyRequested;

        public event LinkHandler LinkRequested;

        /// <summary>Нажато голосовое.</summary>
        public event VoiceHandler VoiceRequested;

        /// <summary>Нажата реакция под сообщением.</summary>
        public event ReactionHandler ReactionRequested;

        /// <summary>Пользователь отвечает на опрос.</summary>
        public event PollHandler PollRequested;

        /// <summary>Нажата кнопка бота под сообщением.</summary>
        public event MessageButtonHandler ButtonRequested;

        public object Row
        {
            get { return GetValue(RowProperty); }
            set { SetValue(RowProperty, value); }
        }

        private static void OnRowChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var view = (MessageView)sender;
            var old = e.OldValue as MessageRow;
            if (old != null)
                old.PropertyChanged -= view.OnChanged;
            var row = e.NewValue as MessageRow;
            if (row == null)
                return;
            row.PropertyChanged += view.OnChanged;
            view.VideoHost.Children.Clear(); // здесь мог играть кружок из другого сообщения
            view.ShowAll(row);
        }

        private void ShowAll(MessageRow row)
        {
            Root.Visibility = VisibleIf(!row.IsHidden);
            if (row.IsHidden)
                return;
            Show(row);
            ShowText(row);
            ShowPicture(row);
            AlbumBlock.Show(row);
            ShowVoice(row);
            ShowRound(row);
            ShowReactions(row);
            ShowButtons(row);
            ShowPoll(row);
        }

        private void OnChanged(object sender, PropertyChangedEventArgs e)
        {
            var row = (MessageRow)sender;
            if (e.PropertyName == "Album")
                ShowAll(row);
            else if (row.IsHidden)
                return;
            else if (e.PropertyName == "Text")
                ShowText(row);
            else if (e.PropertyName == "Picture")
                ShowPicture(row);
            else if (e.PropertyName == "Voice")
                ShowVoice(row);
            else if (e.PropertyName == "Reactions")
                ShowReactions(row);
            else if (e.PropertyName == "Poll")
                ShowPoll(row);
            else if (e.PropertyName == "Buttons")
                ShowButtons(row);
            else if (e.PropertyName == "Played" || e.PropertyName == "IsPlaying")
                ShowPlayback(row); // приходит много раз в секунду
            else if (e.PropertyName == "IsUnheard" && row.IsRound)
                ShowRound(row);
            else
                Show(row);
        }

        private void Show(MessageRow row)
        {
            SetText(DayText, row.Day);
            UnreadLine.Visibility = VisibleIf(row.StartsUnread);
            EventText.Visibility = VisibleIf(row.IsService);
            Bubble.Visibility = VisibleIf(!row.IsService);
            if (row.IsService)
                return;

            var isMine = row.IsOutgoing;
            var isClear = row.IsSticker || row.IsRound;
            var isFilled = isMine && !isClear;
            var ink = isFilled ? White : Theme("PhoneForegroundBrush");
            var accent = isFilled ? White : Theme("PhoneAccentBrush");
            Bubble.Background = isClear ? Clear : isMine ? Theme("PhoneAccentBrush") : Theme("PhoneChromeBrush");
            Bubble.HorizontalAlignment = isMine ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            Bubble.Margin = new Thickness(isMine ? OppositeMargin : SideMargin, 3, isMine ? SideMargin : OppositeMargin, 3);
            foreach (var text in new[] { ForwardedText, ReplyBodyText, FileNameText, FileInfoText, PageBodyText, TimeText })
                text.Foreground = ink;
            foreach (var text in new[] { AuthorText, ReplyTitleText, PageTitleText })
                text.Foreground = accent;
            BodyText.Foreground = ink;
            BodyText.FontSize = PhoneSettings.Current.FontSize;
            FileIcon.Foreground = ink;
            VoiceIcon.Foreground = VoiceLengthText.Foreground = ink;
            VoiceBack.Fill = VoiceFront.Fill = UnheardDot.Fill = accent;
            UnheardDot.Visibility = VisibleIf(row.IsUnheard);
            ReplyBlock.BorderBrush = PageBlock.BorderBrush = accent;
            // На цвете темы красный текст не прочитать.
            ErrorText.Foreground = ink;

            SetText(AuthorText, row.Author);
            SetText(ForwardedText, row.Forwarded);
            ReplyBlock.Visibility = VisibleIf(row.ReplyTitle != null);
            ReplyTitleText.Text = row.ReplyTitle ?? "";
            ReplyBodyText.Text = row.ReplyText ?? "";
            FileBlock.Visibility = VisibleIf(row.FileName != null && row.Album == null); // в альбоме видео показано картинкой
            FileNameText.Text = row.FileName ?? "";
            FileInfoText.Text = row.FileInfo ?? "";
            FileProgress.Visibility = VisibleIf(row.Progress > 0 && row.Album == null);
            FileProgress.Value = row.Progress;
            FileProgress.Foreground = accent;
            PageBlock.Visibility = VisibleIf(!string.IsNullOrEmpty(row.PageTitle) || !string.IsNullOrEmpty(row.PageText));
            SetText(PageTitleText, row.PageTitle);
            SetText(PageBodyText, row.PageText);
            SetText(ErrorText, row.Error);
            TimeText.Text = row.Time + Mark(row.State);
        }

        private static string Mark(MessageState state)
        {
            switch (state)
            {
                case MessageState.Sending:
                    return "  …";
                case MessageState.Failed:
                    return "  !";
                case MessageState.Sent:
                    return "  ✓";
                case MessageState.Read:
                    return "  ✓✓";
                default:
                    return "";
            }
        }

        private void ShowText(MessageRow row)
        {
            if (row.IsService)
            {
                EventText.Text = string.Concat(row.Text.Select(part => part.Text));
                return;
            }
            var caption = row.Caption;
            BodyText.Visibility = VisibleIf(caption.Length > 0);
            FormattedText.Fill(BodyText, caption, row.IsOutgoing ? White : Theme("PhoneAccentBrush"), link => LinkRequested?.Invoke(link));
        }

        private async void ShowPicture(MessageRow row)
        {
            PictureBlock.Visibility = VisibleIf((row.Picture != null || row.IsRound) && row.Album == null);
            if (row.Album != null)
            {
                _loading.Cancel();
                _picture = null;
                PictureImage.Source = PlaceholderImage.Source = null;
                return;
            }
            // Правка подписи или отметка о прочтении не должны перерисовывать картинку.
            if (row.Picture != null && row.Picture.Identity == _picture)
                return;
            _loading.Cancel();
            _loading = new CancellationTokenSource();
            var stop = _loading.Token;
            _picture = row.Picture?.Identity;
            PictureImage.Source = PlaceholderImage.Source = null;
            if (row.IsRound)
                PictureBlock.Width = PictureBlock.Height = row.PictureWidth;
            if (row.Picture == null)
                return;
            PictureBlock.Background = row.IsSticker ? Clear : Shade;
            PictureBlock.Width = row.PictureWidth;
            PictureBlock.Height = row.PictureHeight;
            // Стикеры маленькие, а фото через мобильную сеть можно и не загружать: его откроет нажатие.
            var isWanted = row.IsSticker || PhoneSettings.Current.LoadsPhotosNow || App.Client.IsFileLoaded(row.Picture);
            var loading = isWanted ? Pictures.LoadAsync(row.Picture, row.PictureWidth, stop) : null;
            if (row.Placeholder != null && loading?.IsCompleted != true)
            {
                var placeholder = await Pictures.DecodeAsync(new MemoryStream(row.Placeholder), 0);
                if (!stop.IsCancellationRequested)
                    PlaceholderImage.Source = placeholder;
            }
            var image = loading == null ? null : await loading;
            if (stop.IsCancellationRequested)
                return;
            PictureImage.Source = image;
            if (image != null)
                PlaceholderImage.Source = null;
        }

        private void ShowReactions(MessageRow row)
        {
            ReactionsBlock.Children.Clear();
            var reactions = row.ShownReactions;
            ReactionsBlock.Visibility = VisibleIf(reactions != null);
            if (reactions == null)
                return;
            var isFilled = row.IsOutgoing && !row.IsSticker && !row.IsRound;
            foreach (var reaction in reactions)
            {
                var button = new ReactionButton(reaction, isFilled ? White : Theme("PhoneForegroundBrush"), isFilled ? Shade : Theme("PhoneAccentBrush"));
                button.Tapped += (sender, e) => ReactionRequested?.Invoke((MessageRow)Row, reaction);
                ReactionsBlock.Children.Add(button);
            }
        }

        private void ShowPoll(MessageRow row)
        {
            PollBlock.Show(row.Poll, row.IsOutgoing ? White : Theme("PhoneForegroundBrush"));
        }

        private void ShowButtons(MessageRow row)
        {
            ButtonsBlock.Margin = Bubble.Margin;
            ButtonsBlock.Show(row.Buttons);
        }

        private void OnButtonPressed(BotButton button)
        {
            ButtonRequested?.Invoke((MessageRow)Row, button);
        }

        private void ShowVoice(MessageRow row)
        {
            VoiceBlock.Visibility = VisibleIf(row.Voice != null);
            if (row.Voice == null)
                return;
            VoiceBack.Data = VoiceBars.Draw(row.Voice, VoiceBarsBlock.Height);
            VoiceFront.Data = VoiceBars.Draw(row.Voice, VoiceBarsBlock.Height);
            VoiceLengthText.Text = row.VoiceLength;
            ShowPlayback(row);
        }

        private void ShowRound(MessageRow row)
        {
            VideoHost.Visibility = RoundMask.Visibility = RoundIcon.Visibility = RoundInfo.Visibility = VisibleIf(row.IsRound);
            if (!row.IsRound)
                return;
            RoundTimeText.Foreground = Theme("PhoneForegroundBrush");
            RoundUnheardDot.Fill = Theme("PhoneAccentBrush");
            RoundUnheardDot.Visibility = VisibleIf(row.IsUnheard);
            ShowPlayback(row);
        }

        /// <summary>Вставляет проигрыватель на место картинки кружка.</summary>
        internal void ShowVideo(FrameworkElement player)
        {
            VideoHost.Children.Clear();
            VideoHost.Children.Add(player);
        }

        private void ShowPlayback(MessageRow row)
        {
            if (row.IsRound)
            {
                RoundIcon.Visibility = VisibleIf(!row.IsPlaying);
                RoundTimeText.Text = row.RoundLeft;
                return;
            }
            VoiceIcon.Symbol = row.IsPlaying ? Symbol.Pause : Symbol.Play;
            VoicePlayed.Rect = new Rect(0, 0, VoiceBars.Width * row.Played, VoiceBarsBlock.Height);
        }

        private void OnVoiceTapped(object sender, TappedRoutedEventArgs e)
        {
            VoiceRequested?.Invoke((MessageRow)Row, null);
        }

        private void OnVoiceBarsTapped(object sender, TappedRoutedEventArgs e)
        {
            var row = (MessageRow)Row;
            if (!row.IsPlaying && row.Played == 0)
                return; // ещё не играет: нажатие просто запустит его
            e.Handled = true;
            VoiceRequested?.Invoke(row, e.GetPosition(VoiceBarsBlock).X / VoiceBars.Width);
        }

        private void OnHolding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == Windows.UI.Input.HoldingState.Started)
                MenuRequested?.Invoke(this, (MessageRow)Row);
        }

        private void OnFileTapped(object sender, TappedRoutedEventArgs e)
        {
            FileRequested?.Invoke(this, (MessageRow)Row);
        }

        private void OnReplyTapped(object sender, TappedRoutedEventArgs e)
        {
            ReplyRequested?.Invoke(this, (MessageRow)Row);
        }

        private static Brush Theme(string name)
        {
            return (Brush)Application.Current.Resources[name];
        }

        private static void SetText(TextBlock block, string text)
        {
            block.Text = text ?? "";
            block.Visibility = VisibleIf(!string.IsNullOrEmpty(text));
        }

        private static Visibility VisibleIf(bool condition)
        {
            return condition ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
