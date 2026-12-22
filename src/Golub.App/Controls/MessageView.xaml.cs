using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using Golub.Screens;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace Golub.App
{
    public delegate void MessageHandler(MessageView view, MessageRow row);
    public delegate void LinkHandler(TextPart link);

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

        private CancellationTokenSource _loading = new CancellationTokenSource();
        private string _picture;

        public MessageView()
        {
            InitializeComponent();
            UnreadText.Text = Texts.NewMessages;
        }

        /// <summary>Сообщение удерживают: нужно показать меню.</summary>
        public event MessageHandler MenuRequested;

        /// <summary>Нажата картинка или файл.</summary>
        public event MessageHandler FileRequested;

        /// <summary>Нажата цитата: нужно показать исходное сообщение.</summary>
        public event MessageHandler ReplyRequested;

        public event LinkHandler LinkRequested;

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
            view.Show(row);
            view.ShowText(row);
            view.ShowPicture(row);
        }

        private void OnChanged(object sender, PropertyChangedEventArgs e)
        {
            var row = (MessageRow)sender;
            if (e.PropertyName == "Text")
                ShowText(row);
            else if (e.PropertyName == "Picture")
                ShowPicture(row);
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
            var ink = isMine ? White : Theme("PhoneForegroundBrush");
            var accent = isMine ? White : Theme("PhoneAccentBrush");
            Bubble.Background = isMine ? Theme("PhoneAccentBrush") : Theme("PhoneChromeBrush");
            Bubble.HorizontalAlignment = isMine ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            Bubble.Margin = new Thickness(isMine ? OppositeMargin : SideMargin, 3, isMine ? SideMargin : OppositeMargin, 3);
            foreach (var text in new[] { ForwardedText, ReplyBodyText, FileNameText, FileInfoText, PageBodyText, TimeText })
                text.Foreground = ink;
            foreach (var text in new[] { AuthorText, ReplyTitleText, PageTitleText })
                text.Foreground = accent;
            BodyText.Foreground = ink;
            FileIcon.Foreground = ink;
            ReplyBlock.BorderBrush = PageBlock.BorderBrush = accent;
            // На цвете темы красный текст не прочитать.
            ErrorText.Foreground = ink;

            SetText(AuthorText, row.Author);
            SetText(ForwardedText, row.Forwarded);
            ReplyBlock.Visibility = VisibleIf(row.ReplyTitle != null);
            ReplyTitleText.Text = row.ReplyTitle ?? "";
            ReplyBodyText.Text = row.ReplyText ?? "";
            FileBlock.Visibility = VisibleIf(row.FileName != null);
            FileNameText.Text = row.FileName ?? "";
            FileInfoText.Text = row.FileInfo ?? "";
            FileProgress.Visibility = VisibleIf(row.Progress > 0);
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
            BodyText.Blocks.Clear();
            BodyText.Visibility = VisibleIf(row.Text.Length > 0);
            if (row.Text.Length == 0)
                return;
            var paragraph = new Paragraph();
            foreach (var part in row.Text)
                paragraph.Inlines.Add(Create(part, row.IsOutgoing));
            BodyText.Blocks.Add(paragraph);
        }

        private Inline Create(TextPart part, bool isOutgoing)
        {
            var run = new Run { Text = part.Text };
            if ((part.Style & TextStyle.Bold) != 0)
                run.FontWeight = FontWeights.SemiBold;
            if ((part.Style & TextStyle.Italic) != 0)
                run.FontStyle = FontStyle.Italic;
            if ((part.Style & TextStyle.Code) != 0)
                run.FontFamily = new FontFamily("Courier New");
            if (part.IsLink)
            {
                var link = new Hyperlink { Foreground = isOutgoing ? White : Theme("PhoneAccentBrush") };
                link.Inlines.Add(run);
                link.Click += (sender, e) => LinkRequested?.Invoke(part);
                return link;
            }
            if ((part.Style & TextStyle.Underline) == 0)
                return run;
            var underline = new Underline();
            underline.Inlines.Add(run);
            return underline;
        }

        private async void ShowPicture(MessageRow row)
        {
            PictureBlock.Visibility = VisibleIf(row.Picture != null);
            // Правка подписи или отметка о прочтении не должны перерисовывать картинку.
            if (row.Picture != null && row.Picture.Identity == _picture)
                return;
            _loading.Cancel();
            _loading = new CancellationTokenSource();
            var stop = _loading.Token;
            _picture = row.Picture?.Identity;
            PictureImage.Source = PlaceholderImage.Source = null;
            if (row.Picture == null)
                return;
            PictureBlock.Width = row.PictureWidth;
            PictureBlock.Height = row.PictureHeight;
            var loading = Pictures.LoadAsync(row.Picture, row.PictureWidth, stop);
            if (row.Placeholder != null && !loading.IsCompleted)
            {
                var placeholder = await Pictures.DecodeAsync(new MemoryStream(row.Placeholder), 0);
                if (!stop.IsCancellationRequested)
                    PlaceholderImage.Source = placeholder;
            }
            var image = await loading;
            if (stop.IsCancellationRequested)
                return;
            PictureImage.Source = image;
            if (image != null)
                PlaceholderImage.Source = null;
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
