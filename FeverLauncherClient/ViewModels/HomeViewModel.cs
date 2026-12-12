using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using FeverLauncherClient.Common;
using FeverLauncherClient.Models;
using FeverLauncherClient.Services;

namespace FeverLauncherClient.ViewModels
{
    /// <summary>
    /// Lists the Minecraft editions and the signed-in account's games, and
    /// provides download and launch actions for the selected game.
    /// </summary>
    public sealed class HomeViewModel : ObservableObject
    {
        private readonly INavigationService _navigation;
        private readonly AccountStore _accountStore;
        private readonly GameStoreService _gameStore;
        private readonly DownloadManager _downloadManager;
        private readonly InstallRegistry _installs;
        private readonly GameMaintenanceService _maintenance;

        private bool _isLoading;
        private bool _hasError;
        private string _errorText;
        private string _statusText;
        private LibraryGame _selectedGame;
        private bool _isLaunching;
        private bool _isDirty = true;
        private bool _authPromptShown;

        /// <summary>App id of the running verification (0 when nothing runs).</summary>
        private int _verifyAppId;

        private int _verifyPercent;

        public HomeViewModel(INavigationService navigation)
        {
            _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
            _accountStore = AccountStore.Instance;
            _gameStore = GameStoreService.Instance;
            _downloadManager = DownloadManager.Instance;
            _installs = InstallRegistry.Instance;
            _maintenance = GameMaintenanceService.Instance;

            Library = new ObservableCollection<LibraryGame>();
            Groups = new ObservableCollection<GameGroup>();

            SelectGameCommand = new RelayCommand(SelectGame);
            LaunchCommand = new RelayCommand(Launch, () => !IsLaunching && !IsLibraryEmpty);
            VerifyGameCommand = new AsyncRelayCommand(VerifySelectedGameAsync);
            UninstallGameCommand = new AsyncRelayCommand(UninstallSelectedGameAsync);
            OpenInstallFolderCommand = new RelayCommand(OpenSelectedGameFolder);
            GoAccountsCommand = new RelayCommand(() => _navigation.Navigate(Routes.Accounts));
            OpenGamesCommand = new RelayCommand(() => _navigation.Navigate(Routes.Games));
            RetryCommand = new AsyncRelayCommand(() => ReloadAsync(true));
            RefreshCommand = new AsyncRelayCommand(() => ReloadAsync(true));
            DownloadCommand = new AsyncRelayCommand(DownloadDefaultGameAsync);

            _accountStore.Changed += OnAccountsChanged;
            _gameStore.LibraryChanged += OnLibraryChanged;
            _installs.Changed += OnInstallsChanged;

            _errorText = string.Empty;
            _statusText = "准备就绪";
        }

        public ObservableCollection<LibraryGame> Library { get; }

        /// <summary>
        /// Library grouped by category: the two Minecraft editions under
        /// "我的世界", every other owned game under "其他游戏".
        /// </summary>
        public ObservableCollection<GameGroup> Groups { get; }

        public bool HasAccount
        {
            get { return _accountStore.CurrentAccount != null; }
        }

        public string AccountName
        {
            get
            {
                return _accountStore.CurrentAccount == null
                    ? "未登录"
                    : _accountStore.CurrentAccount.DisplayName;
            }
        }

        public string AccountTypeText
        {
            get
            {
                return _accountStore.CurrentAccount == null
                    ? "尚未登录账号"
                    : _accountStore.CurrentAccount.TypeDisplay + " · 已登录";
            }
        }

        public bool IsLoading
        {
            get { return _isLoading; }
            private set
            {
                if (SetProperty(ref _isLoading, value))
                {
                    RaiseStateProperties();
                }
            }
        }

        public bool HasError
        {
            get { return _hasError; }
            private set { SetProperty(ref _hasError, value); }
        }

        public string ErrorText
        {
            get { return _errorText; }
            private set { SetProperty(ref _errorText, value); }
        }

        public string StatusText
        {
            get { return _statusText; }
            private set { SetProperty(ref _statusText, value); }
        }

        public bool IsLibraryEmpty
        {
            get { return !_isLoading && Library.Count == 0; }
        }

        public bool IsLibraryVisible
        {
            get { return !_isLoading && Library.Count > 0; }
        }

