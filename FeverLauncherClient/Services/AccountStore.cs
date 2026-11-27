using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FeverLauncherClient.Auth;
using FeverLauncherClient.Common;
using FeverLauncherClient.Models;
using Newtonsoft.Json;

namespace FeverLauncherClient.Services
{
    /// <summary>
    /// Persists the launcher accounts under %LOCALAPPDATA%\FeverLauncher.
    /// </summary>
    public sealed class AccountStore : ObservableObject
    {
        private static readonly Lazy<AccountStore> LazyInstance =
            new Lazy<AccountStore>(() => new AccountStore());

        private readonly ObservableCollection<LauncherAccount> _accounts;

        private AccountStore()
        {
            _accounts = new ObservableCollection<LauncherAccount>();
            Load();
            NormalizeCurrentAccount();
        }

        public static AccountStore Instance
        {
            get { return LazyInstance.Value; }
        }

        public ObservableCollection<LauncherAccount> Accounts
        {
            get { return _accounts; }
        }

        public LauncherAccount CurrentAccount
        {
            get { return _accounts.FirstOrDefault(account => account.IsCurrent); }
        }

        public string CurrentAccountName
        {
            get
            {
                LauncherAccount account = CurrentAccount;
                return account == null ? "未登录" : account.DisplayName;
            }
        }

        public bool HasAccounts
        {
            get { return _accounts.Count > 0; }
        }

        public event EventHandler Changed;

        public LauncherAccount AddOrUpdate(LauncherAccount candidate)
        {
            if (candidate == null)
            {
                throw new ArgumentNullException(nameof(candidate));
            }

            LauncherAccount target = _accounts.FirstOrDefault(
                account => !string.IsNullOrEmpty(account.Id)
                           && !string.IsNullOrEmpty(candidate.Id)
                           && account.Id == candidate.Id);

            if (target == null)
            {
                candidate.CreatedAt = DateTime.Now;
                candidate.LastUsed = DateTime.Now;
                _accounts.Add(candidate);
                target = candidate;
            }
            else
            {
                target.Nickname = candidate.Nickname;
                target.AccountName = candidate.AccountName;
                target.LoginType = candidate.LoginType;
                target.SauthJson = candidate.SauthJson;
                target.LastUsed = DateTime.Now;
            }

            SetCurrentFlags(target);
            Save();
            RaiseChanged();
            return target;
        }

        public void SetCurrent(LauncherAccount account)
        {
            if (account == null || !_accounts.Contains(account) || account.IsCurrent)
            {
                return;
            }

            SetCurrentFlags(account);
            Save();
            RaiseChanged();
        }

        public void Remove(LauncherAccount account)
        {
            if (account == null || !_accounts.Contains(account))
            {
                return;
            }

            bool wasCurrent = account.IsCurrent;
            _accounts.Remove(account);

            if (wasCurrent && _accounts.Count > 0)
            {
                _accounts[0].IsCurrent = true;
            }

            Save();
            RaiseChanged();
        }

        private void SetCurrentFlags(LauncherAccount current)
        {
            foreach (LauncherAccount account in _accounts)
            {
                account.IsCurrent = ReferenceEquals(account, current);
            }
        }

        private void NormalizeCurrentAccount()
        {
            if (_accounts.Count == 0)
            {
                return;
            }

            LauncherAccount current = _accounts.FirstOrDefault(account => account.IsCurrent);
            if (current == null)
            {
                _accounts[0].IsCurrent = true;
                return;
            }

            SetCurrentFlags(current);
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(AccountsPath))
                {
                    return;
                }

                var loaded = JsonConvert.DeserializeObject<ObservableCollection<LauncherAccount>>(
                    File.ReadAllText(AccountsPath));

                if (loaded == null)
                {
                    return;
                }

                foreach (LauncherAccount account in loaded)
                {
                    _accounts.Add(account);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[AccountStore] 加载账号失败: " + ex.Message);
            }
        }

        private void Save()
        {
            try
            {
                string directory = Path.GetDirectoryName(AccountsPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllText(AccountsPath, JsonConvert.SerializeObject(_accounts, Formatting.Indented));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[AccountStore] 保存账号失败: " + ex.Message);
            }
        }

        private void RaiseChanged()
        {
            OnPropertyChanged(nameof(CurrentAccount));
            OnPropertyChanged(nameof(CurrentAccountName));
            OnPropertyChanged(nameof(HasAccounts));
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private static string AccountsPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    MpayOptions.AppDataFolderName,
                    "accounts.json");
            }
        }
    }
}
