using System;
using System.Linq;
using FeverLauncherClient.Common;
using Newtonsoft.Json;

namespace FeverLauncherClient.Models
{
    public enum LauncherLoginType
    {
        Phone = 0,
        Password = 1,
        QrCode = 2
    }

    /// <summary>
    /// One account stored by the launcher. The sauth payload is the credential
    /// later used to launch games, so it is treated as sensitive.
    /// </summary>
    public sealed class LauncherAccount : ObservableObject
    {
        private string _nickname;
        private string _accountName;
        private string _sauthJson;
        private LauncherLoginType _loginType;
        private DateTime _lastUsed;
        private bool _isCurrent;

        public string Id { get; set; }

        public string Nickname
        {
            get { return _nickname; }
            set
            {
                if (SetProperty(ref _nickname, value))
                {
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(Initial));
                }
            }
        }

        public string AccountName
        {
            get { return _accountName; }
            set
            {
                if (SetProperty(ref _accountName, value))
                {
                    OnPropertyChanged(nameof(DisplayName));
                    OnPropertyChanged(nameof(MaskedAccount));
                    OnPropertyChanged(nameof(Initial));
                }
            }
        }

        public string SauthJson
        {
            get { return _sauthJson; }
            set { SetProperty(ref _sauthJson, value); }
        }

        public LauncherLoginType LoginType
        {
            get { return _loginType; }
            set
            {
                if (SetProperty(ref _loginType, value))
                {
                    OnPropertyChanged(nameof(TypeDisplay));
                }
            }
        }

        public DateTime CreatedAt { get; set; }

        public DateTime LastUsed
        {
            get { return _lastUsed; }
            set
            {
                if (SetProperty(ref _lastUsed, value))
                {
                    OnPropertyChanged(nameof(LastUsedText));
                }
            }
        }

        public bool IsCurrent
        {
            get { return _isCurrent; }
            set
            {
                if (SetProperty(ref _isCurrent, value))
                {
                    OnPropertyChanged(nameof(IsNotCurrent));
                }
            }
        }

        [JsonIgnore]
        public bool IsNotCurrent
        {
            get { return !_isCurrent; }
        }

        [JsonIgnore]
        public string DisplayName
        {
            get
            {
                return string.IsNullOrWhiteSpace(_nickname)
                    ? MaskAccount(_accountName)
                    : _nickname.Trim();
            }
        }

        [JsonIgnore]
        public string MaskedAccount
        {
            get { return MaskAccount(_accountName); }
        }

        [JsonIgnore]
        public string TypeDisplay
        {
            get
            {
                switch (_loginType)
                {
                    case LauncherLoginType.Phone:
                        return "手机号";
                    case LauncherLoginType.Password:
                        return "账号密码";
                    case LauncherLoginType.QrCode:
                        return "扫码登录";
                    default:
                        return "账号";
                }
            }
        }

        [JsonIgnore]
        public string Initial
        {
            get
            {
                string source = string.IsNullOrWhiteSpace(_nickname) ? _accountName : _nickname;
                return string.IsNullOrWhiteSpace(source)
                    ? "?"
                    : source.Trim().Substring(0, 1).ToUpperInvariant();
            }
        }

        [JsonIgnore]
        public string LastUsedText
        {
            get
            {
                return _lastUsed == default(DateTime)
                    ? "尚未使用"
                    : "最后使用 " + _lastUsed.ToString("MM-dd HH:mm");
            }
        }

        public static string MaskAccount(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "未命名账号";
            }

            string trimmed = value.Trim();
            int at = trimmed.IndexOf('@');
            if (at > 0)
            {
                string local = trimmed.Substring(0, at);
                string domain = trimmed.Substring(at);
                string maskedLocal = local.Length <= 2
                    ? local.Substring(0, 1) + "***"
                    : local.Substring(0, 2) + "***";
                return maskedLocal + domain;
            }

            if (trimmed.Length == 11 && trimmed.All(char.IsDigit))
            {
                return trimmed.Substring(0, 3) + "****" + trimmed.Substring(7);
            }

            if (trimmed.Length > 8)
            {
                return trimmed.Substring(0, 3) + "****" + trimmed.Substring(trimmed.Length - 2);
            }

            return trimmed;
        }
    }
}
