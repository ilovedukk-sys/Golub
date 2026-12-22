using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.Client;
using Golub.MTProto;

namespace Golub.Screens
{
    /// <summary>Что вводит пользователь: от этого зависит клавиатура телефона.</summary>
    public enum LoginInput
    {
        /// <summary>Ничего: на экране QR-код.</summary>
        None,
        Phone,
        Digits,
        Text,
        Email,
        Password,
    }

    /// <summary>Вход в аккаунт. Все шаги показывает один экран: меняются заголовок, пояснение и поле ввода.</summary>
    public sealed class LoginScreen : Screen
    {
        private readonly TelegramClient _client;
        private CancellationTokenSource _work = new CancellationTokenSource();

        // null — ещё не введён номер или показан QR-код.
        private LoginStep _step;
        private string _phone = "";
        private string _title;
        private string _explanation;
        private string _alternative;
        private string _error;
        private string _qrLink;
        private LoginInput _input;
        private bool _isBusy;

        public LoginScreen(TelegramClient client)
        {
            _client = client;
            _client.Connect(); // создание ключа на телефоне занимает время, и начать его лучше, пока человек вводит номер
            ShowPhone();
        }

        /// <summary>Вход выполнен.</summary>
        public event Action LoggedIn;

        /// <summary>Шаг сменился: поле ввода нужно очистить и заполнить значением <see cref="InitialAnswer"/>.</summary>
        public event Action StepChanged;

        public string Title
        {
            get { return _title; }
            private set { Set(ref _title, value); }
        }

        public string Explanation
        {
            get { return _explanation; }
            private set { Set(ref _explanation, value); }
        }

        /// <summary>Другой путь: прислать код иначе, войти по QR-коду; null — его нет.</summary>
        public string Alternative
        {
            get { return _alternative; }
            private set { Set(ref _alternative, value); }
        }

        public string Error
        {
            get { return _error; }
            private set { Set(ref _error, value); }
        }

        /// <summary>Ссылка, которую нужно показать QR-кодом; null — кода нет.</summary>
        public string QrLink
        {
            get { return _qrLink; }
            private set { Set(ref _qrLink, value); }
        }

        public LoginInput Input
        {
            get { return _input; }
            private set { Set(ref _input, value); }
        }

        public bool IsBusy
        {
            get { return _isBusy; }
            private set { Set(ref _isBusy, value); }
        }

        /// <summary>Что написать в поле ввода сразу.</summary>
        public string InitialAnswer
        {
            get { return Input == LoginInput.Phone ? _phone == "" ? "+" : _phone : ""; }
        }

        /// <summary>Пользователь изменил поле ввода. Код известной длины отправляется сам.</summary>
        public Task TypedAsync(string answer)
        {
            var length = (_step as CodeStep)?.Length ?? (_step as EmailCodeStep)?.Length ?? 0;
            return Input == LoginInput.Digits && length > 0 && answer.Count(char.IsDigit) == length ? SubmitAsync(answer) : Task.FromResult(true);
        }

        public Task SubmitAsync(string answer)
        {
            if (IsBusy || Input == LoginInput.None)
                return Task.FromResult(true);
            // Пробелы по краям бывают только в пароле.
            if (Input != LoginInput.Password)
                answer = answer.Trim();
            if (Input == LoginInput.Digits || Input == LoginInput.Phone)
                answer = new string(answer.Where(char.IsDigit).ToArray());
            if (answer == "")
            {
                Error = "Заполните поле.";
                return Task.FromResult(true);
            }

            var login = _client.Login;
            if (_step is CodeStep)
                return RunAsync(stop => login.CheckCodeAsync(answer, stop));
            if (_step is EmailStep)
                return RunAsync(stop => login.SetEmailAsync(answer, stop));
            if (_step is EmailCodeStep)
                return RunAsync(stop => login.CheckEmailCodeAsync(answer, stop));
            if (_step is PasswordStep)
                return RunAsync(stop => login.CheckPasswordAsync(answer, stop));
            _phone = "+" + answer;
            return RunAsync(stop => login.SendCodeAsync(answer, stop));
        }

        /// <summary>Пользователь выбрал <see cref="Alternative"/>.</summary>
        public Task TakeAlternativeAsync()
        {
            if (Alternative == null)
                return Task.FromResult(true);
            if (_step is CodeStep)
                return IsBusy ? Task.FromResult(true) : RunAsync(stop => _client.Login.ResendCodeAsync(stop));
            if (Input != LoginInput.None)
                return ScanQrAsync();
            ShowPhone();
            return Task.FromResult(true);
        }

