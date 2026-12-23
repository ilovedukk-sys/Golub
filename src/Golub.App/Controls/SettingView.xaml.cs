using System.ComponentModel;
using Golub.Screens;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace Golub.App
{
    /// <summary>Строка в настройках: заголовок, пояснение, действие или переключатель.</summary>
    public sealed partial class SettingView : UserControl
    {
        /// <summary>Что показывать: <see cref="SettingItem"/>.</summary>
        public static readonly DependencyProperty ItemProperty =
            DependencyProperty.Register("Item", typeof(object), typeof(SettingView), new PropertyMetadata(null, OnItemChanged));

        public SettingView()
        {
            InitializeComponent();
        }

        public object Item
        {
            get { return GetValue(ItemProperty); }
            set { SetValue(ItemProperty, value); }
        }

        private static void OnItemChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var view = (SettingView)sender;
            var old = e.OldValue as SettingItem;
            if (old != null)
                old.PropertyChanged -= view.OnChanged;
            var item = e.NewValue as SettingItem;
            if (item == null)
                return;
            item.PropertyChanged += view.OnChanged;
            view.Show(item);
        }

        private void OnChanged(object sender, PropertyChangedEventArgs e)
        {
            Show((SettingItem)sender);
        }

        private void Show(SettingItem item)
        {
            TitleText.Text = item.Title;
            TitleText.FontSize = item.Kind == SettingKind.Header ? 19 : item.Kind == SettingKind.Note ? 17 : 23;
            TitleText.FontWeight = item.Kind == SettingKind.Header ? FontWeights.SemiBold : FontWeights.Normal;
            TitleText.Foreground = (Brush)Application.Current.Resources[item.Kind == SettingKind.Header ? "PhoneAccentBrush" : item.Kind == SettingKind.Note ? "PhoneMidBrush" : "PhoneForegroundBrush"];
            Words.Margin = new Thickness(19, item.Kind == SettingKind.Header ? 20 : 8, 12, item.Kind == SettingKind.Header ? 2 : 8);
            ValueText.Text = item.Value ?? "";
            ValueText.Visibility = item.Value == null ? Visibility.Collapsed : Visibility.Visible;
            Switch.Visibility = item.Kind == SettingKind.Toggle ? Visibility.Visible : Visibility.Collapsed;
            Switch.IsOn = item.IsOn;
        }

        private void OnTapped(object sender, TappedRoutedEventArgs e)
        {
            var item = (SettingItem)Item;
            if (item.Kind == SettingKind.Action || item.Kind == SettingKind.Toggle)
                (App.Frame.Content as SettingsPage)?.Activate(item);
        }
    }
}
