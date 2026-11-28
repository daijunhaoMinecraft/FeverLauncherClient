using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FeverLauncherClient.Auth;
using FeverLauncherClient.Common;
using FeverLauncherClient.Models;
using FeverLauncherClient.Services;

namespace FeverLauncherClient.ViewModels
{
    public sealed class AccountsViewModel : ObservableObject
    {
        private readonly AccountStore _store;
        private readonly MpayAuthService _auth;

        private bool _isLoginPanelOpen;
        private LauncherLoginType _loginMethod;
        private bool _isBusy;
        private string _statusMessage;
        private bool _hasStatus;
        private bool _isError;
        private bool _isSuccess;

        private string _phoneNumber = string.Empty;
        private string _smsCode = string.Empty;
        private bool _isUpstreamRequired;
        private string _upstreamContent = string.Empty;
        private string _upstreamPrompt = string.Empty;
        private bool _isSmsCountingDown;
        private string _smsButtonText = "发送验证码";
        private string _phoneLoginButtonText = "登录";

        private string _passwordAccount = string.Empty;
        private string _password = string.Empty;

        private string _verifyUrl = string.Empty;

        private ImageSource _qrCodeImage;
        private string _qrStatusText = string.Empty;
        private bool _isQrLoading;
        private CancellationTokenSource _qrCts;
        private CancellationTokenSource _smsCts;

        public AccountsViewModel()
        {
            _store = AccountStore.Instance;
            _auth = new MpayAuthService();

            OpenLoginCommand = new RelayCommand(OpenLoginPanel);
            CloseLoginCommand = new RelayCommand(CloseLoginPanel);
            SelectLoginMethodCommand = new RelayCommand(SelectLoginMethod);
            SendSmsCommand = new AsyncRelayCommand(SendSmsAsync, CanSendSms);
            PhoneLoginCommand = new AsyncRelayCommand(LoginWithPhoneAsync, CanLoginWithPhone);
            PasswordLoginCommand = new AsyncRelayCommand(LoginWithPasswordAsync, CanLoginWithPassword);
            RefreshQrCommand = new RelayCommand(RefreshQrLogin);
            RemoveAccountCommand = new RelayCommand(RemoveAccount);
            SetCurrentCommand = new RelayCommand(SetCurrentAccount);
            OpenVerifyUrlCommand = new RelayCommand(OpenVerifyUrlFromCommand);

            _store.Changed += OnStoreChanged;
        }

        public event EventHandler LoginPanelOpened;

        public ObservableCollection<LauncherAccount> Accounts
        {
            get { return _store.Accounts; }
        }

        public string HeaderSubtitle
        {
            get
            {
                LauncherAccount current = _store.CurrentAccount;
                if (current == null)
                {
                    return _store.Accounts.Count == 0
                        ? "尚未登录任何账号，登录后即可启动游戏"
                        : "尚未选择当前账号 · 共 " + _store.Accounts.Count + " 个账号";
                }

                return "当前账号：" + current.DisplayName + " · 共 " + _store.Accounts.Count + " 个账号";
            }
        }

        public bool HasAccounts
        {
            get { return _store.Accounts.Count > 0; }
        }

        public bool IsEmpty
        {
            get { return _store.Accounts.Count == 0; }
        }

        public ICommand OpenLoginCommand { get; }

        public ICommand CloseLoginCommand { get; }

        public ICommand SelectLoginMethodCommand { get; }

        public AsyncRelayCommand SendSmsCommand { get; }

        public AsyncRelayCommand PhoneLoginCommand { get; }

        public AsyncRelayCommand PasswordLoginCommand { get; }

        public ICommand RefreshQrCommand { get; }

        public ICommand RemoveAccountCommand { get; }

        public ICommand SetCurrentCommand { get; }

        public ICommand OpenVerifyUrlCommand { get; }

        // ----------------- Panel state ----------------- //

        public bool IsLoginPanelOpen
        {
            get { return _isLoginPanelOpen; }
            private set
            {
                if (SetProperty(ref _isLoginPanelOpen, value) && !value)
                {
                    CancelQrLogin();
                    CancelSmsCountdown();
                }
            }
        }

        public LauncherLoginType LoginMethod
        {
            get { return _loginMethod; }
            set
            {
                if (SetProperty(ref _loginMethod, value))
                {
                    if (value == LauncherLoginType.QrCode)
                    {
                        StartQrLogin();
                    }
                    else
                    {
                        CancelQrLogin();
                    }

                    RaiseCommandStates();
                }
            }
        }

