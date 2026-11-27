using System.Net;
using System.Windows;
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
            base.OnStartup(e);

            // The store and mpay gateways only speak TLS 1.2+, and downloads of
            // cover images are parallel, so raise the connection limit a little.
            ServicePointManager.SecurityProtocol =
                SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.DefaultConnectionLimit = 64;

            LaunchArguments startup = LaunchArguments.Parse(e.Args);

            // Headless shortcut: no window at all, the process only runs the
            // launch pipeline and serves the login ticket, then exits.
            if (startup.Headless && startup.HasGame)
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var ignored = HeadlessLaunchRunner.RunAsync(startup);
                return;
            }

            ThemeService.Apply(AppThemeMode.System);

            if (startup.HasGame)
            {
                StartupLaunch = startup;
            }

            var navigation = new NavigationService();
            navigation.Register(Routes.Home, () => new HomePage(navigation));
            navigation.Register(Routes.Accounts, () => new AccountsPage());
            navigation.Register(Routes.Games, () => new GamesPage(navigation));
            navigation.Register(Routes.Downloads, () => new DownloadsPage());
            navigation.Register(Routes.Settings, () => new SettingsPage());

            var window = new MainWindow(navigation);
            MainWindow = window;
            window.Show();

            // Bring old install records in line with the registry ("install"
            // value + existing path) so games installed elsewhere are detected.
            var repair = InstallStateRepair.Instance.RunAsync();
        }
    }
}