        public LibraryGame SelectedGame
        {
            get { return _selectedGame; }
            private set
            {
                if (SetProperty(ref _selectedGame, value))
                {
                    OnPropertyChanged(nameof(SelectedGameTitle));
                    OnPropertyChanged(nameof(SelectedGameSubtitle));
                    OnPropertyChanged(nameof(SelectedGameInstalled));
                    OnPropertyChanged(nameof(SelectedGameImported));
                    OnPropertyChanged(nameof(PrimaryActionText));
                    OnPropertyChanged(nameof(PrimaryActionCommand));
                    RaiseVerifyState();
                    (LaunchCommand as RelayCommand)?.RaiseCanExecuteChanged();
                }
            }
        }

        public string SelectedGameTitle
        {
            get { return _selectedGame == null ? "未选择游戏" : _selectedGame.DisplayTitle; }
        }

        public string SelectedGameSubtitle
        {
            get
            {
                if (_selectedGame == null)
                {
                    return HasLibrary
                        ? "从上面的游戏库选择要启动的游戏"
                        : "游戏库为空，点击右侧按钮下载游戏";
                }

                if (!SelectedGameInstalled)
                {
                    string edition = _selectedGame.EditionName;
                    return string.IsNullOrEmpty(edition)
                        ? "尚未下载 · 点击右侧按钮下载游戏"
                        : "尚未下载 · " + edition;
                }

                string status = _selectedGame.StatusText;
                if (string.IsNullOrEmpty(status))
                {
                    status = "已安装";
                }

                string subtitle = _selectedGame.SubtitleText;
                return string.IsNullOrEmpty(subtitle) ? status : status + " · " + subtitle;
            }
        }

        public bool IsLaunching
        {
            get { return _isLaunching; }
            private set
            {
                if (SetProperty(ref _isLaunching, value))
                {
                    OnPropertyChanged(nameof(LaunchButtonText));
                    (LaunchCommand as RelayCommand)?.RaiseCanExecuteChanged();
                }
            }
        }

        public string LaunchButtonText
        {
            get { return _isLaunching ? "正在启动..." : "启动游戏"; }
        }

        /// <summary>Text of the single primary button: launch, or download when empty.</summary>
        public bool SelectedGameInstalled
        {
            get
            {
                return _selectedGame != null && _installs.IsInstalled(_selectedGame.AppId);
            }
        }

        /// <summary>True when the selected game was bound from an official install.</summary>
        public bool SelectedGameImported
        {
            get
            {
                if (_selectedGame == null)
                {
                    return false;
                }

                InstalledGame record = _installs.Get(_selectedGame.AppId);
                return record != null && record.IsImported;
            }
        }

        public string PrimaryActionText
        {
            get
            {
                if (!HasLibrary || !SelectedGameInstalled)
                {
                    return "下载游戏";
                }

                return LaunchButtonText;
            }
        }

        /// <summary>True while a verification runs (any game).</summary>
        public bool IsVerifying
        {
            get { return _verifyAppId != 0; }
        }

        /// <summary>
        /// True when the verification in progress belongs to the selected game,
        /// so its progress can be shown again after switching games and back.
        /// </summary>
        public bool IsSelectedGameVerifying
        {
            get
            {
                return _verifyAppId != 0
                       && _selectedGame != null
                       && _selectedGame.AppId == _verifyAppId;
            }
        }

        public double VerifyProgress
        {
            get { return _verifyPercent; }
        }

        public string VerifyProgressText
        {
            get { return _verifyPercent + "%"; }
        }

        public ICommand PrimaryActionCommand
        {
            get
            {
                return HasLibrary && SelectedGameInstalled ? LaunchCommand : DownloadCommand;
            }
        }

        public bool HasLibrary
        {
            get { return Library.Count > 0; }
        }

        public ICommand SelectGameCommand { get; }

        public ICommand LaunchCommand { get; }

        public ICommand VerifyGameCommand { get; }

        public ICommand UninstallGameCommand { get; }

        public ICommand OpenInstallFolderCommand { get; }

        public ICommand GoAccountsCommand { get; }

        public ICommand OpenGamesCommand { get; }

        public ICommand RetryCommand { get; }

        /// <summary>Reloads the game library from the store (home page refresh).</summary>
        public ICommand RefreshCommand { get; }

        public ICommand DownloadCommand { get; }

        // ----------------- Loading ----------------- //

        /// <summary>Reloads the library when the cached data is stale.</summary>
        public async Task EnsureLoadedAsync()
        {
            if (IsLoading || !_isDirty)
            {
                return;
            }

            await ReloadAsync(false).ConfigureAwait(true);
        }

