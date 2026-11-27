using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using FeverLauncherClient.Common;
using FeverLauncherClient.Models;
using FeverLauncherClient.Services;

namespace FeverLauncherClient.ViewModels
{
    /// <summary>
    /// Loads the online game store through the launcher web gateway, shows the
    /// store goods of a game and claims free goods. Every load signs the selected
    /// account in again, as the official client does.
    /// </summary>
    public sealed class GamesViewModel : ObservableObject
    {
        private readonly INavigationService _navigation;
        private readonly AccountStore _accountStore;
        private readonly GameStoreService _gameStore;
        private readonly DownloadManager _downloadManager;
        private readonly AsyncRelayCommand _refreshCommand;

        private CancellationTokenSource _loadSource;
        private GameStoreSession _session;
        private bool _isLoaded;
        private bool _isLoading;
        private bool _hasError;
        private string _errorText;
        private string _statusText;
        private GameStoreItem _detailGame;
        private bool _isDetailOpen;

        private StoreGoods _goods;
        private bool _isGoodsLoading;
        private bool _hasGoodsError;
        private string _goodsErrorText;
        private bool _isPurchasing;
        private string _purchaseStatusText;
        private bool _isPurchaseSuccess;
        private bool _isPurchaseError;
        private bool _authPromptShown;

        public GamesViewModel(INavigationService navigation)
        {
            _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
            _accountStore = AccountStore.Instance;
            _gameStore = GameStoreService.Instance;
            _downloadManager = DownloadManager.Instance;
            _accountStore.Changed += OnAccountsChanged;

            Games = new ObservableCollection<GameStoreItem>();
            _refreshCommand = new AsyncRelayCommand(RefreshAsync);

            OpenDetailCommand = new RelayCommand(OpenDetail);
            CloseDetailCommand = new RelayCommand(CloseDetailCore);
            GoAccountsCommand = new RelayCommand(() => _navigation.Navigate(Routes.Accounts));
            OpenLinkCommand = new RelayCommand(OpenLink);
            PurchaseCommand = new AsyncRelayCommand(PurchaseAsync);
            RetryGoodsCommand = new AsyncRelayCommand(ReloadGoodsAsync);
            DownloadGameCommand = new AsyncRelayCommand(DownloadGameAsync);

            _errorText = string.Empty;
            _statusText = "尚未加载游戏列表。";
            _goodsErrorText = string.Empty;
            _purchaseStatusText = string.Empty;
        }

        public ObservableCollection<GameStoreItem> Games { get; }

