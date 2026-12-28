using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Golub.Client;
using Golub.Screens;
using Windows.Devices.Geolocation;
using Windows.Storage;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace Golub.App
{
    /// <summary>Открытые разделы настроек и вопросы пользователю. Страницы сменяются, а этот объект один.</summary>
    internal sealed class SettingsHost : ISettingsHost
    {
        public static readonly SettingsHost Current = new SettingsHost();

        // Раздел нельзя передать странице как параметр: система не сумеет его сохранить.
        private readonly Stack<SettingsSection> _sections = new Stack<SettingsSection>();

        public IPhoneSettings Phone
        {
            get { return PhoneSettings.Current; }
        }

        /// <summary>Раздел для открывшейся страницы.</summary>
        /// <param name="isFirst">Настройки открыли заново.</param>
        public SettingsSection Enter(bool isFirst)
        {
            if (isFirst)
                Forget();
            if (_sections.Count == 0)
                _sections.Push(new MainSettings(App.Client, this));
            return _sections.Peek();
        }

        /// <summary>Открывает раздел сам по себе, без остальных настроек: например, до входа в аккаунт.</summary>
        public void OpenAlone(SettingsSection section)
        {
            Forget();
            Open(section);
        }

        private void Forget()
        {
            while (_sections.Count > 0)
                _sections.Pop().Dispose();
        }

        /// <summary>Со страницы ушли назад.</summary>
        public void Leave(SettingsSection section)
        {
            section.Dispose();
            if (_sections.Count > 0 && _sections.Peek() == section)
                _sections.Pop();
        }

        /// <summary>Пользователь выбрал новое фото профиля.</summary>
        public async Task SetPhotoAsync(StorageFile file)
        {
            try
            {
                using (var photo = await PhoneFiles.ShrinkAsync(file, true))
                {
                    if (photo == null)
                        await TellAsync(Texts.CannotOpenFile);
                    else
                        await App.Client.Settings.SetPhotoAsync(photo);
                }
            }
            catch (Exception e)
            {
                await TellAsync(Texts.Explain(e));
            }
            if (App.Client.IsLoggedIn)
                (App.Frame.Content as SettingsPage)?.Reload();
        }

        #region Вопросы пользователю

        public async Task<string> AskTextAsync(TextQuestion question)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            var keyboard = new InputScope();
            keyboard.Names.Add(new InputScopeName(question.IsNumber ? InputScopeNameValue.TelephoneNumber : question.IsAddress ? InputScopeNameValue.Url : InputScopeNameValue.Default));
            var box = question.IsPassword ? null : new TextBox { Text = question.Value, MaxLength = question.MaxLength, InputScope = keyboard };
            var password = question.IsPassword ? new PasswordBox { IsPasswordRevealButtonEnabled = true } : null;
            panel.Children.Add((UIElement)box ?? password);
            if (question.Note != null)
                panel.Children.Add(new TextBlock { Text = question.Note, FontSize = 17, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
            if (box != null)
                box.Loaded += (sender, e) => box.SelectionStart = box.Text.Length;
            var isAccepted = await AskAsync(new ContentDialog { Title = question.Title, Content = panel, PrimaryButtonText = Texts.Done, SecondaryButtonText = Texts.Cancel });
            return !isAccepted ? null : box != null ? box.Text : password.Password;
        }

        public async Task<int> ChooseAsync(string title, IReadOnlyList<string> options, int selected)
        {
            var list = new ListView { SelectionMode = ListViewSelectionMode.Single };
            var chosen = -1;
            var dialog = new ContentDialog { Title = title, Content = list, PrimaryButtonText = Texts.Cancel, FullSizeDesired = options.Count > 5 };
            for (var i = 0; i < options.Count; i++)
            {
                var index = i;
                var item = ItemOf(options[i], i);
                item.Tapped += (sender, e) =>
                {
                    chosen = index;
                    dialog.Hide();
                };
                list.Items.Add(item);
            }
            list.SelectedIndex = selected;
            await AskAsync(dialog);
            return chosen;
        }

        public async Task<IReadOnlyList<int>> ChooseManyAsync(string title, IReadOnlyList<string> options, IReadOnlyList<int> selected)
        {
            // У двух чатов бывает одно название, поэтому список хранит номера, а не строки.
            var items = options.Select(ItemOf).ToList();
            var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple };
            foreach (var item in items)
                list.Items.Add(item);
            foreach (var index in selected)
                list.SelectedItems.Add(items[index]);
            var isAccepted = await AskAsync(new ContentDialog { Title = title, Content = list, PrimaryButtonText = Texts.Done, SecondaryButtonText = Texts.Cancel, FullSizeDesired = true });
            return isAccepted ? list.SelectedItems.Select(item => (int)((ListViewItem)item).Tag).ToArray() : null;
        }

        private static ListViewItem ItemOf(string name, int index)
        {
            return new ListViewItem { Tag = index, Content = new TextBlock { Text = name, FontSize = 22, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) } };
        }

        public async Task<bool> ConfirmAsync(string title, string text, string action)
        {
            var yes = new UICommand(action);
            var question = new MessageDialog(text, title);
            question.Commands.Add(yes);
            question.Commands.Add(new UICommand(Texts.Cancel));
            return await question.ShowAsync() == yes;
        }

        public async Task TellAsync(string text)
        {
            await new MessageDialog(text).ShowAsync();
        }

        public async Task<Place> FindPlaceAsync()
        {
            try
            {
                var found = await new Geolocator { DesiredAccuracy = PositionAccuracy.High }.GetGeopositionAsync(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(20));
                var position = found.Coordinate.Point.Position;
                return new Place(position.Latitude, position.Longitude);
            }
            catch (Exception)
            {
                return null; // определение места выключено, запрещено или не удалось: система сообщает об этом исключением
            }
        }

        // Скопировать текст приложение не может: буфер обмена в Windows Phone 8.1 доступен только полю ввода.
        public async Task ShowTextAsync(string text)
        {
            var box = new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
            await new ContentDialog { Content = new ScrollViewer { Content = box }, PrimaryButtonText = Texts.Close, FullSizeDesired = true }.ShowAsync();
        }

        private static async Task<bool> AskAsync(ContentDialog dialog)
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }

        #endregion

        #region Переходы

        public void Open(SettingsSection section)
        {
            _sections.Push(section);
            App.Frame.Navigate(typeof(SettingsPage), section.Title);
        }

        public void Close()
        {
            if (App.Frame.CanGoBack)
                App.Frame.GoBack();
        }

        public async void OpenLink(string address)
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(address));
        }

        public void OpenChat(PeerId chat)
        {
            App.Frame.Navigate(typeof(ChatPage), new ChatAddress(chat));
        }

        public void PickPhoto()
        {
            PhoneFiles.PickOwnPhoto();
        }

        #endregion
    }
}
