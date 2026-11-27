using System;
using System.Runtime.InteropServices;

namespace FeverLauncherClient.Common.Interop
{
    /// <summary>
    /// Thin wrapper over the DWM caption theming APIs so the native title bar
    /// follows the application theme on Windows 10 and 11.
    /// </summary>
    internal static class DwmApi
    {
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static void SetDarkTitleBar(IntPtr handle, bool isDark)
        {
            if (handle == IntPtr.Zero)
            {
                return;
            }

            int value = isDark ? 1 : 0;
            int size = sizeof(int);

            if (DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref value, size) != 0)
            {
                DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkModeBefore20H1, ref value, size);
            }
        }
    }
}
