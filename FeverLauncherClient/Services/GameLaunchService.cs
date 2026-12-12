using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FeverLauncherClient.Models;

namespace FeverLauncherClient.Services
{
    /// <summary>
    /// Runs the whole launch pipeline of one game:
    /// version check -> file integrity check -> startup parameters -> start the
    /// game. The login ticket is not part of the pipeline anymore: the game asks
    /// <see cref="TicketBroker"/> for it whenever it reaches the login screen,
    /// which happens for launcher launches and for games started on their own.
    /// </summary>
    public sealed class GameLaunchService
    {
        public const string StageVersion = "版本更新检查";
        public const string StageIntegrity = "文件完整性校验";
        public const string StageStartup = "获取启动参数";
        public const string StageStart = "启动游戏";

        private readonly GameDownloadService _downloads = GameDownloadService.Instance;
        private readonly GameStoreService _store = GameStoreService.Instance;
        private readonly InstallRegistry _installs = InstallRegistry.Instance;
        private readonly SettingsStore _settings = SettingsStore.Instance;

        private static readonly Lazy<GameLaunchService> LazyInstance =
            new Lazy<GameLaunchService>(() => new GameLaunchService());

        public static GameLaunchService Instance
        {
            get { return LazyInstance.Value; }
        }

        public async Task<LaunchResult> LaunchAsync(
            int appId,
            string title,
            IProgress<LaunchStageUpdate> progress,
            CancellationToken cancellationToken)
        {
            LauncherAccount account = AccountStore.Instance.CurrentAccount;
            if (account == null)
            {
                throw new GameLaunchException("请先登录账号后再启动游戏。");
            }

            if (string.IsNullOrWhiteSpace(account.SauthJson))
            {
                throw new GameLaunchException("当前账号缺少登录凭据，请重新登录该账号。");
            }

            InstalledGame install = _installs.Get(appId);
            if (install == null)
            {
                throw new GameLaunchException("没有找到该游戏的安装记录，请先下载游戏。");
            }

            string folder = _installs.GetInstallPath(install);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                throw new GameLaunchException(
                    "游戏安装目录不存在：" + (string.IsNullOrEmpty(folder) ? "(未知)" : folder));
            }

            // 1. Version check. Installer games update themselves, so only a
            //    chunked build is blocked when the server reports an update.
            Report(progress, StageVersion, LaunchStageStatus.Current, "正在检查游戏版本...");

            GameBuildInfo build;
            try
            {
                build = await _downloads
                    .GetBuildInfoAsync(appId, install.Version, cancellationToken)
                    .ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Report(progress, StageVersion, LaunchStageStatus.Failed, ex.Message);
                throw new GameLaunchException("版本更新检查失败：" + ex.Message, ex);
            }

            string versionText = string.IsNullOrEmpty(build.VersionCode)
                ? "未知版本"
                : build.VersionCode;

            // The server sends informational update actions even for a current
            // build, so the update decision is based on the version itself.
            // Only the chunked (v3_) scheme is compared: an imported game may
            // store a different version format, and treating that as an update
            // would re-download the whole installation on every launch.
            bool skipIntegrity = _settings.SkipIntegrityCheck;
            bool versionDiffers = IsChunkedVersion(install.Version)
                                  && IsChunkedVersion(build.VersionCode)
                                  && !string.Equals(
                                      install.Version,
                                      build.VersionCode,
                                      StringComparison.OrdinalIgnoreCase);
            bool hasUpdate = versionDiffers || build.HasUpdate;

            // A chunked build is updated by downloading the files whose MD5
            // changed, which is the same work as the integrity check. When the
            // user disabled that check the whole stage is skipped, so launching
            // never touches the game files.
            bool needsUpdate = hasUpdate && install.DownloadMode != 1 && !skipIntegrity;

            cancellationToken.ThrowIfCancellationRequested();

            if (needsUpdate)
            {
                var details = new List<string>
                {
                    "已安装版本：" + (string.IsNullOrEmpty(install.Version) ? "未知" : install.Version),
                    "最新版本：" + versionText
                };
                details.AddRange(build.UpdateActions);

                Report(
                    progress,
                    StageVersion,
                    LaunchStageStatus.Current,
                    "发现新版本（" + versionText + "），将在下一步自动更新",
                    0,
                    details);
            }
            else if (hasUpdate && skipIntegrity && install.DownloadMode != 1)
            {
                Report(
                    progress,
                    StageVersion,
                    LaunchStageStatus.Completed,
                    "发现新版本（" + versionText + "），已在设置中跳过文件校验，本次不自动更新");
            }
            else
            {
                Report(
                    progress,
                    StageVersion,
                    LaunchStageStatus.Completed,
                    hasUpdate
                        ? "安装器游戏，将在启动后自行更新"
                        : "已是最新版本（" + versionText + "）");
            }