        public bool IsBusy
        {
            get { return _isBusy; }
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    RaiseCommandStates();
                }
            }
        }

        public string StatusMessage
        {
            get { return _statusMessage; }
            private set { SetProperty(ref _statusMessage, value); }
        }

        public bool HasStatus
        {
            get { return _hasStatus; }
            private set { SetProperty(ref _hasStatus, value); }
        }

        public bool IsError
        {
            get { return _isError; }
            private set { SetProperty(ref _isError, value); }
        }

        public bool IsSuccess
        {
            get { return _isSuccess; }
            private set { SetProperty(ref _isSuccess, value); }
        }

        /// <summary>
        /// Security-check URL returned by the server when a login is blocked
        /// (for example because the account signed in from many devices).
        /// </summary>
        public string VerifyUrl
        {
            get { return _verifyUrl; }
            private set
            {
                if (SetProperty(ref _verifyUrl, value))
                {
                    OnPropertyChanged(nameof(HasVerifyUrl));
                }
            }
        }

        public bool HasVerifyUrl
        {
            get { return !string.IsNullOrEmpty(_verifyUrl); }
        }

        // ----------------- Phone form ----------------- //

        public string PhoneNumber
        {
            get { return _phoneNumber; }
            set
            {
                if (SetProperty(ref _phoneNumber, value))
                {
                    RaiseCommandStates();
                }
            }
        }

        public string SmsCode
        {
            get { return _smsCode; }
            set
            {
                if (SetProperty(ref _smsCode, value))
                {
                    RaiseCommandStates();
                }
            }
        }

        public bool IsUpstreamRequired
        {
            get { return _isUpstreamRequired; }
            private set
            {
                if (SetProperty(ref _isUpstreamRequired, value))
                {
                    OnPropertyChanged(nameof(IsCodeInputVisible));
                    RaiseCommandStates();
                }
            }
        }

        public bool IsCodeInputVisible
        {
            get { return !_isUpstreamRequired; }
        }

        public string UpstreamPrompt
        {
            get { return _upstreamPrompt; }
            private set { SetProperty(ref _upstreamPrompt, value); }
        }

        public string SmsButtonText
        {
            get { return _smsButtonText; }
            private set { SetProperty(ref _smsButtonText, value); }
        }

        public string PhoneLoginButtonText
        {
            get { return _phoneLoginButtonText; }
            private set { SetProperty(ref _phoneLoginButtonText, value); }
        }

        private string UpstreamContent { get; set; } = string.Empty;

        // ----------------- Password form ----------------- //

        public string PasswordAccount
        {
            get { return _passwordAccount; }
            set
            {
                if (SetProperty(ref _passwordAccount, value))
                {
                    RaiseCommandStates();
                }
            }
        }

        public string Password
        {
            get { return _password; }
            set
            {
                if (SetProperty(ref _password, value))
                {
                    RaiseCommandStates();
                }
            }
        }

        // ----------------- QR form ----------------- //

        public ImageSource QrCodeImage
        {
            get { return _qrCodeImage; }
            private set
            {
                if (SetProperty(ref _qrCodeImage, value))
                {
                    OnPropertyChanged(nameof(HasQrCodeImage));
                }
            }
        }

        public bool HasQrCodeImage
        {
            get { return _qrCodeImage != null; }
        }

        public string QrStatusText
        {
            get { return _qrStatusText; }
            private set { SetProperty(ref _qrStatusText, value); }
        }

        public bool IsQrLoading
        {
            get { return _isQrLoading; }
            private set { SetProperty(ref _isQrLoading, value); }
        }

        // ----------------- Commands ----------------- //

        private void OpenLoginPanel()
        {
            ResetLoginFields();
            IsLoginPanelOpen = true;
            LoginMethod = LauncherLoginType.Phone;
            LoginPanelOpened?.Invoke(this, EventArgs.Empty);
            RaiseCommandStates();
        }

        private void CloseLoginPanel()
        {
            IsLoginPanelOpen = false;
            ResetLoginFields();
        }

        private void SelectLoginMethod(object parameter)
        {
            var text = parameter as string;
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            LauncherLoginType method;
            if (!Enum.TryParse(text, true, out method))
            {
                return;
            }

            if (method == LoginMethod)
            {
                return;
            }

            ClearStatus();
            LoginMethod = method;
        }

        private bool CanSendSms()
        {
            return !IsBusy && !_isSmsCountingDown && IsPhoneValid();
        }

        private bool CanLoginWithPhone()
        {
            return !IsBusy
                   && IsPhoneValid()
                   && (_isUpstreamRequired || _smsCode.Trim().Length >= 3);
        }

        private bool CanLoginWithPassword()
        {
            return !IsBusy
                   && !string.IsNullOrWhiteSpace(_passwordAccount)
                   && !string.IsNullOrEmpty(_password);
        }

        private async Task SendSmsAsync()
        {
            if (!IsPhoneValid())
            {
                SetStatus("请输入正确的 11 位手机号。", true);
                return;
            }

            IsBusy = true;
            VerifyUrl = string.Empty;
            SetStatus("正在发送验证码...");

            try
            {
                SmsSendResult result = await _auth.SendSmsAsync(
                    _phoneNumber.Trim(),
                    CancellationToken.None);

                if (result.Status == SmsSendStatus.Success)
                {
                    SetStatus("验证码已发送，请查看手机短信。", false, true);
                    StartSmsCountdown();
                }
                else if (result.Status == SmsSendStatus.UpstreamRequired)
                {
                    IsUpstreamRequired = true;
                    UpstreamContent = result.UpstreamContent ?? string.Empty;
                    PhoneLoginButtonText = "我已发送，检查状态";
                    UpstreamPrompt = "需要完成上行短信验证。\n\n请使用手机发送以下内容到 "
                                     + result.UpstreamNumber
                                     + "：\n"
                                     + result.UpstreamContent
                                     + "\n\n发送完成后点击下方“我已发送，检查状态”。";
                    SetStatus("需要上行短信验证。", true);
                }
                else if (!ShowSecurityVerification(result.VerifyUrl, result.Message))
                {
                    SetStatus(result.Message, true);
                }
            }
            catch (Exception ex)
            {
                SetStatus("发送验证码失败：" + ex.Message, true);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task LoginWithPhoneAsync()
        {
            if (!IsPhoneValid())
            {
                SetStatus("请输入正确的 11 位手机号。", true);
                return;
            }

            string code = _isUpstreamRequired ? string.Empty : _smsCode.Trim();
            string upstream = _isUpstreamRequired ? UpstreamContent : string.Empty;

            IsBusy = true;
            VerifyUrl = string.Empty;
            SetStatus(_isUpstreamRequired ? "正在检查上行验证状态..." : "正在验证短信验证码...");

            try
            {
                SmsVerifyResult verify = await _auth.VerifySmsAsync(
                    _phoneNumber.Trim(),
                    code,
                    upstream,
                    CancellationToken.None);

                if (!verify.Success)
                {
                    if (!ShowSecurityVerification(verify.VerifyUrl, verify.ErrorMessage))
                    {
                        SetStatus(verify.ErrorMessage, true);
                    }

                    return;
                }

                SetStatus("验证成功，正在完成登录...");
                MpayLoginResult result = await _auth.CompletePhoneLoginAsync(
                    _phoneNumber.Trim(),
                    verify.Ticket,
                    CancellationToken.None);

                if (!result.Success)
                {
                    if (!ShowSecurityVerification(result.VerifyUrl, result.ErrorMessage))
                    {
                        SetStatus(result.ErrorMessage, true);
                    }

                    return;
                }

                CompleteLogin(result, LauncherLoginType.Phone);
            }
            catch (Exception ex)
            {
                SetStatus("登录失败：" + ex.Message, true);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task LoginWithPasswordAsync()
        {
            IsBusy = true;
            VerifyUrl = string.Empty;
            SetStatus("正在登录...");

            try
            {
                MpayLoginResult result = await _auth.PasswordLoginAsync(
                    _passwordAccount.Trim(),
                    _password,
                    CancellationToken.None);

                if (!result.Success)
                {
                    if (!ShowSecurityVerification(result.VerifyUrl, result.ErrorMessage))
                    {
                        SetStatus(result.ErrorMessage, true);
                    }

                    return;
                }

                CompleteLogin(result, LauncherLoginType.Password);
            }
            catch (Exception ex)
            {
                SetStatus("登录失败：" + ex.Message, true);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void CompleteLogin(MpayLoginResult result, LauncherLoginType loginType)
        {
            if (result == null || !result.Success)
            {
                SetStatus(result == null ? "登录失败。" : result.ErrorMessage, true);
                return;
            }

            _store.AddOrUpdate(new LauncherAccount
            {
                Id = result.UserId,
                AccountName = result.AccountName,
                Nickname = result.Nickname,
                LoginType = loginType,
                SauthJson = result.SauthJson
            });

            CancelQrLogin();
            IsLoginPanelOpen = false;
            ResetLoginFields();
        }

        private void SetCurrentAccount(object parameter)
        {
            var account = parameter as LauncherAccount;
            if (account == null)
            {
                return;
            }

            _store.SetCurrent(account);
        }

        private void RemoveAccount(object parameter)
        {
            var account = parameter as LauncherAccount;
            if (account == null)
            {
                return;
            }

            _store.Remove(account);
        }

        // ----------------- QR login ----------------- //

        private void RefreshQrLogin()
        {
            CancelQrLogin();
            ClearStatus();
            StartQrLogin();
        }

        private void StartQrLogin()
        {
            if (_qrCts != null)
            {
                return;
            }

            var cts = new CancellationTokenSource();
            _qrCts = cts;
            _ = RunQrLoginAsync(cts);
        }

        private async Task RunQrLoginAsync(CancellationTokenSource cts)
        {
            CancellationToken token = cts.Token;

            try
            {
                IsQrLoading = true;
                QrCodeImage = null;
                QrStatusText = "正在获取登录二维码...";

                QrLoginSession session = await _auth.CreateQrLoginAsync(token);
                byte[] png = await _auth.GetQrLoginImageAsync(session.Uuid, token);
                token.ThrowIfCancellationRequested();

                QrCodeImage = CreateBitmap(png);
                IsQrLoading = false;
                QrStatusText = "请使用网易大神 App 扫描二维码";

                int status = 0;
                DateTime deadline = DateTime.UtcNow.AddMinutes(2);

                while (!token.IsCancellationRequested && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(TimeSpan.FromSeconds(session.QueryIntervalSeconds), token);
                    QrQueryResult query = await _auth.QueryQrLoginAsync(session.Uuid, status, token);

                    if (query.Status == 0)
                    {
                        QrStatusText = "请使用网易大神 App 扫描二维码";
                    }
                    else if (query.Status == 1)
                    {
                        QrStatusText = "已扫描，请在手机上确认登录";
                    }
                    else if (query.Status == 2)
                    {
                        QrStatusText = "已确认，正在获取账号信息...";
                        MpayLoginResult result = await _auth.ExchangeQrLoginAsync(query.Code, token);
                        if (!result.Success)
                        {
                            if (!ShowSecurityVerification(result.VerifyUrl, result.ErrorMessage))
                            {
                                SetStatus(result.ErrorMessage, true);
                            }

                            QrStatusText = "登录失败，请刷新二维码。";
                        }
                        else
                        {
                            CompleteLogin(result, LauncherLoginType.QrCode);
                        }

                        return;
                    }
                    else
                    {
                        QrStatusText = "二维码已失效，请刷新。";
                        return;
                    }

                    status = query.Status;
                }

                if (!token.IsCancellationRequested)
                {
                    QrStatusText = "二维码已过期，请刷新。";
                }
            }
            catch (OperationCanceledException)
            {
                // Panel closed or the QR code was refreshed.
            }
            catch (MpayAuthException ex)
            {
                if (ShowSecurityVerification(ex.VerifyUrl, ex.Message))
                {
                    QrStatusText = "需要完成安全验证，请在浏览器中操作。";
                }
                else
                {
                    SetStatus("二维码登录失败：" + ex.Message, true);
                    QrStatusText = "获取二维码失败";
                }
            }
            catch (Exception ex)
            {
                SetStatus("二维码登录失败：" + ex.Message, true);
                QrStatusText = "获取二维码失败";
            }
            finally
            {
                if (ReferenceEquals(_qrCts, cts))
                {
                    _qrCts = null;
                    IsQrLoading = false;
                }
            }
        }

        private void CancelQrLogin()
        {
            CancellationTokenSource cts = _qrCts;
            _qrCts = null;
            if (cts != null)
            {
                cts.Cancel();
            }

            IsQrLoading = false;
        }

        private static ImageSource CreateBitmap(byte[] png)
        {
            using (var stream = new MemoryStream(png))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        // ----------------- SMS countdown ----------------- //

        private void StartSmsCountdown()
        {
            CancelSmsCountdown();

            var cts = new CancellationTokenSource();
            _smsCts = cts;
            _isSmsCountingDown = true;
            RaiseCommandStates();
            _ = RunSmsCountdownAsync(cts);
        }

        private async Task RunSmsCountdownAsync(CancellationTokenSource cts)
        {
            try
            {
                for (int remaining = 60; remaining > 0; remaining--)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    SmsButtonText = remaining + " 秒后重发";
                    await Task.Delay(TimeSpan.FromSeconds(1), cts.Token);
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                if (ReferenceEquals(_smsCts, cts))
                {
                    _smsCts = null;
                    _isSmsCountingDown = false;
                    SmsButtonText = "重新发送";
                    RaiseCommandStates();
                }
            }
        }

        private void CancelSmsCountdown()
        {
            CancellationTokenSource cts = _smsCts;
            _smsCts = null;
            if (cts != null)
            {
                cts.Cancel();
            }

            _isSmsCountingDown = false;
            SmsButtonText = "发送验证码";
            RaiseCommandStates();
        }

        // ----------------- Helpers ----------------- //

        private void ResetLoginFields()
        {
            CancelQrLogin();
            CancelSmsCountdown();

            PhoneNumber = string.Empty;
            SmsCode = string.Empty;
            IsUpstreamRequired = false;
            UpstreamContent = string.Empty;
            UpstreamPrompt = string.Empty;
            PhoneLoginButtonText = "登录";

            PasswordAccount = string.Empty;
            Password = string.Empty;

            QrCodeImage = null;
            QrStatusText = string.Empty;

            ClearStatus();
        }

        private bool IsPhoneValid()
        {
            string phone = _phoneNumber == null ? string.Empty : _phoneNumber.Trim();
            return phone.Length == 11
                   && phone[0] == '1'
                   && phone.All(char.IsDigit);
        }

        private void SetStatus(string message, bool isError = false, bool isSuccess = false)
        {
            bool hasStatus = !string.IsNullOrEmpty(message);
            StatusMessage = message;
            HasStatus = hasStatus;
            IsError = hasStatus && isError;
            IsSuccess = hasStatus && isSuccess;
        }

        private void ClearStatus()
        {
            VerifyUrl = string.Empty;
            SetStatus(null);
        }

        // ----------------- Security verification ----------------- //

        /// <summary>
        /// Surfaces a server-side security check: stores the verification URL,
        /// opens it in the default browser and shows a message that fits the
        /// login panel. Returns false when no verification is required.
        /// </summary>
        private bool ShowSecurityVerification(string verifyUrl, string message)
        {
            if (string.IsNullOrWhiteSpace(verifyUrl))
            {
                return false;
            }

            VerifyUrl = verifyUrl.Trim();

            var status = new StringBuilder();
            status.Append(string.IsNullOrWhiteSpace(message)
                ? "账号存在安全风险，请完成安全验证。"
                : message.Trim());
            status.Append('\n');
            status.Append('\n');
            status.Append(OpenVerifyUrl()
                ? "已在浏览器中打开安全验证页面，完成验证后请重新登录。"
                : "无法自动打开浏览器，请点击“打开验证页面”或复制验证地址后手动打开。");

            SetStatus(status.ToString(), true);
            return true;
        }

        private bool OpenVerifyUrl()
        {
            if (!IsHttpUrl(_verifyUrl))
            {
                return false;
            }

            try
            {
                Process.Start(new ProcessStartInfo(_verifyUrl) { UseShellExecute = true });
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void OpenVerifyUrlFromCommand()
        {
            if (!OpenVerifyUrl())
            {
                SetStatus("无法打开验证页面，请复制验证地址后手动在浏览器中打开。", true);
            }
        }

        private static bool IsHttpUrl(string url)
        {
            Uri uri;
            return !string.IsNullOrWhiteSpace(url)
                   && Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri)
                   && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        private void RaiseCommandStates()
        {
            SendSmsCommand.RaiseCanExecuteChanged();
            PhoneLoginCommand.RaiseCanExecuteChanged();
            PasswordLoginCommand.RaiseCanExecuteChanged();
        }

        private void OnStoreChanged(object sender, EventArgs e)
        {
            OnPropertyChanged(nameof(HeaderSubtitle));
            OnPropertyChanged(nameof(HasAccounts));
            OnPropertyChanged(nameof(IsEmpty));
        }
    }
}