        public async Task ReloadAsync(bool force)
        {
            if (IsLoading || (!force && !_isDirty))
            {
                return;
            }

            IsLoading = true;
            HasError = false;
            ErrorText = string.Empty;

            try
            {
                LauncherAccount account = _accountStore.CurrentAccount;
                if (account == null)
                {
                    SetLibrary(Array.Empty<LibraryGame>());
                    StatusText = "请先登录账号后再启动游戏。";
                    _isDirty = false;
                    return;
                }

                StatusText = "正在登录账号并读取游戏库...";

                GameStoreSession session = await _gameStore
                    .LoginAsync(account.SauthJson, CancellationToken.None)
                    .ConfigureAwait(true);

                IReadOnlyList<LibraryGame> games = await _gameStore
                    .GetLibraryAsync(session, CancellationToken.None)
                    .ConfigureAwait(true);

                SetLibrary(games);
                _isDirty = false;
                StatusText = "已登录 " + account.DisplayName + " · 游戏库共 " + Library.Count + " 款游戏";
            }
            catch (GameStoreAuthException ex)
            {
                SetLibrary(Array.Empty<LibraryGame>());
                HasError = true;
                ErrorText = "账号登录凭据已失效，请重新登录。";
                StatusText = "账号登录凭据已失效，请重新登录。";
                Log.Warn("Home", "登录失效", ex);
                await PromptReloginAsync();
            }
            catch (Exception ex)
            {
                if (!HasLibrary)
                {
                    SetLibrary(Array.Empty<LibraryGame>());
                }

                HasError = true;
                ErrorText = ex.Message;
                StatusText = "读取游戏库失败。";
                Log.Error("Home", "读取游戏库失败", ex);
            }
            finally
            {
                IsLoading = false;
                RaiseStateProperties();
            }
        }

        private void SetLibrary(IEnumerable<LibraryGame> games)
        {
            int? selectedAppId = SelectedGame?.AppId;
            Library.Clear();
            foreach (LibraryGame game in games)
            {
                Library.Add(game);
            }

            AddMinecraftEdition(
                LibraryGame.MinecraftBedrockAppId,
                "MCBedrock",
                "https://loadingbaycn.fp.ps.netease.com/file/689d98fbe8030a97d749c33aX0SE3Im006",
                "https://loadingbaycn.fp.ps.netease.com/file/68d257a2de358d96f8a247a057PFCpk806");
            AddMinecraftEdition(
                LibraryGame.MinecraftJavaAppId,
                "MC",
                "https://loadingbaycn.fp.ps.netease.com/file/65af8fa4ce7ec33a41021ccdViCyU00c05",
                "https://loadingbaycn.fp.ps.netease.com/file/6ae4011da72c7f723137d84cbuOMUHD507");

            LibraryGame selected = Library.FirstOrDefault(game => game.AppId == selectedAppId);
            SelectGame(selected ?? Library[0]);
            RefreshInstallState();
            RebuildGroups();
        }

        /// <summary>
        /// Rebuilds the categorized view. The two Minecraft editions always get
        /// their own "我的世界" category, so the page shows them even when the
        /// store library does not list them.
        /// </summary>
        private void RebuildGroups()
        {
            Groups.Clear();

            var minecraft = new GameGroup(
                LibraryGame.MinecraftCategoryName,
                "基岩互通版与 Java 经典版");
            var others = new GameGroup(
                LibraryGame.OtherCategoryName,
                "游戏库中的其他游戏");

            foreach (LibraryGame game in Library)
            {
                if (game.IsMinecraftEdition)
                {
                    minecraft.Games.Add(game);
                }
                else
                {
                    others.Games.Add(game);
                }
            }

            Groups.Add(minecraft);
            Groups.Add(others);

            foreach (GameGroup group in Groups)
            {
                group.RefreshHeader();
            }

            OnPropertyChanged(nameof(HasLibrary));
        }

        /// <summary>Updates the "已安装 / 未安装" state of every tile.</summary>
        private void RefreshInstallState()
        {
            foreach (LibraryGame game in Library)
            {
                game.IsInstalled = _installs.IsInstalled(game.AppId);
            }
        }

        private void AddMinecraftEdition(int appId, string appName, string icon, string mainImage)
        {
            if (Library.Any(game => game.AppId == appId))
            {
                return;
            }

            Library.Add(new LibraryGame
            {
                AppId = appId,
                AppName = appName,
                AppType = 1,
                DisplayName = "我的世界",
                GameId = "x19",
                Icon = icon,
                MainImage = mainImage,
                IsOwned = false
            });
        }

