using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.Client;
using Golub.Screens;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace Golub.App
{
    /// <summary>Куда открыть переписку.</summary>
    public sealed class ChatAddress
    {
        public ChatAddress(PeerId chat, int messageId = 0, string start = null)
        {
            Chat = chat;
            MessageId = messageId;
            Start = start;
        }

        public PeerId Chat { get; }

        /// <summary>Сообщение, которое нужно показать; 0 — последние.</summary>
        public int MessageId { get; }

        /// <summary>С чем запустить бота; null — просто открыть переписку.</summary>
        public string Start { get; }
    }

    /// <summary>Переписка. Что происходит с сообщениями, решает <see cref="ChatScreen"/>, здесь — показ и прокрутка.</summary>
    public sealed partial class ChatPage : Page
    {
        // За сколько строк до верха загружать следующую часть.
        private const int LoadAhead = 12;

        private ChatScreen _screen;
        private StatusLine _status;
        private ScrollViewer _scroll;
        private bool _isCheckPlanned;
        private bool _isPositioned;
        private MessageRow _scrollTo;

        // Если список прокручен до конца, он там и остаётся: и когда приходит сообщение, и когда открывается клавиатура.
        private bool _isAtEnd;
        private bool _isEndMoved;

        private readonly VoicePlayer _player;
        private readonly RoundPlayer _rounds = new RoundPlayer();
        private readonly DispatcherTimer _recordTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        private VoiceRecorder _recorder;
        private DateTime _recordingSince;
        private bool _isPreparing;
        private bool _isTyping;

        public ChatPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Required; // после просмотра фото прокрутка останется на месте
            Input.PlaceholderText = Texts.WriteHint;
            CancelButton.Label = Texts.Cancel;
            CallButton.Label = Texts.CallAction;
            StickerButton.Label = Texts.StickerLabel;
            _player = new VoicePlayer(VoiceElement);
            _recordTimer.Tick += (sender, e) => ShowRecording();
            PhotoButton.Label = Texts.Photo;
            FileButton.Label = Texts.File;
            SearchButton.Label = Texts.Search;
            InfoButton.Label = Texts.Info;
            RoundButton.Label = Texts.RecordRound;
            ChannelAd.Opened += OnAdOpened;
            ChannelAd.Hidden += () => _screen?.HideAd();
        }

        /// <summary>Открытый чат; пустой, если страница закрыта.</summary>
        internal PeerId Chat
        {
            get { return _screen?.Chat ?? default(PeerId); }
        }

        #region Переходы

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            _status = new StatusLine(App.Client);
            Window.Current.VisibilityChanged += OnVisibilityChanged;
            var address = (ChatAddress)e.Parameter;
            var isReturning = e.NavigationMode == NavigationMode.Back && _screen?.Chat == address.Chat;
            if (isReturning)
            {
                PlanCheck();
                return;
            }

            CloseScreen();
            _isPositioned = false;
            _screen = new ChatScreen(App.Client, address.Chat, address.Start);
            _screen.PropertyChanged += OnScreenChanged;
            _screen.Rows.CollectionChanged += OnRowsChanged;
            List.ItemsSource = _screen.Rows;
            Input.Text = _screen.Draft;
            Refresh();
            var screen = _screen;
            // Без связи загрузка будет ждать, а то, что есть в кэше, видно сразу.
            var unread = screen.FirstUnread;
            if (address.MessageId == 0 && screen.Rows.Count > 0)
                ShowStart();
            await screen.OpenAsync();
            if (screen != _screen)
                return; // пока грузилось, открыли другой чат
            if (address.MessageId != 0)
                await ShowAsync(address.MessageId);
            else if (!_isPositioned || screen.FirstUnread != unread)
                ShowStart();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            Window.Current.VisibilityChanged -= OnVisibilityChanged;
            _status.Dispose();
            _player.Stop();
            _rounds.Stop();
            CancelRecording();
            _screen.SaveDraft(Input.Text);
            if (e.NavigationMode != NavigationMode.Back)
                return;
            CloseScreen();
            NavigationCacheMode = NavigationCacheMode.Disabled;
        }

        private void CloseScreen()
        {
            if (_screen == null)
                return;
            List.ItemsSource = null;
            _screen.Dispose();
            _screen = null;
        }

        // Приложение сворачивают: система может закрыть его совсем, и недописанное пропало бы.
        private void OnVisibilityChanged(object sender, VisibilityChangedEventArgs e)
        {
            if (e.Visible)
            {
                PlanCheck();
                return;
            }
            _screen.SaveDraft(Input.Text);
            CancelRecording(); // в фоне система микрофон всё равно отберёт
        }

        #endregion

        #region Прокрутка

        private void OnListLoaded(object sender, RoutedEventArgs e)
        {
            PlanCheck();
            if (_scroll != null)
                return;
            _scroll = FindScroll(List);
            _scroll.ViewChanged += (s, args) => PlanCheck();
        }

        private static ScrollViewer FindScroll(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                var found = child as ScrollViewer ?? FindScroll(child);
                if (found != null)
                    return found;
            }
            return null;
        }

        private void OnRowsChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            _isEndMoved |= _isAtEnd;
            PlanCheck();
        }

        private void OnListResized(object sender, SizeChangedEventArgs e)
        {
            _isEndMoved |= _isAtEnd;
            PlanCheck();
        }

        private void OnRowShown(ListViewBase sender, ContainerContentChangingEventArgs e)
        {
            PlanCheck();
        }

        // Какие строки видны, известно только после того, как список их расставит.
        private async void PlanCheck()
        {
            if (_isCheckPlanned)
                return;
            _isCheckPlanned = true;
            await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                _isCheckPlanned = false;
                CheckVisible();
            });
        }

        private void CheckVisible()
        {
            var panel = List.ItemsPanelRoot as ItemsStackPanel;
            if (panel == null || _screen == null || _screen.Rows.Count == 0 || !_isPositioned || !Window.Current.Visible)
                return;
            if (_scrollTo != null || _isEndMoved)
            {
                if (_scrollTo != null)
                    List.ScrollIntoView(_scrollTo, ScrollIntoViewAlignment.Leading);
                else
                    List.ScrollIntoView(_screen.Rows.Last());
                _scrollTo = null;
                _isEndMoved = false;
                PlanCheck();
                return;
            }
            ChannelAd.CheckSeen(List);
            var last = panel.LastVisibleIndex;
            _isAtEnd = last == _screen.Rows.Count - 1;
            if (last >= 0 && last < _screen.Rows.Count)
                _screen.Seen(_screen.Rows[last]);
            if (panel.FirstVisibleIndex >= 0 && panel.FirstVisibleIndex < LoadAhead && _screen.HasMore && !_screen.IsLoading)
                LoadOlder();
        }

        private async void LoadOlder()
        {
            await _screen.LoadOlderAsync();
        }

        private void ShowStart()
        {
            ScrollTo(_screen.FirstUnread);
        }

        /// <param name="row">null — в самый конец.</param>
        private void ScrollTo(MessageRow row)
        {
            _scrollTo = row;
            _isAtEnd = _isEndMoved = row == null;
            _isPositioned = true;
            PlanCheck();
        }

        private async Task ShowAsync(int messageId)
        {
            var screen = _screen;
            var row = await screen.FindAsync(messageId);
            if (screen != _screen)
                return;
            if (row != null || !_isPositioned)
                ScrollTo(row);
            if (row == null)
                await new MessageDialog(Texts.MessageNotFound).ShowAsync();
        }

        #endregion

        #region Показ

        private void OnScreenChanged(object sender, PropertyChangedEventArgs e)
        {
            if (sender == _screen) // последние изменения приходят и после закрытия
                Refresh();
        }

        private void Refresh()
        {
            TitleText.Text = _screen.Title ?? "";
            StatusText.Text = _screen.Status ?? "";
            ErrorText.Text = _screen.Error ?? "";
            ErrorText.Visibility = VisibleIf(_screen.Error != null);
            Progress.Visibility = VisibleIf(_screen.IsLoading);
            ChannelAd.Show(_screen.Ad);
            Input.Visibility = VisibleIf(_screen.CanWrite && !IsRecording);
            CannotWriteText.Text = _screen.Note ?? "";
            CannotWriteText.Visibility = VisibleIf(_screen.Note != null);
            JoinButton.Content = _screen.JoinTitle;
            JoinButton.Visibility = VisibleIf(_screen.JoinTitle != null);
            JoinButton.IsEnabled = !_screen.IsJoining;
            RoundButton.Visibility = VisibleIf(_screen.CanWrite && !_screen.IsEditing);
            LeaveButton.Label = _screen.LeaveTitle ?? "";
            LeaveButton.Visibility = VisibleIf(_screen.LeaveTitle != null);
            StickerButton.IsEnabled = PhotoButton.IsEnabled = FileButton.IsEnabled = _screen.CanWrite && !_screen.IsEditing;
            StickerButton.Visibility = PhotoButton.Visibility = FileButton.Visibility = VisibleIf(!IsRecording);
            CancelButton.Visibility = RecordingText.Visibility = VisibleIf(IsRecording);
            RefreshSend();
            CommandsButton.Visibility = VisibleIf(_screen.Commands.Count > 0 && _screen.CanWrite && !IsRecording && !_screen.IsEditing);
            KeyboardButtons.Show(_screen.Keyboard);
            KeyboardBlock.Visibility = VisibleIf(_screen.Keyboard != null && _screen.CanWrite && !_isTyping && !IsRecording);
            TargetBlock.Visibility = VisibleIf(_screen.Target != null);
            if (_screen.Target == null)
                return;
            TargetTitleText.Text = _screen.TargetTitle;
            TargetBodyText.Text = _screen.TargetText;
        }

        /// <summary>Пишется голосовое или уже готовится к отправке.</summary>
        private bool IsRecording
        {
            get { return _recorder != null || _isPreparing; }
        }

        // Одна кнопка на всё: пока поле пустое, она записывает голос.
        private bool IsMicrophone
        {
            get { return !IsRecording && !_screen.IsEditing && Input.Text.Trim() == ""; }
        }

        private void RefreshSend()
        {
            var symbol = _screen.IsEditing ? Symbol.Accept : IsMicrophone ? Symbol.Microphone : Symbol.Send;
            if ((SendButton.Icon as SymbolIcon)?.Symbol != symbol)
                SendButton.Icon = new SymbolIcon(symbol);
            SendButton.Label = _screen.IsEditing ? Texts.Save : IsMicrophone ? Texts.RecordVoice : Texts.Send;
            SendButton.IsEnabled = _screen.CanWrite && !_isPreparing && (!_screen.IsEditing || Input.Text.Trim() != "");
        }

        private static Visibility VisibleIf(bool condition)
        {
            return condition ? Visibility.Visible : Visibility.Collapsed;
        }

        #endregion

        #region Отправка

        private void OnTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_screen == null)
                return;
            _screen.Typed(Input.Text);
            CallButton.Visibility = VisibleIf(_screen.CanCall);
            RefreshSend();
        }

        private async void OnSend(object sender, RoutedEventArgs e)
        {
            if (_recorder != null)
            {
                await SendVoiceAsync();
                return;
            }
            if (IsMicrophone)
            {
                await StartRecordingAsync();
                return;
            }
            var text = Input.Text;
            // Поле очищается сразу: пока правка идёт на сервер, вторая копия по повторному нажатию не нужна.
            Input.Text = "";
            _isAtEnd |= !_screen.IsEditing; // своё новое сообщение хочется увидеть, где бы ни стоял список
            var screen = _screen;
            if (!await screen.SubmitAsync(text) && screen == _screen && Input.Text == "")
                Input.Text = text;
        }

        private async Task StartRecordingAsync()
        {
            _player.Stop();
            var recorder = _recorder = new VoiceRecorder();
            _recordingSince = DateTime.UtcNow;
            ShowRecording();
            Refresh();
            try
            {
                await recorder.StartAsync();
                if (recorder != _recorder)
                    return; // пока микрофон включался, запись отменили или уже отправляют
                _recordingSince = DateTime.UtcNow;
                _recordTimer.Start();
            }
            catch (Exception)
            {
                if (recorder != _recorder)
                    return;
                CancelRecording();
                await new MessageDialog(Texts.NoMicrophone).ShowAsync();
            }
        }

        private void ShowRecording()
        {
            RecordingText.Text = _isPreparing ? Texts.PreparingVoice : Texts.Recording + (DateTime.UtcNow - _recordingSince).ToString(@"m\:ss");
        }

        private async Task SendVoiceAsync()
        {
            var recorder = _recorder;
            var screen = _screen;
            _recordTimer.Stop();
            _recorder = null;
            _isPreparing = true;
            ShowRecording();
            Refresh();
            try
            {
                var wave = await recorder.StopAsync();
                var recording = await Task.Run(() => VoiceWriter.Encode(wave, CancellationToken.None));
                _isAtEnd = true;
                await screen.SendVoiceAsync(recording);
            }
            catch (FormatException)
            {
                // Кнопку отпустили раньше, чем что-то записалось.
            }
            catch (Exception)
            {
                await recorder.CancelAsync();
                await new MessageDialog(Texts.NoMicrophone).ShowAsync();
            }
            _isPreparing = false;
            if (_screen != null)
                Refresh();
        }

        private void OnCancelRecording(object sender, RoutedEventArgs e)
        {
            CancelRecording();
        }

        private async void CancelRecording()
        {
            var recorder = _recorder;
            if (recorder == null)
                return;
            _recordTimer.Stop();
            _recorder = null;
            if (_screen != null)
                Refresh();
            await recorder.CancelAsync();
        }

        private void OnSendSticker(object sender, RoutedEventArgs e)
        {
            var screen = _screen;
            Frame.Navigate(typeof(StickersPage), new StickerRequest(sticker =>
            {
                _isAtEnd = true;
                screen.SendSticker(sticker);
            }));
        }

        private void OnSendPhoto(object sender, RoutedEventArgs e)
        {
            PhoneFiles.Pick(_screen.Chat, true);
        }

        private void OnSendFile(object sender, RoutedEventArgs e)
        {
            PhoneFiles.Pick(_screen.Chat, false);
        }

        /// <summary>Пользователь выбрал фото или файл. То, что написано в поле ввода, станет подписью.</summary>
        internal async Task SendAsync(IReadOnlyList<StorageFile> files, bool isPhoto)
        {
            var caption = Input.Text;
            Input.Text = "";
            var screen = _screen;
            _isAtEnd = true;
            var photos = new List<Stream>();
            var others = new List<StorageFile>();
            if (isPhoto)
            {
                SetPreparing(Texts.PreparingPhotos);
                foreach (var file in files)
                {
                    var photo = await PhoneFiles.ShrinkAsync(file);
                    if (photo != null)
                        photos.Add(photo);
                    else
                        others.Add(file); // картинку, которую телефон не понял, отправляем как есть
                }
                SetPreparing(null);
            }
            else
            {
                others.AddRange(files);
            }

            var isSent = true;
            if (photos.Count == 1)
                using (photos[0])
                    isSent = await screen.SendFileAsync(photos[0], "photo.jpg", "image/jpeg", true, caption);
            else if (photos.Count > 1)
                isSent = await screen.SendPhotosAsync(photos.Select(photo => (Func<Task<Stream>>)(() => Task.FromResult(photo))).ToArray(), caption);
            foreach (var file in others)
                using (var content = await file.OpenStreamForReadAsync())
                    isSent &= await screen.SendFileAsync(content, file.Name, FileNames.MimeTypeOf(file.Name), false, photos.Count == 0 && file == others[0] ? caption : "");
            if (!isSent && screen == _screen && Input.Text == "")
                Input.Text = caption;
        }

        /// <param name="text">Чем занято приложение; null — уже ничем.</param>
        private void SetPreparing(string text)
        {
            _isPreparing = text != null;
            if (_screen == null)
                return;
            RecordingText.Text = text ?? "";
            Refresh();
        }

        private void OnRecordRound(object sender, RoutedEventArgs e)
        {
            _player.Stop();
            _rounds.Stop();
            var screen = _screen;
            Frame.Navigate(typeof(RoundPage), new RoundRequest(async video =>
            {
                _isAtEnd = true;
                await screen.SendRoundAsync(video);
            }));
        }

        private void OnTargetClosed(object sender, RoutedEventArgs e)
        {
            if (_screen.IsEditing)
                Input.Text = "";
            _screen.StopTargeting();
        }

        #endregion

        #region Действия с сообщением

        private void OnMenu(MessageView view, MessageRow row)
        {
            var menu = new MenuFlyout();
            if (row.State == MessageState.Failed)
                Add(menu, Texts.ResendAction, () => _screen.Resend(row));
            if (_screen.CanReact(row))
                Add(menu, Texts.ReactAction, () => ChooseReactionAsync(view, row));
            if (_screen.CanReply(row))
                Add(menu, Texts.ReplyAction, () => _screen.Reply(row));
            if (row.CaptionText != "")
                Add(menu, Texts.CopyAction, () => SettingsHost.Current.ShowTextAsync(row.CaptionText));
            if (_screen.CanForward(row))
                Add(menu, Texts.ForwardAction, () => Frame.Navigate(typeof(ChatsPage), new ForwardRequest(_screen, row)));
            if (_screen.CanEdit(row))
                Add(menu, Texts.EditAction, () =>
                {
                    _screen.Edit(row);
                    Input.Text = _screen.Target.PlainText;
                    Input.SelectionStart = Input.Text.Length;
                    Input.Focus(FocusState.Programmatic);
                });
            if (_screen.CanRetract(row))
                Add(menu, Texts.RetractVote, () => _screen.RetractAsync(row));
            if (_screen.CanSeeReactions(row))
                Add(menu, Texts.WhoReacted, () => ShowWhoReactedAsync(row));
            if (_screen.CanDeleteForEveryone(row))
            {
                Add(menu, Texts.DeleteForMe, () => _screen.DeleteAsync(row, false));
                Add(menu, Texts.DeleteForAll, () => _screen.DeleteAsync(row, true));
            }
            else if (_screen.CanDelete(row))
            {
                Add(menu, Texts.DeleteAction, () => _screen.DeleteAsync(row, true));
            }
            menu.ShowAt(view);
        }

        private static void Add(MenuFlyout menu, string text, Action action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (sender, e) => action();
            menu.Items.Add(item);
        }

        private static void Add(MenuFlyout menu, string text, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += async (sender, e) => await action();
            menu.Items.Add(item);
        }

        private async Task ChooseReactionAsync(MessageView view, MessageRow row)
        {
            var screen = _screen;
            var icons = await screen.GetReactionsAsync();
            if (screen != _screen)
                return;
            if (icons.Length == 0)
            {
                await new MessageDialog(screen.Error ?? Texts.NoReactions).ShowAsync();
                return;
            }
            var list = new GridView { ItemsSource = icons, SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, ItemTemplate = (DataTemplate)Resources["ReactionTemplate"], MaxHeight = 330 };
            var flyout = new Flyout { Content = list, Placement = FlyoutPlacementMode.Top };
            list.ItemClick += async (sender, e) =>
            {
                flyout.Hide();
                await screen.ReactAsync(row, (ReactionIcon)e.ClickedItem);
            };
            flyout.ShowAt(this);
        }

        private async void OnReaction(MessageRow row, ReactionRow reaction)
        {
            if (reaction.CanToggle && _screen.CanReact(row))
                await _screen.ReactAsync(row, reaction);
        }

        private async Task ShowWhoReactedAsync(MessageRow row)
        {
            var who = await _screen.GetWhoReactedAsync(row);
            if (who != null)
                await new ContentDialog
                {
                    Title = Texts.WhoReacted,
                    Content = new ScrollViewer { Content = new TextBlock { Text = string.Join("\n", who), FontSize = 20, TextWrapping = TextWrapping.Wrap } },
                    PrimaryButtonText = Texts.Close,
                    FullSizeDesired = true,
                }.ShowAsync();
        }

        private async void OnFile(MessageView view, MessageRow row)
        {
            if (row.File == null || row.Voice != null || row.Progress > 0)
                return;
            if (row.IsRound)
            {
                await PlayRoundAsync(view, row);
                return;
            }
            if (row.FileName == null)
            {
                // Соседние фото альбома можно листать, не возвращаясь в переписку.
                var album = (view.Row as MessageRow)?.Album;
                var photos = album == null ? new[] { row.File } : album.Where(tile => tile.Row.VideoLength == null).Select(tile => tile.Row.File).ToArray();
                Frame.Navigate(typeof(PhotoPage), new PhotoSet(photos, Array.IndexOf(photos, row.File)));
                return;
            }
            var stream = await _screen.OpenFileAsync(row);
            if (stream != null)
                using (stream)
                    await PhoneFiles.LaunchAsync(stream, FileNames.Safe(row.File, row.Id));
        }

        private async Task PlayRoundAsync(MessageView view, MessageRow row)
        {
            var screen = _screen;
            _player.Stop();
            var canPlay = await _rounds.ToggleAsync(view, row, () => screen.OpenFileAsync(row));
            if (row.IsPlaying)
                screen.Listened(row);
            if (canPlay || screen != _screen)
                return;
            // Такое видео телефон здесь не осилил: может быть, справится его собственная программа.
            var stream = await screen.OpenFileAsync(row);
            if (stream != null)
                using (stream)
                    await PhoneFiles.LaunchAsync(stream, FileNames.Safe(row.File, row.Id));
        }

        private async void OnVoice(MessageRow row, double? share)
        {
            var screen = _screen;
            _rounds.Stop();
            await _player.ToggleAsync(row, share, () => screen.OpenFileAsync(row));
            if (row.IsPlaying)
                screen.Listened(row);
        }

        private async void OnReplyShown(MessageView view, MessageRow row)
        {
            await ShowAsync(row.ReplyToId);
        }

        private async void OnLink(TextPart link)
        {
            await OpenAsync(link, link.IsMasked, false);
        }

        private async void OnAdOpened(TextPart link)
        {
            await OpenAsync(link, AdRow.NeedsQuestion(link), true);
        }

        /// <param name="toChat">Открыть сразу переписку, а не сведения о чате.</param>
        private async Task OpenAsync(TextPart link, bool needsQuestion, bool toChat)
        {
            if (link.Proxy != null)
            {
                await ProxySettings.OfferAsync(App.Client, SettingsHost.Current, link.Proxy);
                return;
            }
            if (link.Command != null)
            {
                _screen.SendCommand(link.Command);
                return;
            }
            if (link.Invite != null)
            {
                var invited = await _screen.AcceptInviteAsync(SettingsHost.Current, link.Invite);
                if (!invited.IsEmpty && Frame.Content == this) // пока сервер отвечал, со страницы могли уйти
                    Frame.Navigate(typeof(ChatPage), new ChatAddress(invited));
                return;
            }
            if (link.Link != null)
            {
                if (!needsQuestion || await ConfirmAsync(link.Link.AbsoluteUri))
                    await Windows.System.Launcher.LaunchUriAsync(link.Link);
                return;
            }
            var chat = await _screen.FindMentionedAsync(link);
            if (chat.IsEmpty)
                return;
            if (toChat || link.MessageId != 0 || link.Start != null)
                Frame.Navigate(typeof(ChatPage), new ChatAddress(chat, link.MessageId, link.Start));
            else
                Frame.Navigate(typeof(ProfilePage), chat);
        }

        private async void OnCommands(object sender, RoutedEventArgs e)
        {
            var screen = _screen;
            var commands = screen.Commands;
            var chosen = await SettingsHost.Current.ChooseAsync(Texts.BotCommands, commands.Select(command => command.Name + "\n" + command.Description).ToArray(), -1);
            if (chosen >= 0 && screen == _screen)
                screen.SendCommand(commands[chosen].Full);
        }

        private async void OnBotButton(MessageRow row, BotButton button)
        {
            await PressAsync(row, button);
        }

        private async void OnPoll(MessageRow row, PollOption option)
        {
            if (option == null)
                await _screen.VoteAsync(row);
            else
                await _screen.ChooseAsync(row, option);
        }

        private async void OnKey(BotButton button)
        {
            await PressAsync(null, button);
        }

        private async Task PressAsync(MessageRow row, BotButton button)
        {
            var screen = _screen;
            var link = await screen.PressAsync(SettingsHost.Current, row, button);
            // Пока бот отвечал, могли открыть другой чат. А адрес сайта на кнопке не написан, поэтому сначала его видно в вопросе.
            if (link != null && screen == _screen && Frame.Content == this)
                await OpenAsync(link, AdRow.NeedsQuestion(link), false);
        }

        private void OnInputFocus(object sender, RoutedEventArgs e)
        {
            _isTyping = Input.FocusState != FocusState.Unfocused;
            if (_screen != null)
                Refresh();
        }

        private static async Task<bool> ConfirmAsync(string address)
        {
            var open = new UICommand(Texts.Open);
            var question = new MessageDialog(address, Texts.OpenLinkTitle);
            question.Commands.Add(open);
            question.Commands.Add(new UICommand(Texts.Cancel));
            return await question.ShowAsync() == open;
        }

        private void OnHeaderTapped(object sender, TappedRoutedEventArgs e)
        {
            Frame.Navigate(typeof(ProfilePage), _screen.Chat);
        }

        private async void OnJoin(object sender, RoutedEventArgs e)
        {
            await _screen.JoinAsync();
        }

        private async void OnLeave(object sender, RoutedEventArgs e)
        {
            var screen = _screen;
            // Пока сервер отвечал, со страницы могли уйти.
            if (await screen.LeaveAsync(SettingsHost.Current) && screen == _screen && Frame.Content == this)
                SettingsHost.Current.Close();
        }

        private void OnCall(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(CallPage), new CallAddress(_screen.Chat));
        }

        private void OnInfo(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(ProfilePage), _screen.Chat);
        }

        private void OnSearch(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(SearchPage), _screen.Chat);
        }

        #endregion
    }
}