        /// <summary>Нажата кнопка «Назад».</summary>
        /// <returns>false — возвращаться некуда, приложение закрывается.</returns>
        public bool GoBack()
        {
            if (_step == null && Input == LoginInput.Phone && !IsBusy)
                return false;
            var hadCode = _step is CodeStep;
            ShowPhone();
            if (hadCode)
                CancelCode();
            return true;
        }

        protected override void OnClosed()
        {
            _work.Cancel();
        }

        private async void CancelCode()
        {
            try
            {
                await _client.Login.CancelCodeAsync();
            }
            catch (Exception)
            {
                // Код мог уже устареть, а связь — пропасть. Новому входу это не мешает.
            }
        }

        private async Task ScanQrAsync()
        {
            Show(null, LoginInput.None, "вход по QR-коду",
                "Откройте Telegram на другом устройстве: Настройки → Устройства → Подключить устройство. Наведите камеру на этот код.",
                "войти по номеру телефона");
            var stop = _work.Token;
            await RunAsync(_ => _client.Login.ScanQrAsync(link => OnUi(() =>
            {
                if (stop.IsCancellationRequested)
                    return;
                QrLink = link;
                IsBusy = false; // дальше ждёт не приложение, а человек с другим телефоном
            }), stop));
        }

        private async Task RunAsync(Func<CancellationToken, Task<LoginStep>> request)
        {
            var stop = _work.Token;
            IsBusy = true;
            Error = null;
            try
            {
                var step = await request(stop);
                // Этот способ получения кода доступен только официальным приложениям: сразу просим следующий.
                for (var code = step as CodeStep; code?.Kind == CodeKind.Unavailable && code.Next != null; code = step as CodeStep)
                    step = await _client.Login.ResendCodeAsync(stop);
                if (!stop.IsCancellationRequested)
                    Show(step);
            }
            catch (OperationCanceledException)
            {
                // Пользователь ушёл с этого шага.
            }
            catch (Exception e)
            {
                if (stop.IsCancellationRequested)
                    return;
                IsBusy = false;
                var error = e as RpcException;
                if (error != null && error.Type.EndsWith("_EXPIRED", StringComparison.Ordinal) || Input == LoginInput.None)
                    ShowPhone();
                Error = error == null ? e.Message : Texts.Explain(error);
            }
        }

        private void Show(LoginStep step)
        {
            var code = step as CodeStep;
            var email = step as EmailCodeStep;
            var password = step as PasswordStep;
            if (step is LoggedInStep)
            {
                IsBusy = false;
                LoggedIn?.Invoke();
            }
            else if (code != null)
            {
                var isText = code.Kind == CodeKind.SmsWord || code.Kind == CodeKind.SmsPhrase;
                Show(step, isText ? LoginInput.Text : LoginInput.Digits, "код", _phone + ". " + Texts.Describe(code) + ".", ResendText(code.Next));
            }
            else if (step is EmailStep)
            {
                Show(step, LoginInput.Email, "почта", "Сервер требует привязать к аккаунту почту: на неё будут приходить коды входа.", null);
            }
            else if (email != null)
            {
                Show(step, LoginInput.Digits, "код из письма", "Письмо отправлено на " + email.Pattern + ".", null);
            }
            else if (password != null)
            {
                Show(step, LoginInput.Password, "облачный пароль",
                    "Аккаунт защищён паролем." + (string.IsNullOrEmpty(password.Hint) ? "" : " Подсказка: " + password.Hint), null);
            }
            else
            {
                ShowPhone();
                Error = ((LoginImpossibleStep)step).Problem == LoginProblem.NotRegistered
                    ? "Аккаунта с этим номером нет. Создайте его в официальном приложении: здесь регистрации нет."
                    : "Для этого номера сервер требует оплату кода. Войдите по QR-коду.";
            }
        }

        private void ShowPhone()
        {
            Show(null, LoginInput.Phone, "номер телефона", "Введите номер с кодом страны. Telegram пришлёт код.", "войти по QR-коду");
        }

        private void Show(LoginStep step, LoginInput input, string title, string explanation, string alternative)
        {
            // Ответ на прошлый шаг больше не нужен.
            _work.Cancel();
            _work = new CancellationTokenSource();
            _step = step;
            IsBusy = false;
            Error = null;
            QrLink = null;
            Input = input;
            Title = title;
            Explanation = explanation;
            Alternative = alternative;
            StepChanged?.Invoke();
        }

        private static string ResendText(CodeKind? next)
        {
            switch (next)
            {
                case null:
                    return null;
                case CodeKind.Sms:
                case CodeKind.SmsWord:
                case CodeKind.SmsPhrase:
                    return "не пришёл? прислать по SMS";
                case CodeKind.Call:
                case CodeKind.FlashCall:
                case CodeKind.MissedCall:
                    return "не пришёл? позвонить";
                default:
                    return "не пришёл? прислать иначе";
            }
        }
    }
}