        // ----------------- Commands ----------------- //

        /// <summary>
        /// Starts the game requested by a desktop shortcut. The library is
        /// loaded first, then the game is selected and the normal launch
        /// pipeline (and launch dialog) is started.
        /// </summary>
        public async Task<bool> AutoLaunchAsync(int appId)
        {
            try
            {
                await EnsureLoadedAsync().ConfigureAwait(true);
            }
            catch (Exception)
            {
                // ReloadAsync surfaces failures through the page state.
            }

            LibraryGame game = Library.FirstOrDefault(candidate => candidate.AppId == appId);
            if (game == null)
            {
                StatusText = "快捷方式指向的游戏不在当前账号的游戏库中。";
                return false;
            }

            SelectGame(game);

            if (!SelectedGameInstalled)
            {
                StatusText = "“" + game.DisplayTitle + "”还没有安装，请先下载游戏后再使用快捷方式。";
                return false;
            }

            if (IsLaunching)
            {
                return false;
            }

            Launch();
            return IsLaunching;
        }

        private void SelectGame(object parameter)
        {
            SelectGame(parameter as LibraryGame);
        }

        private void SelectGame(LibraryGame game)
        {
            foreach (LibraryGame item in Library)
            {
                item.IsSelected = ReferenceEquals(item, game);
            }

            SelectedGame = game;
            if (game != null)
            {
                StatusText = IsSelectedGameVerifying
                    ? "正在校验 " + game.DisplayTitle + " 的文件... " + _verifyPercent + "%"
                    : "已选择 " + game.DisplayTitle + "。";
            }
        }

        private Task DownloadDefaultGameAsync()
        {
            // The manager registers the job synchronously, so the download center
            // already shows it when navigation happens. When a game is selected but
            // not downloaded yet, that game is downloaded instead of the default.
            LibraryGame selected = SelectedGame;
            int appId = selected == null ? GameDownloadService.DefaultGameAppId : selected.AppId;
            string name = selected == null ? GameDownloadService.DefaultGameName : selected.DisplayTitle;

            string appName = selected == null ? string.Empty : selected.AppName;
            var ignored = _downloadManager.StartAsync(appId, name, appName);
            _navigation.Navigate(Routes.Downloads);
            return Task.CompletedTask;
        }

        private void Launch()
        {
            LibraryGame game = SelectedGame;
            if (game == null || IsLaunching)
            {
                return;
            }

            if (!HasAccount)
            {
                StatusText = "请先登录账号后再启动游戏。";
                return;
            }

            InstalledGame record = _installs.Get(game.AppId);
            string folder = _installs.GetInstallPath(record);
            if (record == null || string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                StatusText = "没有找到安装目录，请重新下载游戏。";
                return;
            }

            // Starting while a download or repair writes into the same folder
            // would make both operations fight over the files.
            if (_downloadManager.Jobs.Any(job => job.AppId == game.AppId && job.IsRunning))
            {
                StatusText = "该游戏正在下载或修复，请等待完成后再启动。";
                return;
            }

            if (_verifyAppId == game.AppId)
            {
                StatusText = "正在校验该游戏的文件，请等待完成后再启动。";
                return;
            }

            EventHandler<GameLaunchRequestedEventArgs> handler = LaunchRequested;
            if (handler == null)
            {
                StatusText = "启动界面不可用。";
                return;
            }

            IsLaunching = true;
            StatusText = "正在启动 " + game.DisplayTitle + " ...";
            handler(this, new GameLaunchRequestedEventArgs(game.AppId, game.DisplayTitle));
        }

        /// <summary>Called by the page once the launch dialog has closed.</summary>
        public void EndLaunch(string message)
        {
            IsLaunching = false;

            if (!string.IsNullOrEmpty(message))
            {
                StatusText = message;
            }
        }

        // ----------------- Maintenance ----------------- //

