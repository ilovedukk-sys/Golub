using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Golub.Client;
using Golub.Screens;
using Windows.System.Display;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Golub.App
{
    /// <summary>С кем говорить.</summary>
    public sealed class CallAddress
    {
        /// <param name="incoming">Входящий вызов; null — звоним сами.</param>
        public CallAddress(PeerId peer, TelegramCall incoming = null)
        {
            Peer = peer;
            Incoming = incoming;
        }

        public PeerId Peer { get; }
        public TelegramCall Incoming { get; }
    }

    /// <summary>Телефонный разговор. Уход со страницы вешает трубку.</summary>
    public sealed partial class CallPage : Page
    {
        // Столько после отбоя видно, чем всё закончилось.
        private static readonly TimeSpan EndShown = TimeSpan.FromSeconds(3);

        private readonly DisplayRequest _display = new DisplayRequest();
        private readonly Ringer _ringer;
        private CallScreen _screen;
        private string _ringing;

        public CallPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Disabled;
            _ringer = new Ringer(RingElement);
            EmojiNote.Text = Texts.CompareEmoji;
            MuteButton.Content = Texts.Microphone;
            SpeakerButton.Content = Texts.Speaker;
            AnswerButton.Content = Texts.Answer;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            var address = (CallAddress)e.Parameter;
            _display.RequestActive(); // с погасшим экраном система остановила бы приложение вместе с разговором
            _screen = new CallScreen(App.Client, new PhoneCallDevice(), address.Peer, address.Incoming);
            _screen.PropertyChanged += OnChanged;
            Photo.Peer = _screen.Header;
            Refresh();
            if (address.Incoming == null)
                await _screen.StartAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _ringer.Stop();
            _display.RequestRelease();
            _screen.PropertyChanged -= OnChanged;
            _screen.Dispose();
        }

        private async void OnChanged(object sender, PropertyChangedEventArgs e)
        {
            Refresh();
            if (e.PropertyName != "IsEnded")
                return;
            await Task.Delay(EndShown);
            // Причину неудачи пусть дочитают сами.
            if (Frame?.Content == this && _screen.Error == null && Frame.CanGoBack)
                Frame.GoBack();
        }

        private void Refresh()
        {
            TitleText.Text = _screen.Header.Title;
            StatusText.Text = _screen.Status;
            EmojiText.Text = _screen.Emoji ?? "";
            EmojiBlock.Visibility = VisibleIf(_screen.Emoji != null && !_screen.IsEnded);
            QualityText.Text = _screen.Quality ?? "";
            ErrorText.Text = _screen.Error ?? "";
            TalkButtons.Visibility = VisibleIf(!_screen.CanAnswer && !_screen.IsEnded);
            MuteButton.Opacity = _screen.IsMuted ? 0.4 : 1;
            SpeakerButton.Opacity = _screen.IsSpeaker ? 1 : 0.4;
            AnswerButton.Visibility = VisibleIf(_screen.CanAnswer);
            AnswerColumn.Width = new GridLength(_screen.CanAnswer ? 1 : 0, GridUnitType.Star);
            HangUpButton.Content = _screen.IsEnded ? Texts.Close : _screen.CanAnswer ? Texts.Decline : Texts.HangUp;
            Ring(_screen.IsEnded || _screen.Emoji != null ? null : _screen.CanAnswer ? "in" : _screen.IsWaiting ? "out" : null);
        }

        private void Ring(string kind)
        {
            if (_ringing == kind)
                return;
            _ringing = kind;
            _ringer.Stop();
            if (kind == "in")
                _ringer.PlayIncoming();
            else if (kind == "out")
                _ringer.PlayOutgoing();
        }

        private async void OnAnswer(object sender, RoutedEventArgs e)
        {
            await _screen.AnswerAsync();
        }

        private void OnHangUp(object sender, RoutedEventArgs e)
        {
            if (!_screen.IsEnded)
                _screen.HangUp();
            else if (Frame.CanGoBack)
                Frame.GoBack();
        }

        private void OnMute(object sender, RoutedEventArgs e)
        {
            _screen.ToggleMuted();
        }

        private void OnSpeaker(object sender, RoutedEventArgs e)
        {
            _screen.ToggleSpeaker();
        }

        private static Visibility VisibleIf(bool condition)
        {
            return condition ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
