using System;
using iNKORE.UI.WPF.Modern;
using Microsoft.Win32;

namespace FeverLauncherClient.Services
{
    public enum AppThemeMode
    {
        System = 0,
        Light = 1,
        Dark = 2
    }

    /// <summary>
    /// Applies the requested application theme. "System" resolves to the
    /// Windows light/dark preference when the choice is made.
    /// </summary>
    public static class ThemeService
    {
        private const string PersonalizeKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        public static AppThemeMode CurrentMode { get; private set; } = AppThemeMode.System;

        public static bool IsDarkTheme { get; private set; }

        public static event EventHandler ThemeApplied;

        public static void Apply(AppThemeMode mode)
        {
            CurrentMode = mode;

            ApplicationTheme theme;
            switch (mode)
            {
                case AppThemeMode.Light:
                    theme = ApplicationTheme.Light;
                    break;
                case AppThemeMode.Dark:
                    theme = ApplicationTheme.Dark;
                    break;
                default:
                    theme = IsSystemThemeLight() ? ApplicationTheme.Light : ApplicationTheme.Dark;
                    break;
            }

            ThemeManager.Current.ApplicationTheme = theme;
            IsDarkTheme = theme == ApplicationTheme.Dark;
            Log.Info("Theme", "应用主题: " + mode + " -> " + theme);

            ThemeApplied?.Invoke(null, EventArgs.Empty);
        }

        private static bool IsSystemThemeLight()
        {
            try
            {
                object value = Registry.GetValue(PersonalizeKey, "AppsUseLightTheme", 1);
                return !(value is int) || (int)value != 0;
            }
            catch
            {
                return true;
            }
        }
    }
}
