using System.ComponentModel;
using System.Linq;
using Golub.Screens;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Golub.App
{
    public delegate void BotButtonHandler(BotButton button);

    /// <summary>Кнопки бота. В ряду они одной ширины, а рядов бывает сколько угодно.</summary>
    public sealed class BotButtonsView : UserControl
    {
        private readonly StackPanel _rows = new StackPanel();
        private BotButton[][] _shown;

        public BotButtonsView()
        {
            Content = _rows;
            Visibility = Visibility.Collapsed;
        }

        public event BotButtonHandler Pressed;

        /// <param name="buttons">Кнопки по рядам; null — убрать.</param>
        public void Show(BotButton[][] buttons)
        {
            if (_shown == buttons)
                return;
            foreach (var button in (_shown ?? new BotButton[0][]).SelectMany(row => row))
                button.PropertyChanged -= OnChanged;
            _rows.Children.Clear();
            _shown = buttons;
            Visibility = buttons == null ? Visibility.Collapsed : Visibility.Visible;
            foreach (var row in buttons ?? new BotButton[0][])
                _rows.Children.Add(RowOf(row));
        }

        private Grid RowOf(BotButton[] buttons)
        {
            var row = new Grid();
            for (var i = 0; i < buttons.Length; i++)
            {
                var button = buttons[i];
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var text = new TextBlock
                {
                    Text = button.Text, FontSize = 17, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxLines = 3,
                    TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                };
                var frame = new Border
                {
                    Child = text, Tag = button, MinHeight = 44, Margin = new Thickness(i == 0 ? 0 : 2, 2, i == buttons.Length - 1 ? 0 : 2, 2), Padding = new Thickness(6, 8, 6, 8),
                    Background = (Brush)Application.Current.Resources["PhoneChromeBrush"], BorderThickness = new Thickness(2), BorderBrush = FrameOf(button.Look),
                    Opacity = OpacityOf(button),
                };
                frame.Tapped += (sender, e) =>
                {
                    e.Handled = true;
                    Pressed?.Invoke(button);
                };
                button.PropertyChanged += OnChanged;
                Grid.SetColumn(frame, i);
                row.Children.Add(frame);
            }
            return row;
        }

        private void OnChanged(object sender, PropertyChangedEventArgs e)
        {
            var frame = _rows.Children.Cast<Grid>().SelectMany(row => row.Children).Cast<Border>().FirstOrDefault(item => item.Tag == sender);
            if (frame != null)
                frame.Opacity = OpacityOf((BotButton)sender);
        }

        private static double OpacityOf(BotButton button)
        {
            return button.IsBusy || !button.IsEnabled ? 0.5 : 1;
        }

        private static Brush FrameOf(BotButtonLook look)
        {
            switch (look)
            {
                case BotButtonLook.Danger:
                    return new SolidColorBrush(Color.FromArgb(0xFF, 0xE5, 0x14, 0x00));
                case BotButtonLook.Success:
                    return new SolidColorBrush(Color.FromArgb(0xFF, 0x33, 0x99, 0x33));
                default:
                    return (Brush)Application.Current.Resources[look == BotButtonLook.Primary ? "PhoneAccentBrush" : "PhoneChromeBrush"];
            }
        }
    }
}