            // 2. Integrity check, automatic repair of damaged files and automatic
            //    update of outdated chunked builds. The whole stage is skipped
            //    when the user disabled the check in the settings.
            Report(
                progress,
                StageIntegrity,
                LaunchStageStatus.Current,
                skipIntegrity
                    ? "已在设置中跳过校验"
                    : needsUpdate ? "正在自动更新游戏文件..." : "正在校验游戏文件...");

            if (skipIntegrity)
            {
                Report(
                    progress,
                    StageIntegrity,
                    LaunchStageStatus.Completed,
                    hasUpdate && install.DownloadMode != 1
                        ? "已跳过文件完整性校验（未自动更新）"
                        : "已跳过文件完整性校验");
            }
            else if (install.DownloadMode == 1)
            {
                Report(progress, StageIntegrity, LaunchStageStatus.Completed, "安装器游戏，安装目录已确认");
            }
            else if (!IsChunkedVersion(build.VersionCode))
            {
                // Classic (v1) packages have no per-file manifest; an imported
                // official installation of such a game still launches normally.
                Report(progress, StageIntegrity, LaunchStageStatus.Completed, "该游戏没有逐文件清单，跳过完整性校验");
            }
            else
            {
                try
                {
                    GameManifest manifest = await _downloads
                        .GetManifestAsync(build, null, cancellationToken)
                        .ConfigureAwait(true);

                    var verifyProgress = new Progress<int>(
                        percent => Report(
                            progress,
                            StageIntegrity,
                            LaunchStageStatus.Current,
                            (needsUpdate ? "正在检查更新文件... " : "正在校验游戏文件... ") + percent + "%",
                            percent));

                    IntegrityVerificationResult verify = await _downloads
                        .VerifyFilesAsync(manifest, folder, verifyProgress, cancellationToken)
                        .ConfigureAwait(true);

                    if (!verify.IsHealthy)
                    {
                        Report(
                            progress,
                            StageIntegrity,
                            LaunchStageStatus.Current,
                            "发现 " + verify.ProblemFiles + " 个文件缺失或损坏，正在自动修复...",
                            0,
                            verify.Problems.Take(50).ToList());

                        await RepairFilesAsync(
                                manifest,
                                folder,
                                verify.ProblemNames,
                                progress,
                                cancellationToken)
                            .ConfigureAwait(true);
                    }

                    if (needsUpdate)
                    {
                        install.Version = build.VersionCode;
                        _installs.Set(install);

                        Report(progress, StageVersion, LaunchStageStatus.Completed, "已更新到 " + versionText);
                        Report(progress, StageIntegrity, LaunchStageStatus.Completed, "已自动更新到 " + versionText);
                    }
                    else if (!verify.IsHealthy)
                    {
                        Report(progress, StageIntegrity, LaunchStageStatus.Completed, "已自动修复缺失或损坏的文件");
                    }
                    else
                    {
                        Report(progress, StageIntegrity, LaunchStageStatus.Completed, "已校验 " + verify.TotalFiles + " 个文件");
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (GameLaunchException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Report(progress, StageIntegrity, LaunchStageStatus.Failed, ex.Message);
                    throw new GameLaunchException("文件完整性校验失败：" + ex.Message, ex);
                }
            }

            // Cancellation must stop the pipeline before the next stage starts:
            // otherwise a cancel requested while one stage was finishing would
            // still start the game process afterwards.
            cancellationToken.ThrowIfCancellationRequested();

            // 3. Startup parameters (executable relative to the install folder).
            Report(progress, StageStartup, LaunchStageStatus.Current, "正在获取启动参数...");

            GameStartupInfo startup;
            string executable;
            try
            {
                GameStoreSession session = await _store
                    .LoginAsync(account.SauthJson, cancellationToken)
                    .ConfigureAwait(true);

                startup = await _store
                    .GetStartupAsync(session, appId, cancellationToken)
                    .ConfigureAwait(true);

                if (string.IsNullOrEmpty(startup.StartupParams))
                {
                    startup.StartupParams = install.StartupParams;
                }

                executable = ResolveExecutable(install, folder, build, startup);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (GameStoreAuthException ex)
            {
                Report(progress, StageStartup, LaunchStageStatus.Failed, "账号登录凭据已失效，请重新登录。");
                throw new GameLaunchException("账号登录凭据已失效，请重新登录账号后再启动游戏。", ex);
            }
            catch (Exception ex)
            {
                // Offline / imported games still launch with the locally recorded
                // executable and parameters.
                startup = new GameStartupInfo
                {
                    AppId = appId,
                    StartupPath = install.StartupPath,
                    StartupParams = install.StartupParams
                };
                executable = ResolveExecutable(install, folder, build, startup);

                if (string.IsNullOrEmpty(executable))
                {
                    Report(progress, StageStartup, LaunchStageStatus.Failed, ex.Message);
                    throw new GameLaunchException("获取启动参数失败：" + ex.Message, ex);
                }

                Report(progress, StageStartup, LaunchStageStatus.Current, "在线获取失败，使用本地启动配置");
            }

            if (string.IsNullOrEmpty(executable) || !File.Exists(executable))
            {
                string message = "没有找到游戏的启动程序，请检查安装目录：" + folder;
                Report(progress, StageStartup, LaunchStageStatus.Failed, message);
                throw new GameLaunchException(message);
            }

            Report(
                progress,
                StageStartup,
                LaunchStageStatus.Completed,
                "启动程序：" + Path.GetFileName(executable)
                + (string.IsNullOrEmpty(startup.StartupParams)
                    ? string.Empty
                    : " " + startup.StartupParams));

            // The game is already up: nothing to launch.
            Process running = FindRunningProcess(executable);
            if (running != null)
            {
                Report(
                    progress,
                    StageStart,
                    LaunchStageStatus.Completed,
                    "游戏已在运行（PID " + running.Id + "）");

                return new LaunchResult
                {
                    Succeeded = true,
                    ProcessId = running.Id,
                    Message = "游戏已经在运行。",
                    Session = WaitForExit(running)
                };
            }

            // 4. Start the game. The login channel is opened for the whole
            //    launcher process, so the game finds it whether it was started
            //    here or on its own. A cancel requested up to this point must
            //    not start the game.
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                TicketBroker.Instance.EnsureStarted();
            }
            catch (Exception ex)
            {
                Report(progress, StageStart, LaunchStageStatus.Failed, ex.Message);
                throw;
            }

            // The ticket created for this game should use its bill_pid.
            TicketBroker.Instance.NoteBillPid(startup.GameId);

            Report(progress, StageStart, LaunchStageStatus.Current, "正在启动游戏...");
            Process process = StartOrAttach(executable, startup.StartupParams, folder, cancellationToken);
            TicketBroker.Instance.NoteLaunchedProcess(process.Id);

            Report(
                progress,
                StageStart,
                LaunchStageStatus.Completed,
                "游戏已启动（PID " + process.Id + "）");

            return new LaunchResult
            {
                Succeeded = true,
                ProcessId = process.Id,
                Message = "游戏已启动，登录票据将在游戏请求时自动传递。",
                Session = WaitForExit(process)
            };
        }

        // ----------------- Helpers ----------------- //

        /// <summary>True for the v3_ version scheme used by chunked builds.</summary>
        private static bool IsChunkedVersion(string version)
        {
            return !string.IsNullOrEmpty(version)
                   && version.StartsWith("v3_", StringComparison.OrdinalIgnoreCase);
        }

        private static void Report(
            IProgress<LaunchStageUpdate> reporter,
            string stageName,
            LaunchStageStatus status,
            string detail,
            double progress = -1,
            List<string> details = null)
        {
            if (reporter == null)
            {
                return;
            }

            reporter.Report(new LaunchStageUpdate
            {
                StageName = stageName,
                Status = status,
                Detail = detail ?? string.Empty,
                Progress = progress,
                Details = details
            });
        }

        /// <summary>Updates one detail line (per-file repair progress) in place.</summary>
        private static void ReportDetail(IProgress<LaunchStageUpdate> reporter, string key, string line)
        {
            if (reporter == null)
            {
                return;
            }

            reporter.Report(new LaunchStageUpdate
            {
                StageName = StageIntegrity,
                Status = LaunchStageStatus.Current,
                Detail = "正在修复游戏文件...",
                Progress = -1,
                DetailKey = key,
                DetailLine = line
            });
        }

        /// <summary>
        /// Downloads the files that failed the integrity check (intact files are
        /// skipped by the downloader) and shows the progress in the launch dialog.
        /// </summary>
        private async Task RepairFilesAsync(
            GameManifest manifest,
            string folder,
            IReadOnlyCollection<string> fileNames,
            IProgress<LaunchStageUpdate> progress,
            CancellationToken cancellationToken)
        {
            var options = new DownloadOptions
            {
                MaxParallelFiles = SettingsStore.Instance.MaxParallelFiles,
                FileThreads = SettingsStore.Instance.FileThreads,
                RetryCount = SettingsStore.Instance.DownloadRetryCount,
                RetryBackoffMs = SettingsStore.Instance.DownloadRetryBackoffMs,
                MaxConnections = SettingsStore.Instance.MaxConnections
            };

            var downloadProgress = new Progress<DownloadProgressReport>(report =>
            {
                if (report == null)
                {
                    return;
                }

                double percent = report.TotalBytes <= 0
                    ? 0
                    : Math.Max(0, Math.Min(100, report.DownloadedBytes * 100.0 / report.TotalBytes));

                string detail = string.IsNullOrEmpty(report.CurrentFile)
                    ? "正在修复游戏文件..."
                    : "正在修复：" + report.CurrentFile;

                Report(progress, StageIntegrity, LaunchStageStatus.Current, detail, percent);
            });

            DownloadResult result = await _downloads
                .DownloadFilesAsync(
                    manifest,
                    folder,
                    fileNames,
                    options,
                    downloadProgress,
                    update =>
                    {
                        if (update == null || string.IsNullOrEmpty(update.Name))
                        {
                            return;
                        }

                        double percent = update.Size > 0
                            ? Math.Max(0, Math.Min(100, update.DownloadedBytes * 100.0 / update.Size))
                            : update.Progress;

                        string line = (string.IsNullOrEmpty(update.Status) ? "下载中" : update.Status)
                                      + "  " + update.Name + "  " + ((int)percent) + "%";

                        ReportDetail(progress, update.Name, line);
                    },
                    cancellationToken)
                .ConfigureAwait(true);

            if (result.FailedFiles > 0)
            {
                throw new GameLaunchException(
                    "自动修复没有完成：" + result.FailedFiles + " 个文件下载失败"
                    + (string.IsNullOrEmpty(result.LastError) ? "。" : "（" + result.LastError + "）"));
            }
        }

        /// <summary>
        /// Completes when the game process exits. The headless runner and the
        /// close-after-launch path use it to keep serving login ticket requests
        /// (and keep the launcher process alive) while the game is starting.
        /// </summary>
        private static Task WaitForExit(Process process)
        {
            if (process == null)
            {
                return Task.CompletedTask;
            }

            return Task.Run(() =>
            {
                try
                {
                    process.WaitForExit();
                }
                catch (Exception)
                {
                    // The process handle may already be gone; the wait ends.
                }
            });
        }

        private static Process StartOrAttach(
            string executable,
            string arguments,
            string workingDirectory,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Process existing = FindRunningProcess(executable);
            if (existing != null)
            {
                return existing;
            }

            var startInfo = new ProcessStartInfo(executable)
            {
                Arguments = arguments ?? string.Empty,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false
            };

            // Last checkpoint: cancellation between resolving the executable and
            // this call must not launch anything.
            cancellationToken.ThrowIfCancellationRequested();

            Process process = Process.Start(startInfo);
            if (process == null)
            {
                throw new GameLaunchException("无法启动游戏进程。");
            }

            return process;
        }

        private static Process FindRunningProcess(string executable)
        {
            string processName = Path.GetFileNameWithoutExtension(executable);
            try
            {
                return Process.GetProcessesByName(processName).FirstOrDefault();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string ResolveExecutable(
            InstalledGame install,
            string folder,
            GameBuildInfo build,
            GameStartupInfo startup)
        {
            // The startup API returns a path relative to the install directory.
            string candidate = CombineRelative(folder, startup.StartupPath);
            if (candidate != null && File.Exists(candidate))
            {
                return candidate;
            }

            // The build reports the process name the game usually runs as.
            foreach (string name in SplitProcessNames(build.RunningProcessName))
            {
                candidate = CombineRelative(folder, name);
                if (candidate != null && File.Exists(candidate))
                {
                    return candidate;
                }
            }

            // The install registry may point directly at the launcher executable.
            candidate = CombineRelative(folder, install.StartupPath);
            if (candidate != null && File.Exists(candidate))
            {
                return candidate;
            }

            // Store launchers ship a small set of well known entry points.
            foreach (string name in new[] { "WPFLauncher.exe", "FeverGamesLauncher.exe", "Launcher.exe" })
            {
                candidate = Path.Combine(folder, name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        private static IEnumerable<string> SplitProcessNames(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                yield break;
            }

            foreach (string part in value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string name = part.Trim().Trim('"');
                if (name.Length > 0)
                {
                    yield return name;
                }
            }
        }

        private static string CombineRelative(string folder, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative))
            {
                return null;
            }

            string normalized = relative.Trim().Trim('"').Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(normalized))
            {
                return normalized;
            }

            return Path.Combine(folder, normalized);
        }

    }
}
