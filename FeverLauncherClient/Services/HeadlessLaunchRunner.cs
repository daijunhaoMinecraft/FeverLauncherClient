using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using FeverLauncherClient.Models;

namespace FeverLauncherClient.Services
{
    /// <summary>
    /// Runs one shortcut launch without any launcher window: version check,
    /// integrity check (unless the setting skips it), startup, login ticket.
    /// Progress and failures are written to
    /// %LOCALAPPDATA%\FeverLauncher\logs\headless-&lt;app id&gt;.log.
    /// </summary>
    public static class HeadlessLaunchRunner
    {
        /// <summary>
        /// How long the hidden process keeps serving login ticket requests after
        /// the game started. The game gets its ticket at launch; the grace window
        /// only covers requests it sends while starting up (the reference ticket
        /// bridge uses the same five minute default). The process exits earlier
        /// when the game closes.
        /// </summary>
        private static readonly TimeSpan TicketGrace = TimeSpan.FromMinutes(5);

        public static async Task RunAsync(LaunchArguments arguments)
        {
            if (arguments == null || !arguments.HasGame)
            {
                Shutdown(2);
                return;
            }

            var log = new HeadlessLog(arguments.AppId);
            string failure = null;
            int exitCode = 0;

            log.Write("开始快速启动（无头模式）");

            try
            {
                InstalledGame install = InstallRegistry.Instance.Get(arguments.AppId);
                string title = install != null && !string.IsNullOrEmpty(install.Name)
                    ? install.Name
                    : "游戏 " + arguments.AppId;

                LaunchResult result = await GameLaunchService.Instance
                    .LaunchAsync(arguments.AppId, title, new LogProgress(log), CancellationToken.None)
                    .ConfigureAwait(true);

                log.Write(
                    "启动成功"
                    + (result == null || result.ProcessId <= 0
                        ? string.Empty
                        : "（PID " + result.ProcessId + "）"));

                // Keep serving ticket requests for a short while so the game can
                // ask again while it starts up, then exit.
                if (result != null && result.Session != null)
                {
                    await Task.WhenAny(result.Session, Task.Delay(TicketGrace)).ConfigureAwait(true);
                }

                log.Write("启动流程结束。");
            }
            catch (Exception ex)
            {
                exitCode = 1;
                failure = ex.Message;
                log.Write("启动失败：" + ex.Message);
            }

            if (failure != null)
            {
                log.Write("显示失败提示。");
                ShowFailure(failure, log.FilePath);
                log.Write("失败提示已关闭。");
            }

            Shutdown(exitCode);
        }

        private static void Shutdown(int exitCode)
        {
            Application app = Application.Current;
            if (app == null)
            {
                Environment.ExitCode = exitCode;
                return;
            }

            app.Dispatcher.BeginInvoke(new Action(() => app.Shutdown(exitCode)));
        }

        private static void ShowFailure(string message, string logPath)
        {
            Application app = Application.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
            {
                // The pipeline may have resumed on a worker thread; the dialog
                // belongs on the dispatcher thread.
                try
                {
                    app.Dispatcher.Invoke(new Action(() => ShowFailure(message, logPath)));
                }
                catch (Exception)
                {
                    // Never fail while reporting a failure.
                }

                return;
            }

            try
            {
                MessageBox.Show(
                    "快速启动没有完成：\n\n" + message
                    + (string.IsNullOrEmpty(logPath) ? string.Empty : "\n\n日志：" + logPath),
                    "Fever Launcher · 快速启动失败",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch (Exception)
            {
                // Headless mode must never crash while reporting an error.
            }
        }

        /// <summary>Writes the pipeline stage updates to the headless log.</summary>
        private sealed class LogProgress : IProgress<LaunchStageUpdate>
        {
            private readonly HeadlessLog _log;

            public LogProgress(HeadlessLog log)
            {
                _log = log;
            }

            public void Report(LaunchStageUpdate value)
            {
                if (value == null)
                {
                    return;
                }

                // Per-file repair updates would flood the log.
                if (!string.IsNullOrEmpty(value.DetailKey))
                {
                    return;
                }

                string line = "[" + (value.StageName ?? string.Empty) + "] " + (value.Detail ?? string.Empty);
                if (value.Progress >= 0)
                {
                    line += " (" + ((int)value.Progress) + "%)";
                }

                _log.Write(line);

                if (value.Details != null)
                {
                    foreach (string detail in value.Details)
                    {
                        _log.Write("    " + detail);
                    }
                }
            }
        }

        private sealed class HeadlessLog
        {
            private readonly object _gate = new object();
            private readonly string _path;

            public HeadlessLog(int appId)
            {
                string folder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "FeverLauncher",
                    "logs");

                try
                {
                    Directory.CreateDirectory(folder);
                }
                catch (Exception)
                {
                    // Writes below simply fail silently.
                }

                _path = Path.Combine(folder, "headless-" + appId + ".log");

                try
                {
                    File.WriteAllText(
                        _path,
                        "=== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                        + " 快速启动 app " + appId + " ===" + Environment.NewLine);
                }
                catch (Exception)
                {
                    // Ignore: the launch continues without logging.
                }
            }

            public string FilePath
            {
                get { return _path; }
            }

            public void Write(string message)
            {
                if (string.IsNullOrEmpty(message))
                {
                    return;
                }

                lock (_gate)
                {
                    try
                    {
                        File.AppendAllText(
                            _path,
                            DateTime.Now.ToString("HH:mm:ss") + " " + message + Environment.NewLine);
                    }
                    catch (Exception)
                    {
                        // Logging must never break the launch.
                    }
                }
            }
        }
    }
}
