using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FeverLauncherClient.Common;
using FeverLauncherClient.Models;
using FeverLauncherClient.Services;
using FeverLauncherClient.ViewModels;
using iNKORE.UI.WPF.Modern.Controls;

namespace FeverLauncherClient.Views
{
    public partial class HomePage : UserControl
    {
        /// <summary>
        /// How long the launcher keeps serving login ticket requests after it
        /// closed its window following a shortcut launch. The game may ask for
        /// its ticket at any login screen, so the process stays in the background
        /// while the game runs, up to this upper bound.
        /// </summary>
        private static readonly TimeSpan TicketGrace = TimeSpan.FromMinutes(30);

        private readonly HomeViewModel _viewModel;
        private bool _autoCloseAfterLaunch;

        public HomePage(INavigationService navigation)
        {
            InitializeComponent();

            _viewModel = new HomeViewModel(navigation);
            DataContext = _viewModel;

            _viewModel.LaunchRequested += OnLaunchRequested;
            Loaded += OnLoaded;
        }

        public HomeViewModel ViewModel
        {
            get { return _viewModel; }
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                await _viewModel.EnsureLoadedAsync();

                // A desktop shortcut passes --launch <app id>: start that game as
                // soon as the library is available.
                var app = Application.Current as App;
                LaunchArguments request = app == null ? null : app.TakeStartupLaunch();
                if (request != null && request.HasGame)
                {
                    _autoCloseAfterLaunch = request.AutoClose;

                    bool started = await _viewModel.AutoLaunchAsync(request.AppId);
                    if (!started)
                    {
                        _autoCloseAfterLaunch = false;
                    }
                }
            }
            catch (Exception ex)
            {
                // The view model surfaces failures through its own state.
                Log.Error("Home", "首页加载或自动启动失败", ex);
            }
        }

        private void OnLibraryGameClick(object sender, MouseButtonEventArgs e)
        {
            var element = sender as FrameworkElement;
            if (element == null)
            {
                return;
            }

            var game = element.DataContext as LibraryGame;
            if (game == null)
            {
                return;
            }

            _viewModel.SelectGameCommand.Execute(game);
            e.Handled = true;
        }

        private async void OnLaunchRequested(object sender, GameLaunchRequestedEventArgs e)
        {
            string message = null;
            LaunchResult result = null;
            bool autoClose = _autoCloseAfterLaunch;
            bool closeLauncher = false;

            _autoCloseAfterLaunch = false;

            try
            {
                var dialog = new LaunchGameDialog(e.AppId, e.Title);
                Window owner = Window.GetWindow(this);

                if (owner != null)
                {
                    await dialog.ShowAsync(owner);
                }
                else
                {
                    await dialog.ShowAsync();
                }

                result = dialog.ViewModel.Result;

                message = dialog.ViewModel.Succeeded
                    ? "游戏已启动，祝你玩得开心！"
                    : dialog.ViewModel.WasCancelled || dialog.CancelRequested
                        ? "已取消启动。"
                        : "启动未完成。";

                closeLauncher = dialog.ViewModel.Succeeded && autoClose;
                Log.Info("Launch", e.Title + "（app " + e.AppId + "）：" + message);
            }
            catch (Exception ex)
            {
                Log.Error("Launch", "启动游戏失败: " + e.Title, ex);
                message = "启动失败：" + ex.Message;
            }
            finally
            {
                _viewModel.EndLaunch(message);
            }

            if (closeLauncher)
            {
                try
                {
                    await CloseLauncherAfterLaunchAsync(result);
                }
                catch (Exception ex)
                {
                    // Closing is best effort; the window is already gone.
                    Log.Warn("Launch", "启动后关闭启动器失败", ex);
                }
            }
        }

        /// <summary>
        /// Closes the launcher window after a shortcut launch. The process stays
        /// alive without any window (at most <see cref="TicketGrace"/>, or until
        /// the game exits) so the game can still request its login ticket.
        /// </summary>
        private static async Task CloseLauncherAfterLaunchAsync(LaunchResult result)
        {
            Application app = Application.Current;
            if (app == null)
            {
                return;
            }

            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            Window window = app.MainWindow;
            if (window != null)
            {
                window.Close();
            }

            if (result != null && result.Session != null)
            {
                try
                {
                    await Task.WhenAny(result.Session, Task.Delay(TicketGrace)).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    // The bridge shuts down on its own; closing must continue.
                    Log.Warn("Launch", "等待游戏会话结束时出错", ex);
                }
            }

            app.Shutdown(0);
        }

        private void OnMoreOptionsClick(object sender, RoutedEventArgs e)
        {
            var button = sender as FrameworkElement;
            if (button == null || button.ContextMenu == null)
            {
                return;
            }

            UnbindGameMenuItem.Visibility = _viewModel.SelectedGameImported
                ? Visibility.Visible
                : Visibility.Collapsed;

            // A verification reads the whole installation, so a second one must
            // not be started while the first is still running.
            VerifyGameMenuItem.IsEnabled = !_viewModel.IsVerifying;

            // A shortcut only makes sense for games that are actually installed.
            CreateShortcutMenuItem.IsEnabled = _viewModel.SelectedGameInstalled;

            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.IsOpen = true;
        }

        private void OnMenuLaunch(object sender, RoutedEventArgs e)
        {
            _viewModel.LaunchCommand.Execute(null);
        }

        private void OnMenuVerify(object sender, RoutedEventArgs e)
        {
            var ignored = _viewModel.VerifySelectedGameAsync();
        }

        private void OnMenuUninstall(object sender, RoutedEventArgs e)
        {
            var ignored = _viewModel.UninstallSelectedGameAsync();
        }

        private void OnMenuUnbind(object sender, RoutedEventArgs e)
        {
            var ignored = _viewModel.UnbindSelectedGameAsync();
        }

        private void OnMenuOpenFolder(object sender, RoutedEventArgs e)
        {
            _viewModel.OpenSelectedGameFolder();
        }

        private async void OnMenuCreateShortcut(object sender, RoutedEventArgs e)
        {
            LibraryGame game = _viewModel.SelectedGame;
            if (game == null)
            {
                return;
            }

            if (!_viewModel.SelectedGameInstalled)
            {
                await AppDialog.ShowMessageAsync(
                    "创建桌面快捷方式",
                    "请先安装或导入该游戏，然后再创建快捷方式。");
                return;
            }

            try
            {
                var dialog = new CreateShortcutDialog(game.AppId, game.DisplayTitle);
                Window owner = Window.GetWindow(this);

                ContentDialogResult result = owner != null
                    ? await dialog.ShowAsync(owner)
                    : await dialog.ShowAsync();

                if (result != ContentDialogResult.Primary)
                {
                    return;
                }

                bool headless = dialog.ViewModel.UseHeadless;
                string path = ShortcutService.Instance.CreateDesktopShortcut(game.AppId, game.DisplayTitle, headless);

                await AppDialog.ShowMessageAsync(
                    "创建桌面快捷方式",
                    "已创建快捷方式：\n" + path + "\n\n"
                    + (headless
                        ? "双击后会直接在后台启动游戏并完成登录，不显示启动器界面。"
                        : "双击后会打开启动器启动游戏（文件完整性校验等仍按设置执行），启动完成后自动关闭启动器。"));
            }
            catch (Exception ex)
            {
                Log.Error("Shortcut", "创建桌面快捷方式失败: " + game.DisplayTitle, ex);
                await AppDialog.ShowMessageAsync("创建桌面快捷方式", "创建失败：" + ex.Message);
            }
        }
    }
}