        /// <summary>
        /// Verifies the installed files. When something is missing or corrupted
        /// the launcher starts a repair download (intact files are skipped) and
        /// jumps to the download center so the progress is visible there.
        /// Only one verification can run at a time: repeated triggers while a
        /// check is still running would read the same files several times and
        /// stall the UI.
        /// </summary>
        public async Task VerifySelectedGameAsync()
        {
            LibraryGame game = SelectedGame;
            if (game == null)
            {
                return;
            }

            if (!SelectedGameInstalled)
            {
                StatusText = "还没有安装该游戏。";
                return;
            }

            if (_verifyAppId != 0)
            {
                StatusText = _verifyAppId == game.AppId
                    ? "正在校验该游戏的文件，请等待完成。"
                    : "已有校验任务正在进行，请等待完成。";
                return;
            }

            // A running download / repair of the same game would be read and
            // written at the same time, so wait until it is finished.
            bool busy = _downloadManager.Jobs.Any(
                job => job.AppId == game.AppId && job.IsRunning);
            if (busy)
            {
                StatusText = "该游戏有正在进行的下载或修复任务，请等待完成后再校验。";
                return;
            }

            int appId = game.AppId;
            string title = game.DisplayTitle;

            _verifyAppId = appId;
            _verifyPercent = 0;
            RaiseVerifyState();

            StatusText = "正在校验 " + title + " 的文件...";

            try
            {
                var progress = new Progress<int>(
                    percent =>
                    {
                        _verifyPercent = Math.Max(0, Math.Min(100, percent));

                        // Only the selected game owns the status line; the inline
                        // progress bar covers the case where the user switched away
                        // and came back.
                        if (IsSelectedGameVerifying)
                        {
                            RaiseVerifyState();
                            StatusText = "正在校验 " + title + " 的文件... " + _verifyPercent + "%";
                        }
                    });

                IntegrityVerificationResult result = await _maintenance
                    .VerifyAsync(appId, progress, CancellationToken.None)
                    .ConfigureAwait(true);

                _verifyPercent = 100;

                if (!result.IsSupported)
                {
                    SetVerifyStatus(appId, "该游戏由安装器安装，暂不支持逐文件校验。");
                    await AppDialog.ShowMessageAsync(
                        "文件完整性校验",
                        "“" + title + "”由安装器安装，没有逐文件清单，暂不支持完整性校验。");
                    return;
                }

                if (result.IsHealthy)
                {
                    SetVerifyStatus(appId, "文件校验完成：" + result.TotalFiles + " 个文件全部正常。");
                    await AppDialog.ShowMessageAsync(
                        "文件完整性校验",
                        "“" + title + "”完整，共校验 " + result.TotalFiles + " 个文件。");
                    return;
                }

                SetVerifyStatus(appId, "检测到 " + result.ProblemFiles + " 个文件缺失或损坏，正在自动修复...");

                InstalledGame record = _installs.Get(appId);
                string targetFolder = record == null ? null : _installs.GetInstallPath(record);

                await _downloadManager
                    .StartRepairAsync(appId, title, game.AppName, result.ProblemNames, targetFolder)
                    .ConfigureAwait(true);

                // Open the download center on this very task.
                _downloadManager.RequestOpenJob(appId);
                _navigation.Navigate(Routes.Downloads);
            }
            catch (Exception ex)
            {
                SetVerifyStatus(appId, "文件校验失败：" + ex.Message);
                Log.Error("Home", "文件校验失败: " + title, ex);
                await AppDialog.ShowMessageAsync("文件完整性校验", ex.Message);
            }
            finally
            {
                _verifyAppId = 0;
                _verifyPercent = 0;
                RaiseVerifyState();
            }
        }

        public async Task UninstallSelectedGameAsync()
        {
            LibraryGame game = SelectedGame;
            if (game == null)
            {
                return;
            }

            if (!SelectedGameInstalled)
            {
                StatusText = "还没有安装该游戏。";
                return;
            }

            bool confirmed = await AppDialog.ConfirmAsync(
                "卸载游戏",
                "确定卸载 “" + game.DisplayTitle + "” 吗？游戏文件会被删除。",
                "卸载",
                "取消");

            if (!confirmed)
            {
                return;
            }

            StatusText = "正在卸载 " + game.DisplayTitle + " ...";

            try
            {
                MaintenanceResult result = await _maintenance
                    .UninstallAsync(game.AppId, CancellationToken.None)
                    .ConfigureAwait(true);

                StatusText = result.Message;

                if (!result.Succeeded)
                {
                    await AppDialog.ShowMessageAsync("卸载游戏", result.Message);
                }

                RaiseStateProperties();
            }
            catch (Exception ex)
            {
                StatusText = "卸载失败：" + ex.Message;
                Log.Error("Home", "卸载失败: " + game.DisplayTitle, ex);
                await AppDialog.ShowMessageAsync("卸载游戏", ex.Message);
            }
        }

