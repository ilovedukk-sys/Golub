using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Golub.MTProto;
using Golub.TL.Api;
using Golub.TL.Api.Methods;

namespace Golub.Client
{
    /// <summary>
    /// Вход в аккаунт: https://core.telegram.org/api/auth. Каждый метод возвращает следующий шаг. Ошибки ввода
    /// (PHONE_CODE_INVALID, PASSWORD_HASH_INVALID, PHONE_NUMBER_INVALID) приходят как <see cref="RpcException"/>:
    /// шаг при этом остаётся прежним и ввод можно повторить.
    /// </summary>
    public sealed class LoginFlow
    {
        private readonly MtpClient _client;
        private readonly int _apiId;
        private readonly string _apiHash;
        private readonly ICrypto _crypto;
        private readonly SecretStore _secrets;
        private readonly Action<AuthAuthorization> _onLoggedIn;
        private readonly ClientTimings _timings;
        private TaskCompletionSource<bool> _tokenAccepted = new TaskCompletionSource<bool>();
        private string _phone;
        private string _codeHash;
        private bool _isCodeByEmail;
        private AccountPassword _password;

        internal LoginFlow(MtpClient client, int apiId, string apiHash, ICrypto crypto, SecretStore secrets,
            Action<AuthAuthorization> onLoggedIn, ClientTimings timings)
        {
            _client = client;
            _apiId = apiId;
            _apiHash = apiHash;
            _crypto = crypto;
            _secrets = secrets;
            _onLoggedIn = onLoggedIn;
            _timings = timings;
        }

        #region Код

        /// <summary>Отправляет код на номер в международном формате; пробелы, скобки и «+» не мешают.</summary>
        public async Task<LoginStep> SendCodeAsync(string phone, CancellationToken cancellation = default(CancellationToken))
        {
            _phone = new string(phone.Where(c => c >= '0' && c <= '9').ToArray());
            var tokens = _secrets.FutureTokens;
            var request = new AuthSendCode
            {
                PhoneNumber = _phone,
                ApiId = _apiId,
                ApiHash = _apiHash,
                Settings = new CodeSettings { LogoutTokens = tokens.Length == 0 ? null : tokens },
            };
            return await StepAsync(() => _client.CallAsync(request, cancellation), OnCodeSent, cancellation).ConfigureAwait(false);
        }

        /// <summary>Просит прислать код следующим способом: <see cref="CodeStep.Next"/>.</summary>
        public Task<LoginStep> ResendCodeAsync(CancellationToken cancellation = default(CancellationToken))
        {
            return StepAsync(() => _client.CallAsync(new AuthResendCode { PhoneNumber = _phone, PhoneCodeHash = _codeHash }, cancellation),
                OnCodeSent, cancellation);
        }

        public Task<LoginStep> CheckCodeAsync(string code, CancellationToken cancellation = default(CancellationToken))
        {
            var request = new AuthSignIn { PhoneNumber = _phone, PhoneCodeHash = _codeHash };
            if (_isCodeByEmail)
                request.EmailVerification = new EmailVerificationCode { Code = code.Trim() };
            else
                request.PhoneCode = code.Trim();
            return StepAsync(() => _client.CallAsync(request, cancellation), OnAuthorization, cancellation);
        }

        /// <summary>Отменяет отправленный код: пользователь вернулся к вводу номера.</summary>
        public Task CancelCodeAsync(CancellationToken cancellation = default(CancellationToken))
        {
            return _client.CallAsync(new AuthCancelCode { PhoneNumber = _phone, PhoneCodeHash = _codeHash }, cancellation);
        }

        private LoginStep OnCodeSent(AuthSentCodeBase answer)
        {
            var success = answer as AuthSentCodeSuccess; // подошёл токен прошлого входа, код не нужен
            if (success != null)
                return OnAuthorization(success.Authorization);
            var code = answer as AuthSentCode;
            if (code == null)
                return new LoginImpossibleStep(LoginProblem.PaymentRequired);

            _codeHash = code.PhoneCodeHash;
            _isCodeByEmail = code.Type is AuthSentCodeTypeEmailCode;
            if (code.Type is AuthSentCodeTypeSetUpEmailRequired)
                return new EmailStep();
            return Describe(code);
        }

