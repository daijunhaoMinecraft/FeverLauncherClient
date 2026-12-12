using System;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using FeverLauncherClient.Services;
using FeverLauncherClient.Views;

namespace FeverLauncherClient
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App
    {
        /// <summary>
        /// Launch request passed by a desktop shortcut; the home page consumes it
        /// once the library is loaded.
        /// </summary>
        public LaunchArguments StartupLaunch { get; private set; }

        /// <summary>Returns the pending shortcut request and clears it.</summary>
        public LaunchArguments TakeStartupLaunch()
        {
            LaunchArguments request = StartupLaunch;
            StartupLaunch = null;
            return request;
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            Log.Initialize();
            RegisterGlobalExceptionHandlers();

            base.OnStartup(e);

            Log.Info("App", "Fever Launcher 启动，版本 " + typeof(App).Assembly.GetName().Version
                + "，参数数量 " + e.Args.Length + "，日志目录 " + Log.LogDirectory);

            // The store and mpay gateways only speak TLS 1.2+, and downloads of
            // cover images are parallel, so raise the connection limit a little.
            ServicePointManager.SecurityProtocol =
                SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.DefaultConnectionLimit = 64;

            LaunchArguments startup = LaunchArguments.Parse(e.Args);

            // The login channel stays open for the whole launcher session, so a
            // game started without the normal launch pipeline can still ask for
            // its ticket; TicketBroker creates it on demand and logs the event.
            try
            {
                TicketBroker.Instance.EnsureStarted();
            }
            catch (Exception ex)
            {
                Log.Warn("Ticket", "自动应答登录票据没有开启", ex);
            }

            // Headless shortcut: no window at all, the process only runs the
            // launch pipeline and serves the login ticket, then exits.
            if (startup.Headless && startup.HasGame)
            {
                Log.Info("App", "以无界面模式启动游戏");
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var ignored = HeadlessLaunchRunner.RunAsync(startup);
                return;
            }

            ThemeService.Apply(AppThemeMode.System);

            if (startup.HasGame)
            {
                Log.Info("App", "收到快捷方式启动请求");
                StartupLaunch = startup;
            }

            var navigation = new NavigationService();
            navigation.Register(Routes.Home, () => new HomePage(navigation));
            navigation.Register(Routes.Accounts, () => new AccountsPage());
            navigation.Register(Routes.Games, () => new GamesPage(navigation));
            navigation.Register(Routes.Downloads, () => new DownloadsPage());
            navigation.Register(Routes.Logs, () => new LogsPage());
            navigation.Register(Routes.Settings, () => new SettingsPage());

            var window = new MainWindow(navigation);
            MainWindow = window;
            window.Show();

            // Bring old install records in line with the registry ("install"
            // value + existing path) so games installed elsewhere are detected.
            var repair = InstallStateRepair.Instance.RunAsync();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            TicketBroker.Instance.Dispose();
            Log.Info("App", "Fever Launcher 退出，退出码 " + e.ApplicationExitCode);
            Log.Shutdown();
            base.OnExit(e);
        }

        private void RegisterGlobalExceptionHandlers()
        {
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        }

        private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Log.Fatal("App", "UI 线程未处理的异常", e.Exception);
        }

        private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Log.Fatal("App", "未处理的异常（IsTerminating=" + e.IsTerminating + "）", e.ExceptionObject as Exception);
            if (e.IsTerminating)
            {
                Log.Shutdown();
            }
        }

        private static void OnUnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            Log.Error("App", "未观察到的任务异常", e.Exception);
        }
    }
}