        /// <summary>
        /// Removes an imported game from the launcher without deleting its files
        /// (the official installation stays on disk).
        /// </summary>
        public async Task UnbindSelectedGameAsync()
        {
            LibraryGame game = SelectedGame;
            if (game == null)
            {
                return;
            }

            InstalledGame record = _installs.Get(game.AppId);
            if (record == null || !record.IsImported)
            {
                StatusText = "该游戏不是导入的游戏。";
                return;
            }

            bool confirmed = await AppDialog.ConfirmAsync(
                "取消绑定",
                "确定取消绑定 “" + game.DisplayTitle + "” 吗？只会移除本启动器中的绑定，不会删除任何游戏文件。",
                "取消绑定",
                "保留");

            if (!confirmed)
            {
                return;
            }

            _installs.Remove(game.AppId);
            StatusText = "已取消绑定 " + game.DisplayTitle + "，游戏文件仍保留在：" + record.Folder;
            RaiseStateProperties();
        }

        public void OpenSelectedGameFolder()
        {
            LibraryGame game = SelectedGame;
            if (game == null)
            {
                return;
            }

            InstalledGame record = _installs.Get(game.AppId);
            string folder = _installs.GetInstallPath(record);

            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                StatusText = "没有找到安装目录。";
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                StatusText = "无法打开目录：" + ex.Message;
                Log.Warn("Home", "无法打开安装目录: " + folder, ex);
            }
        }

        /// <summary>Raised when the user starts the selected game (shown as a dialog).</summary>
        public event EventHandler<GameLaunchRequestedEventArgs> LaunchRequested;

        private async Task PromptReloginAsync()
        {
            if (_authPromptShown)
            {
                return;
            }

            _authPromptShown = true;

            bool goAccounts = await AppDialog.ConfirmAsync(
                "账号登录已失效",
                "当前账号的登录凭据已失效，请重新登录后再使用游戏库和启动功能。",
                "去登录",
                "取消");

            if (goAccounts)
            {
                _navigation.Navigate(Routes.Accounts);
            }
        }

        // ----------------- Change notifications ----------------- //

        private void OnAccountsChanged(object sender, EventArgs e)
        {
            _authPromptShown = false;
            OnPropertyChanged(nameof(HasAccount));
            OnPropertyChanged(nameof(AccountName));
            OnPropertyChanged(nameof(AccountTypeText));
            _isDirty = true;
        }

        private void OnLibraryChanged(object sender, EventArgs e)
        {
            _isDirty = true;
        }

        private void OnInstallsChanged(object sender, EventArgs e)
        {
            RefreshInstallState();
            OnPropertyChanged(nameof(SelectedGameInstalled));
            OnPropertyChanged(nameof(SelectedGameImported));
            OnPropertyChanged(nameof(PrimaryActionText));
            OnPropertyChanged(nameof(PrimaryActionCommand));
            OnPropertyChanged(nameof(SelectedGameSubtitle));
        }

        private void RaiseStateProperties()
        {
            OnPropertyChanged(nameof(IsLibraryEmpty));
            OnPropertyChanged(nameof(IsLibraryVisible));
            OnPropertyChanged(nameof(HasLibrary));
            OnPropertyChanged(nameof(PrimaryActionText));
            OnPropertyChanged(nameof(PrimaryActionCommand));
            OnPropertyChanged(nameof(SelectedGameSubtitle));
            OnPropertyChanged(nameof(SelectedGameInstalled));
            OnPropertyChanged(nameof(SelectedGameImported));
            RaiseVerifyState();
            (LaunchCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (RefreshCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        }

        private void RaiseVerifyState()
        {
            OnPropertyChanged(nameof(IsVerifying));
            OnPropertyChanged(nameof(IsSelectedGameVerifying));
            OnPropertyChanged(nameof(VerifyProgress));
            OnPropertyChanged(nameof(VerifyProgressText));
        }

        /// <summary>
        /// Updates the status line only when the verified game is still selected,
        /// so finishing a check never overwrites the status of another game.
        /// </summary>
        private void SetVerifyStatus(int appId, string text)
        {
            if (_selectedGame != null && _selectedGame.AppId == appId)
            {
                StatusText = text;
            }
        }
    }

    /// <summary>Tells the page which game the launch dialog should start.</summary>
    public sealed class GameLaunchRequestedEventArgs : EventArgs
    {
        public GameLaunchRequestedEventArgs(int appId, string title)
        {
            AppId = appId;
            Title = title;
        }

        public int AppId { get; }

        public string Title { get; }
    }
}
