using System;
using System.ComponentModel;
using System.Linq;
using Golub.Screens;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Golub.App
{
    /// <summary>Опрос в сообщении: вопрос, ответы и результаты.</summary>
    public sealed class PollView : UserControl
    {
        private readonly StackPanel _panel = new StackPanel();
        private PollRow _poll;
        private Brush _ink;

        public PollView()
        {
            Content = _panel;
            Visibility = Visibility.Collapsed;
        }

        /// <summary>Нажат ответ.</summary>
        internal event Action<PollOption> OptionChosen;

        /// <summary>Нажато «голосовать»: в опросе с несколькими ответами.</summary>
        internal event Action VoteRequested;

        /// <param name="poll">null — опроса нет.</param>
        /// <param name="ink">Цвет текста сообщения.</param>
        public void Show(PollRow poll, Brush ink)
        {
            foreach (var option in _poll?.Options ?? new PollOption[0])
                option.PropertyChanged -= OnSelected;
            _panel.Children.Clear();
            _poll = poll;
            _ink = ink;
            Visibility = poll == null ? Visibility.Collapsed : Visibility.Visible;
            if (poll == null)
                return;
            _panel.Children.Add(new TextBlock { Text = poll.Question, FontSize = 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = ink });
            _panel.Children.Add(Small(poll.Kind));
            foreach (var option in poll.Options)
            {
                _panel.Children.Add(ViewOf(option));
                option.PropertyChanged += OnSelected;
            }
            if (poll.CanVote && poll.IsMultiple)
            {
                var vote = new Button { Content = Texts.Vote, HorizontalAlignment = HorizontalAlignment.Stretch, Foreground = ink, BorderBrush = ink };
                vote.Click += (sender, e) => VoteRequested?.Invoke();
                _panel.Children.Add(vote);
            }
            if (poll.Explanation != null)
                _panel.Children.Add(new TextBlock { Text = poll.Explanation, FontSize = 16, FontStyle = FontStyle.Italic, TextWrapping = TextWrapping.Wrap, Foreground = ink, Margin = new Thickness(0, 4, 0, 4) });
            _panel.Children.Add(Small(poll.Total));
        }

        private TextBlock Small(string text)
        {
            return new TextBlock { Text = text, FontSize = 15, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Foreground = _ink, Margin = new Thickness(0, 0, 0, 4) };
        }

        private FrameworkElement ViewOf(PollOption option)
        {
            var line = new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var mark = new TextBlock { Text = MarkOf(option), FontSize = 18, Foreground = _ink };
            var text = new TextBlock { Text = option.Text, FontSize = 18, TextWrapping = TextWrapping.Wrap, Foreground = _ink };
            var percent = new TextBlock { Text = option.Percent, FontSize = 16, Foreground = _ink, Margin = new Thickness(8, 2, 0, 0) };
            Grid.SetColumn(text, 1);
            Grid.SetColumn(percent, 2);
            line.Children.Add(mark);
            line.Children.Add(text);
            line.Children.Add(percent);

            // Без фона нажатия мимо букв не ловятся.
            var view = new StackPanel { Background = new SolidColorBrush(Windows.UI.Colors.Transparent), Margin = new Thickness(0, 5, 0, 5), Tag = option };
            view.Children.Add(line);
            if (option.Share != null)
                view.Children.Add(new ProgressBar { Maximum = 1, Value = option.Share.Value, Foreground = _ink, Margin = new Thickness(26, 2, 0, 0) });
            view.Tapped += (sender, e) => OptionChosen?.Invoke(option);
            return view;
        }

        private string MarkOf(PollOption option)
        {
            if (option.IsCorrect)
                return "✓";
            if (option.IsChosen)
                return IsQuizAnswered ? "✗" : "✓";
            return !_poll.CanVote ? "" : option.IsSelected ? "●" : "○";
        }

        // Верный ответ известен — значит, это викторина, и выбранный неверный нужно зачеркнуть.
        private bool IsQuizAnswered
        {
            get { return _poll.Options.Any(option => option.IsCorrect); }
        }

        private void OnSelected(object sender, PropertyChangedEventArgs e)
        {
            foreach (var child in _panel.Children)
            {
                var view = child as StackPanel;
                if (view != null && view.Tag == sender)
                    ((TextBlock)((Grid)view.Children[0]).Children[0]).Text = MarkOf((PollOption)sender);
            }
        }
    }
}