        private static CodeStep Describe(AuthSentCode code)
        {
            var next = KindOf(code.NextType);
            var timeout = code.Timeout ?? 0;
            switch (code.Type.Constructor)
            {
                case AuthSentCodeTypeApp.TLId:
                    return new CodeStep(CodeKind.App, ((AuthSentCodeTypeApp)code.Type).Length, null, next, timeout);
                case AuthSentCodeTypeSms.TLId:
                    return new CodeStep(CodeKind.Sms, ((AuthSentCodeTypeSms)code.Type).Length, null, next, timeout);
                case AuthSentCodeTypeCall.TLId:
                    return new CodeStep(CodeKind.Call, ((AuthSentCodeTypeCall)code.Type).Length, null, next, timeout);
                case AuthSentCodeTypeFlashCall.TLId:
                    return new CodeStep(CodeKind.FlashCall, 0, ((AuthSentCodeTypeFlashCall)code.Type).Pattern, next, timeout);
                case AuthSentCodeTypeMissedCall.TLId:
                    var missed = (AuthSentCodeTypeMissedCall)code.Type;
                    return new CodeStep(CodeKind.MissedCall, missed.Length, missed.Prefix, next, timeout);
                case AuthSentCodeTypeEmailCode.TLId:
                    var email = (AuthSentCodeTypeEmailCode)code.Type;
                    return new CodeStep(CodeKind.Email, email.Length, email.EmailPattern, next, timeout);
                case AuthSentCodeTypeFragmentSms.TLId:
                    var fragment = (AuthSentCodeTypeFragmentSms)code.Type;
                    return new CodeStep(CodeKind.Fragment, fragment.Length, fragment.Url, next, timeout);
                case AuthSentCodeTypeSmsWord.TLId:
                    return new CodeStep(CodeKind.SmsWord, 0, ((AuthSentCodeTypeSmsWord)code.Type).Beginning, next, timeout);
                case AuthSentCodeTypeSmsPhrase.TLId:
                    return new CodeStep(CodeKind.SmsPhrase, 0, ((AuthSentCodeTypeSmsPhrase)code.Type).Beginning, next, timeout);
                default:
                    return new CodeStep(CodeKind.Unavailable, 0, null, next, timeout);
            }
        }

        private static CodeKind? KindOf(AuthCodeTypeBase type)
        {
            switch (type?.Constructor)
            {
                case AuthCodeTypeSms.TLId:
                    return CodeKind.Sms;
                case AuthCodeTypeCall.TLId:
                    return CodeKind.Call;
                case AuthCodeTypeFlashCall.TLId:
                    return CodeKind.FlashCall;
                case AuthCodeTypeMissedCall.TLId:
                    return CodeKind.MissedCall;
                case AuthCodeTypeFragmentSms.TLId:
                    return CodeKind.Fragment;
                default:
                    return null;
            }
        }

        #endregion

        #region Почта

        public async Task<LoginStep> SetEmailAsync(string email, CancellationToken cancellation = default(CancellationToken))
        {
            var sent = await _client.CallAsync(new AccountSendVerifyEmailCode { Purpose = EmailPurpose(), Email = email.Trim() }, cancellation).ConfigureAwait(false);
            return new EmailCodeStep(sent.EmailPattern, sent.Length);
        }

        /// <summary>Подтверждает почту. После этого сервер присылает обычный код входа.</summary>
        public Task<LoginStep> CheckEmailCodeAsync(string code, CancellationToken cancellation = default(CancellationToken))
        {
            var request = new AccountVerifyEmail { Purpose = EmailPurpose(), Verification = new EmailVerificationCode { Code = code.Trim() } };
            return StepAsync(() => _client.CallAsync(request, cancellation), answer => OnCodeSent(((AccountEmailVerifiedLogin)answer).SentCode), cancellation);
        }

        private EmailVerifyPurposeLoginSetup EmailPurpose()
        {
            return new EmailVerifyPurposeLoginSetup { PhoneNumber = _phone, PhoneCodeHash = _codeHash };
        }

        #endregion

        #region Облачный пароль

