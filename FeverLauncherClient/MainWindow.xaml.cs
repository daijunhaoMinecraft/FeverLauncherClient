using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using iNKORE.UI.WPF.Modern.Controls;
using FeverLauncherClient.Common.Interop;
using FeverLauncherClient.Services;

namespace FeverLauncherClient
{
    /// <summary>
    /// Application shell. Owns the NavigationView and keeps its selection in
    /// sync with the navigation service.
    /// </summary>
    public partial class MainWindow
    {
        private readonly INavigationService _navigation;
        private bool _isSyncingSelection;

        public MainWindow(INavigationService navigation)
        {
            _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));

            InitializeComponent();
            DataContext = _navigation;

            _navigation.Navigated += OnNavigated;
            SourceInitialized += OnSourceInitialized;
            Closed += OnClosed;
            ThemeService.ThemeApplied += OnThemeApplied;
            Loaded += OnShellLoaded;
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            ApplyTitleBarTheme();
        }

        private void OnClosed(object sender, EventArgs e)
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            _navigation.Navigated -= OnNavigated;
        }

        private void OnThemeApplied(object sender, EventArgs e)
        {
            ApplyTitleBarTheme();
        }

        private void ApplyTitleBarTheme()
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            DwmApi.SetDarkTitleBar(handle, ThemeService.IsDarkTheme);
        }

        private void OnShellLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnShellLoaded;
            _navigation.Navigate(Routes.Home);
        }

        private void OnNavigated(object sender, NavigatedEventArgs e)
        {
            Log.Debug("Navigation", "切换页面: " + e.Key);

            NavigationViewItem item = FindNavigationItem(e.Key);
            if (item == null || ReferenceEquals(ShellNavigation.SelectedItem, item))
            {
                return;
            }

            _isSyncingSelection = true;
            try
            {
                ShellNavigation.SelectedItem = item;
            }
            finally
            {
                _isSyncingSelection = false;
            }
        }

        private void OnNavigationItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
        {
            if (args.IsSettingsInvoked)
            {
                _navigation.Navigate(Routes.Settings);
                return;
            }

            var item = args.InvokedItemContainer as NavigationViewItem;
            var route = item?.Tag as string;
            if (!string.IsNullOrEmpty(route))
            {
                _navigation.Navigate(route);
            }
        }

        private void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
        {
            if (_isSyncingSelection)
            {
                return;
            }

            if (args.IsSettingsSelected)
            {
                _navigation.Navigate(Routes.Settings);
                return;
            }

            var item = args.SelectedItemContainer as NavigationViewItem;
            var route = item?.Tag as string;
            if (!string.IsNullOrEmpty(route))
            {
                _navigation.Navigate(route);
            }
        }

        private NavigationViewItem FindNavigationItem(string route)
        {
            NavigationViewItem item = FindNavigationItem(ShellNavigation.MenuItems, route);
            return item ?? FindNavigationItem(ShellNavigation.FooterMenuItems, route);
        }

        private static NavigationViewItem FindNavigationItem(System.Collections.IList items, string route)
        {
            foreach (object candidate in items)
            {
                var item = candidate as NavigationViewItem;
                if (item != null && string.Equals(item.Tag as string, route, System.StringComparison.Ordinal))
                {
                    return item;
                }
            }

            return null;
        }
    }
}