        public bool HasAccount
        {
            get { return _accountStore.CurrentAccount != null; }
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
            private set
            {
                if (SetProperty(ref _hasError, value))
                {
                    RaiseStateProperties();
                }
            }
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

        public bool IsEmpty
        {
            get { return !_isLoading && !_hasError && HasAccount && Games.Count == 0; }
        }

        public bool ShowLoginPrompt
        {
            get { return !_isLoading && !HasAccount; }
        }

        public bool IsDetailOpen
        {
            get { return _isDetailOpen; }
            private set { SetProperty(ref _isDetailOpen, value); }
        }

        public GameStoreItem DetailGame
        {
            get { return _detailGame; }
            private set
            {
                if (SetProperty(ref _detailGame, value))
                {
                    OnPropertyChanged(nameof(DetailMetaText));
                    OnPropertyChanged(nameof(DetailDescription));
                    OnPropertyChanged(nameof(DetailTitle));
                }
            }
        }

        public string DetailTitle
        {
            get { return _detailGame == null ? string.Empty : _detailGame.DisplayTitle; }
        }

        public string DetailMetaText
        {
            get { return _detailGame == null ? string.Empty : _detailGame.DetailMetaText; }
        }

        public string DetailDescription
        {
            get { return _detailGame == null ? string.Empty : _detailGame.DescriptionText; }
        }

        // ----------------- Goods ----------------- //

        public StoreGoods Goods
        {
            get { return _goods; }
            private set
            {
                if (SetProperty(ref _goods, value))
                {
                    RaiseGoodsProperties();
                }
            }
        }

        public bool HasGoods
        {
            get { return _goods != null; }
        }

        public bool IsGoodsLoading
        {
            get { return _isGoodsLoading; }
            private set
            {
                if (SetProperty(ref _isGoodsLoading, value))
                {
                    OnPropertyChanged(nameof(IsGoodsReady));
                }
            }
        }

        public bool HasGoodsError
        {
            get { return _hasGoodsError; }
            private set { SetProperty(ref _hasGoodsError, value); }
        }

        public string GoodsErrorText
        {
            get { return _goodsErrorText; }
            private set { SetProperty(ref _goodsErrorText, value); }
        }

        public bool IsGoodsReady
        {
            get { return !_isGoodsLoading && !_hasGoodsError; }
        }

        public bool IsPurchasing
        {
            get { return _isPurchasing; }
            private set
            {
                if (SetProperty(ref _isPurchasing, value))
                {
                    OnPropertyChanged(nameof(CanFreeGain));
                    OnPropertyChanged(nameof(PurchaseButtonText));
                }
            }
        }

        public bool CanFreeGain
        {
            get { return _goods != null && _goods.CanFreeGain && !_isPurchasing; }
        }

        public bool IsOwned
        {
            get { return _goods != null && _goods.IsOwnedAnywhere; }
        }

        public bool NeedsPaidPurchase
        {
            get { return _goods != null && _goods.NeedsPaidPurchase; }
        }

        public bool HasPurchaseStatus
        {
            get { return !string.IsNullOrWhiteSpace(_purchaseStatusText); }
        }

        public string PurchaseStatusText
        {
            get { return _purchaseStatusText; }
            private set
            {
                if (SetProperty(ref _purchaseStatusText, value))
                {
                    OnPropertyChanged(nameof(HasPurchaseStatus));
                }
            }
        }

        public bool IsPurchaseSuccess
        {
            get { return _isPurchaseSuccess; }
            private set { SetProperty(ref _isPurchaseSuccess, value); }
        }

        public bool IsPurchaseError
        {
            get { return _isPurchaseError; }
            private set { SetProperty(ref _isPurchaseError, value); }
        }

        public string PurchaseButtonText
        {
            get { return _isPurchasing ? "正在领取..." : "免费领取"; }
        }

        public string GoodsPriceText
        {
            get { return _goods == null ? "—" : _goods.PriceDisplay; }
        }

        public string GoodsIdText
        {
            get { return _goods == null ? "—" : _goods.GoodsIdText; }
        }

        public string GoodsDeveloperText
        {
            get { return _goods == null ? "—" : _goods.DeveloperText; }
        }

        public string GoodsPublisherText
        {
            get { return _goods == null ? "—" : _goods.PublisherText; }
        }

        public string GoodsGenresText
        {
            get
            {
                if (_goods == null || string.IsNullOrWhiteSpace(_goods.GenresText))
                {
                    return "—";
                }

                return _goods.GenresText;
            }
        }

        public string GoodsPlatformsText
        {
            get { return _goods == null ? "—" : _goods.PlatformsText; }
        }

        public string GoodsIntroduction
        {
            get
            {
                if (_goods == null)
                {
                    return string.Empty;
                }

                if (_goods.HasIntroduction)
                {
                    return _goods.Introduction;
                }

                return _detailGame == null ? string.Empty : _detailGame.DescriptionText;
            }
        }

        public AsyncRelayCommand RefreshCommand
        {
            get { return _refreshCommand; }
        }

        public ICommand OpenDetailCommand { get; }

        public ICommand CloseDetailCommand { get; }

        public ICommand GoAccountsCommand { get; }

        public ICommand OpenLinkCommand { get; }

        public ICommand PurchaseCommand { get; }

        public ICommand RetryGoodsCommand { get; }

        public ICommand DownloadGameCommand { get; }

        // ----------------- Loading ----------------- //

        /// <summary>Loads the list once; later calls are no-ops until invalidated.</summary>
        public async Task EnsureLoadedAsync()
        {
            if (_isLoaded || IsLoading)
            {
                return;
            }

            await LoadAsync().ConfigureAwait(true);
        }

        private async Task RefreshAsync()
        {
            _isLoaded = false;
            await LoadAsync().ConfigureAwait(true);
        }

        private async Task LoadAsync()
        {
            CancellationTokenSource source = new CancellationTokenSource();
            CancellationTokenSource previous = Interlocked.Exchange(ref _loadSource, source);
            if (previous != null)
            {
                previous.Cancel();
                previous.Dispose();
            }

            CloseDetailCore();
            HasError = false;
            ErrorText = string.Empty;

            LauncherAccount account = _accountStore.CurrentAccount;
            if (account == null)
            {
                _session = null;
                Games.Clear();
                OnPropertyChanged(nameof(IsEmpty));
                StatusText = "请先登录一个网易账号。";
                IsLoading = false;
                _isLoaded = true;
                return;
            }

            IsLoading = true;
            StatusText = "正在登录账号并获取游戏列表...";

            try
            {
                GameStoreSession session = await _gameStore
                    .LoginAsync(account.SauthJson, source.Token)
                    .ConfigureAwait(true);

                IReadOnlyList<GameStoreItem> items = await _gameStore
                    .GetHotGamesAsync(session, null, source.Token)
                    .ConfigureAwait(true);

                source.Token.ThrowIfCancellationRequested();

                _session = session;
                Games.Clear();
                foreach (GameStoreItem item in items)
                {
                    Games.Add(item);
                }

                _isLoaded = true;
                StatusText = "已登录 " + account.DisplayName + " · 共 " + Games.Count + " 款游戏";
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (GameStoreAuthException ex)
            {
                _session = null;
                Games.Clear();
                HasError = true;
                ErrorText = "账号登录凭据已失效，请重新登录。";
                StatusText = "账号登录凭据已失效，请重新登录。";
                Debug.WriteLine("[Games] 登录失效: " + ex.Message);
                await PromptReloginAsync();
            }
            catch (Exception ex)
            {
                _session = null;
                Games.Clear();
                HasError = true;
                ErrorText = ex.Message;
                StatusText = "获取游戏列表失败。";
            }
            finally
            {
                IsLoading = false;
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(ShowLoginPrompt));
            }
        }

        // ----------------- Detail ----------------- //

        private void OpenDetail(object parameter)
        {
            var item = parameter as GameStoreItem;
            if (item == null)
            {
                return;
            }

            ResetGoods();
            DetailGame = item;
            IsDetailOpen = true;

            // Load the store goods in the background; failures stay local to the
            // detail panel so the list keeps working.
            var ignored = LoadGoodsAsync(item);
        }

        private void CloseDetail(object parameter)
        {
            CloseDetailCore();
        }

        private void CloseDetailCore()
        {
            IsDetailOpen = false;
            DetailGame = null;
            ResetGoods();
        }

        private void ResetGoods()
        {
            Goods = null;
            HasGoodsError = false;
            GoodsErrorText = string.Empty;
            IsGoodsLoading = false;
            IsPurchasing = false;
            IsPurchaseSuccess = false;
            IsPurchaseError = false;
            PurchaseStatusText = string.Empty;
        }

        private async Task LoadGoodsAsync(GameStoreItem item)
        {
            if (item == null || item.AppId <= 0)
            {
                HasGoodsError = true;
                GoodsErrorText = "该游戏缺少应用 ID，无法读取商品信息。";
                return;
            }

            HasGoodsError = false;
            GoodsErrorText = string.Empty;
            IsGoodsLoading = true;

            try
            {
                GameStoreSession session = await EnsureSessionAsync().ConfigureAwait(true);
                if (session == null)
                {
                    throw new GameStoreException("登录状态已失效，请重新加载游戏列表。");
                }

                StoreGoods goods = await _gameStore
                    .GetGoodsAsync(session, item.AppId, CancellationToken.None)
                    .ConfigureAwait(true);

                if (!ReferenceEquals(DetailGame, item))
                {
                    // The user opened another game while this request was running.
                    return;
                }

                Goods = goods;
                if (goods.IsOwnedAnywhere)
                {
                    item.HasRegistered = true;
                }
            }
            catch (Exception ex)
            {
                if (ReferenceEquals(DetailGame, item))
                {
                    HasGoodsError = true;
                    GoodsErrorText = ex.Message;
                }
            }
            finally
            {
                if (ReferenceEquals(DetailGame, item))
                {
                    IsGoodsLoading = false;
                }
            }
        }

        private async Task ReloadGoodsAsync()
        {
            GameStoreItem item = DetailGame;
            ResetGoods();
            if (item == null)
            {
                return;
            }

            await LoadGoodsAsync(item).ConfigureAwait(true);
        }

        private async Task<GameStoreSession> EnsureSessionAsync()
        {
            if (_session != null)
            {
                return _session;
            }

            LauncherAccount account = _accountStore.CurrentAccount;
            if (account == null)
            {
                return null;
            }

            try
            {
                _session = await _gameStore
                    .LoginAsync(account.SauthJson, CancellationToken.None)
                    .ConfigureAwait(true);
            }
            catch (GameStoreAuthException)
            {
                await PromptReloginAsync();
                throw;
            }

            return _session;
        }

        private async Task PromptReloginAsync()
        {
            if (_authPromptShown)
            {
                return;
            }

            _authPromptShown = true;

            bool goAccounts = await AppDialog.ConfirmAsync(
                "账号登录已失效",
                "当前账号的登录凭据已失效，请重新登录后再试。",
                "去登录",
                "取消");

            if (goAccounts)
            {
                _navigation.Navigate(Routes.Accounts);
            }
        }

        // ----------------- Purchase ----------------- //

        private async Task PurchaseAsync()
        {
            if (_goods == null || !_goods.CanFreeGain || _isPurchasing)
            {
                return;
            }

            IsPurchasing = true;
            IsPurchaseSuccess = false;
            IsPurchaseError = false;
            PurchaseStatusText = "正在领取...";

            try
            {
                GameStoreSession session = await EnsureSessionAsync().ConfigureAwait(true);
                if (session == null)
                {
                    throw new GameStoreException("登录状态已失效，请重新登录账号后再试。");
                }

                FreeGainResult result = await _gameStore
                    .FreeGainAsync(session, _goods.AppContentGoodsId, CancellationToken.None)
                    .ConfigureAwait(true);

                _goods.IsOwned = true;
                if (DetailGame != null)
                {
                    DetailGame.HasRegistered = true;
                }

                IsPurchaseSuccess = true;
                PurchaseStatusText = result.IsNewGain
                    ? "领取成功，游戏已加入游戏库。"
                    : "该游戏已经在你的游戏库中。";
                RaiseGoodsProperties();
            }
            catch (Exception ex)
            {
                IsPurchaseError = true;
                PurchaseStatusText = "领取失败：" + ex.Message;
            }
            finally
            {
                IsPurchasing = false;
            }
        }

        private void RaiseGoodsProperties()
        {
            OnPropertyChanged(nameof(HasGoods));
            OnPropertyChanged(nameof(IsGoodsReady));
            OnPropertyChanged(nameof(CanFreeGain));
            OnPropertyChanged(nameof(IsOwned));
            OnPropertyChanged(nameof(NeedsPaidPurchase));
            OnPropertyChanged(nameof(GoodsPriceText));
            OnPropertyChanged(nameof(GoodsIdText));
            OnPropertyChanged(nameof(GoodsDeveloperText));
            OnPropertyChanged(nameof(GoodsPublisherText));
            OnPropertyChanged(nameof(GoodsGenresText));
            OnPropertyChanged(nameof(GoodsPlatformsText));
            OnPropertyChanged(nameof(GoodsIntroduction));
        }

        private Task DownloadGameAsync()
        {
            GameStoreItem game = DetailGame;
            if (game == null)
            {
                return Task.CompletedTask;
            }

            var ignored = _downloadManager.StartAsync(game.AppId, game.DisplayTitle, game.GoodsUniqueName);
            _navigation.Navigate(Routes.Downloads);
            CloseDetailCore();
            return Task.CompletedTask;
        }

        private void OpenLink(object parameter)
        {
            var item = parameter as string;
            if (string.IsNullOrWhiteSpace(item))
            {
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(item.Trim()) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                HasError = true;
                ErrorText = "无法打开链接：" + ex.Message;
            }
        }

        // ----------------- Account changes ----------------- //

        private void OnAccountsChanged(object sender, EventArgs e)
        {
            _isLoaded = false;
            _session = null;
            _authPromptShown = false;
            OnPropertyChanged(nameof(HasAccount));
            OnPropertyChanged(nameof(ShowLoginPrompt));

            if (DetailGame != null)
            {
                CloseDetailCore();
            }
        }

        private void RaiseStateProperties()
        {
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(ShowLoginPrompt));
        }
    }
}
