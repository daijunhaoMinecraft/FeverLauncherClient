using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace FeverLauncherClient.Services
{
    /// <summary>
    /// Creates desktop shortcuts that start one game through the launcher.
    /// A shortcut can either run the launcher UI (which launches the game and
    /// closes itself again) or use the headless mode that skips the UI entirely.
    /// </summary>
    public sealed class ShortcutService
    {
        private const string HeadlessSuffix = "（快速启动）";

        private static readonly Lazy<ShortcutService> LazyInstance =
            new Lazy<ShortcutService>(() => new ShortcutService());

        public static ShortcutService Instance
        {
            get { return LazyInstance.Value; }
        }

        /// <summary>Command line stored in the shortcut, also shown as a preview.</summary>
        public static string BuildArguments(int appId, bool headless)
        {
            string arguments = "--launch " + appId.ToString(CultureInfo.InvariantCulture);
            return headless ? arguments + " --headless" : arguments + " --auto-close";
        }

        public static string GetShortcutFileName(string title, bool headless)
        {
            string name = SanitizeFileName(title);
            return name + (headless ? HeadlessSuffix : string.Empty) + ".lnk";
        }

        public static string GetDesktopShortcutPath(string title, bool headless)
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            return Path.Combine(desktop, GetShortcutFileName(title, headless));
        }

        /// <summary>Creates (or overwrites) the desktop shortcut of one game.</summary>
        public string CreateDesktopShortcut(int appId, string title, bool headless)
        {
            if (appId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(appId));
            }

            string launcherPath = GetLauncherPath();
            string shortcutPath = GetDesktopShortcutPath(title, headless);
            string arguments = BuildArguments(appId, headless);
            string workingDirectory = Path.GetDirectoryName(launcherPath) ?? string.Empty;
            string description = headless
                ? "通过 Fever Launcher 快速启动 " + (title ?? ("游戏 " + appId))
                : "通过 Fever Launcher 启动 " + (title ?? ("游戏 " + appId));

            CreateShortcut(
                shortcutPath,
                launcherPath,
                arguments,
                workingDirectory,
                description);

            return shortcutPath;
        }

        // ----------------- Helpers ----------------- //

        private static void CreateShortcut(
            string shortcutPath,
            string targetPath,
            string arguments,
            string workingDirectory,
            string description)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
            {
                throw new InvalidOperationException("当前系统不支持创建快捷方式（WScript.Shell 不可用）。");
            }

            object shell = null;
            object link = null;
            try
            {
                shell = Activator.CreateInstance(shellType);
                if (shell == null)
                {
                    throw new InvalidOperationException("无法初始化系统快捷方式组件。");
                }

                dynamic wsh = shell;
                link = wsh.CreateShortcut(shortcutPath);

                dynamic shortcut = link;
                shortcut.TargetPath = targetPath;
                shortcut.Arguments = arguments;
                shortcut.WorkingDirectory = workingDirectory;
                shortcut.Description = description;
                shortcut.IconLocation = targetPath + ",0";
                shortcut.Save();
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    "创建快捷方式失败：" + ex.GetBaseException().Message,
                    ex);
            }
            finally
            {
                ReleaseComObject(link);
                ReleaseComObject(shell);
            }
        }

        private static void ReleaseComObject(object value)
        {
            if (value == null)
            {
                return;
            }

            try
            {
                if (Marshal.IsComObject(value))
                {
                    Marshal.ReleaseComObject(value);
                }
            }
            catch (Exception)
            {
                // Best effort only.
            }
        }

        private static string GetLauncherPath()
        {
            try
            {
                using (Process process = Process.GetCurrentProcess())
                {
                    string fileName = process.MainModule == null ? null : process.MainModule.FileName;
                    if (!string.IsNullOrEmpty(fileName) && File.Exists(fileName))
                    {
                        return fileName;
                    }
                }
            }
            catch (Exception)
            {
                // Fall through to the entry assembly location.
            }

            string location = Assembly.GetEntryAssembly() == null
                ? null
                : Assembly.GetEntryAssembly().Location;
            if (!string.IsNullOrEmpty(location) && File.Exists(location))
            {
                return location;
            }

            throw new InvalidOperationException("无法确定启动器程序的位置，请从安装目录运行启动器后再创建快捷方式。");
        }

        private static string SanitizeFileName(string title)
        {
            string value = string.IsNullOrWhiteSpace(title) ? "Fever 游戏" : title.Trim();

            var invalid = Path.GetInvalidFileNameChars();
            var builder = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                builder.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            }

            string result = builder.ToString().Trim().TrimEnd('.', ' ');
            if (result.Length == 0)
            {
                result = "Fever 游戏";
            }

            const int maxLength = 80;
            return result.Length <= maxLength ? result : result.Substring(0, maxLength).TrimEnd('.', ' ');
        }
    }
}