        public async Task<LoginStep> CheckPasswordAsync(string password, CancellationToken cancellation = default(CancellationToken))
        {
            for (var attempt = 1;; attempt++)
            {
                // Параметры годятся на одну попытку: после неверного пароля их нужно запросить заново.
                var parameters = _password ?? await _client.CallAsync(new AccountGetPassword(), cancellation).ConfigureAwait(false);
                _password = null;
                // На телефоне расчёт занимает заметное время, поэтому он идёт в фоне.
                var proof = await Task.Run(() => PasswordProof.Create(parameters, password, _crypto), cancellation).ConfigureAwait(false);
                try
                {
                    return OnAuthorization(await _client.CallAsync(new AuthCheckPassword { Password = proof }, cancellation).ConfigureAwait(false));
                }
                catch (RpcException e) when (attempt == 1 && (e.Type == "SRP_ID_INVALID" || e.Type == "SRP_PASSWORD_CHANGED"))
                {
                    // Пока пользователь вводил пароль, параметры устарели.
                }
            }
        }

        private async Task<LoginStep> AskPasswordAsync(CancellationToken cancellation)
        {
            _password = await _client.CallAsync(new AccountGetPassword(), cancellation).ConfigureAwait(false);
            return new PasswordStep(_password.Hint, _password.HasRecovery);
        }

        #endregion

        #region QR-код

        /// <summary>
        /// Вход через приложение, где пользователь уже вошёл: он сканирует QR-код со ссылкой. Код живёт около
        /// 30 секунд, поэтому <paramref name="show"/> вызывается несколько раз, пока код не отсканируют.
        /// </summary>
        /// <param name="show">Показать QR-код с этой ссылкой (<see cref="QrCode"/>).</param>
        /// <param name="cancellation">Прерывает ожидание, если пользователь выбрал другой способ.</param>
        public Task<LoginStep> ScanQrAsync(Action<string> show, CancellationToken cancellation)
        {
            return StepAsync(() => WaitForScanAsync(show, cancellation), OnAuthorization, cancellation);
        }

        private async Task<AuthAuthorizationBase> WaitForScanAsync(Action<string> show, CancellationToken cancellation)
        {
            while (true)
            {
                // Подписка раньше запроса: иначе можно пропустить сканирование между ними.
                var accepted = new TaskCompletionSource<bool>();
                Interlocked.Exchange(ref _tokenAccepted, accepted);
                var answer = await _client.CallAsync(new AuthExportLoginToken { ApiId = _apiId, ApiHash = _apiHash, ExceptIds = new long[0] }, cancellation).ConfigureAwait(false);
                var migrate = answer as AuthLoginTokenMigrateTo;
                if (migrate != null)
                {
                    _client.MoveToDc(migrate.DcId);
                    answer = await _client.CallAsync(new AuthImportLoginToken { Token = migrate.Token }, cancellation).ConfigureAwait(false);
                }
                var success = answer as AuthLoginTokenSuccess;
                if (success != null)
                    return success.Authorization;
                var token = answer as AuthLoginToken;
                if (token == null)
                    continue;

                show("tg://login?token=" + Convert.ToBase64String(token.Token).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
                var lifetime = token.Expires - (int)(_client.ServerTime - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                await Task.WhenAny(accepted.Task, Task.Delay(_timings.Seconds(lifetime), cancellation)).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
            }
        }

        /// <summary>Код отсканирован, и вход подтверждён на другом устройстве.</summary>
        internal void OnTokenAccepted()
        {
            var accepted = Volatile.Read(ref _tokenAccepted);
            Task.Run(() => accepted.TrySetResult(true));
        }

        #endregion

        private async Task<LoginStep> StepAsync<T>(Func<Task<T>> call, Func<T, LoginStep> next, CancellationToken cancellation)
        {
            try
            {
                return next(await call().ConfigureAwait(false));
            }
            catch (RpcException e) when (e.Type == "SESSION_PASSWORD_NEEDED")
            {
                return await AskPasswordAsync(cancellation).ConfigureAwait(false);
            }
        }

        private LoginStep OnAuthorization(AuthAuthorizationBase answer)
        {
            var authorization = answer as AuthAuthorization;
            if (authorization == null)
                return new LoginImpossibleStep(LoginProblem.NotRegistered);
            _onLoggedIn(authorization);
            return new LoggedInStep((User)authorization.User);
        }
    }
}
