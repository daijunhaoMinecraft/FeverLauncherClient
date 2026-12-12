using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using FeverLauncherClient.Common;
using FeverLauncherClient.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FeverLauncherClient.Services
{
    /// <summary>
    /// Owns every download job of the launcher. Jobs can run in parallel; each one
    /// resolves the build of an app and picks the matching transfer mode:
    /// v2 chunked manifest, or the v1 direct file list (download_app).
    /// </summary>
    public sealed class DownloadManager : ObservableObject
    {
        private const int MaxVisibleFiles = 99;

        private static readonly Lazy<DownloadManager> LazyInstance =
            new Lazy<DownloadManager>(() => new DownloadManager());

        private readonly GameDownloadService _service;
        private readonly Dispatcher _dispatcher;
        private readonly DispatcherTimer _speedTimer;
        private int _saveCount;
        private int _pendingOpenAppId;
        private readonly Dictionary<DownloadJob, JobContext> _contexts =
            new Dictionary<DownloadJob, JobContext>();

        private DownloadManager()
        {
            _service = GameDownloadService.Instance;
            _dispatcher = Dispatcher.CurrentDispatcher;
            Jobs = new ObservableCollection<DownloadJob>();
            _speedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _speedTimer.Tick += OnSpeedTick;
            LoadJobs();
        }

        public static DownloadManager Instance
        {
            get { return LazyInstance.Value; }
        }

        public ObservableCollection<DownloadJob> Jobs { get; }

        /// <summary>Raised when someone asks the download center to open one job.</summary>
        public event EventHandler<DownloadJob> OpenJobRequested;

        /// <summary>Asks the download center to show the job of one app.</summary>
        public void RequestOpenJob(int appId)
        {
            DownloadJob job = Jobs.FirstOrDefault(candidate => candidate.AppId == appId);
            if (job != null)
            {
                EventHandler<DownloadJob> handler = OpenJobRequested;
                if (handler != null)
                {
                    handler(this, job);
                }

                _pendingOpenAppId = 0;
                return;
            }

            _pendingOpenAppId = appId;
        }

        /// <summary>
        /// Used when the request arrives before the download center page exists:
        /// the page takes the pending job when it is created.
        /// </summary>
        public DownloadJob TakePendingOpenJob()
        {
            if (_pendingOpenAppId <= 0)
            {
                return null;
            }

            int appId = _pendingOpenAppId;
            _pendingOpenAppId = 0;
            return Jobs.FirstOrDefault(candidate => candidate.AppId == appId);
        }

        public bool IsBusy
        {
            get { return Jobs.Any(job => job.IsRunning); }
        }

        // ----------------- Public API ----------------- //

        /// <summary>
        /// Starts a download. Returns immediately; the job keeps running in the
        /// background so several games can be downloaded at the same time.
        /// </summary>
        public Task StartAsync(int appId, string displayName, string appName)
        {
            DownloadJob existing = Jobs.FirstOrDefault(
                candidate => candidate.AppId == appId
                             && (candidate.IsRunning || candidate.IsPaused));

            if (existing != null)
            {
                if (existing.IsPaused)
                {
                    return ResumeAsync(existing);
                }

                return Task.CompletedTask;
            }

            var job = new DownloadJob(appId, displayName, appName);
            Jobs.Add(job);
            SaveJobs();
            StartJob(job);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Repairs only the given files of one app (integrity check failures).
        /// The task in the download center lists just those files.
        /// </summary>
        public Task StartRepairAsync(
            int appId,
            string displayName,
            string appName,
            IReadOnlyList<string> fileNames,
            string targetFolder = null)
        {
            if (fileNames == null || fileNames.Count == 0)
            {
                return Task.CompletedTask;
            }

            DownloadJob existing = Jobs.FirstOrDefault(
                candidate => candidate.AppId == appId
                             && (candidate.IsRunning || candidate.IsPaused));

            if (existing != null)
            {
                return Task.CompletedTask;
            }

            var job = new DownloadJob(appId, displayName, appName);
            job.RepairFileNames.AddRange(fileNames);
            job.RepairTargetFolder = targetFolder;
            job.ModeText = "修复文件";
            job.Status = "准备修复...";
            Jobs.Add(job);
            StartJob(job);
            return Task.CompletedTask;
        }

        public void Pause(DownloadJob job)
        {
            if (job == null)
            {
                return;
            }

            JobContext context;
            if (!_contexts.TryGetValue(job, out context))
            {
                return;
            }

            job.IsPaused = true;
            job.Status = "正在暂停...";
            job.SpeedText = "—";

            try
            {
                context.Source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already finished.
            }

            SaveJobs();
        }

        public Task ResumeAsync(DownloadJob job)
        {
            if (job == null || job.IsRunning)
            {
                return Task.CompletedTask;
            }

            SaveJobs();
            StartJob(job);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Stops a download. The files that were already downloaded are removed
        /// too, unless an installed copy of the game is registered (so an
        /// interrupted update never destroys a working installation).
        /// </summary>
        public void Cancel(DownloadJob job)
        {
            if (job == null)
            {
                return;
            }

            JobContext context;
            if (job.IsRunning && _contexts.TryGetValue(job, out context))
            {
                context.CancelRequested = true;
                job.Status = "正在取消...";

                try
                {
                    context.Source.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Already finished.
                }

                return;
            }

            // Paused or restored job: drop the partial files, then the job.
            job.Status = "正在删除已下载的文件...";

            var ignored = Task.Run(
                async () =>
                {
                    await RemovePartialFilesAsync(job).ConfigureAwait(false);

                    var update = _dispatcher.BeginInvoke(new Action(() =>
                    {
                        _contexts.Remove(job);
                        Jobs.Remove(job);
                        SaveJobs();
                    }));
                });
        }

        /// <summary>
        /// Deletes the files of a job. For installer-type games the registered
        /// uninstaller runs first; deletion only continues when the "install"
        /// registry value is gone (or the path it stores no longer exists).
        /// </summary>
        public void DeleteGame(DownloadJob job)
        {
            if (job == null || job.IsRunning)
            {
                return;
            }

            InstalledGame record = InstallRegistry.Instance.Get(job.AppId);
            job.Status = "正在删除...";
            job.ErrorText = string.Empty;

            Task.Run(
                async () =>
                {
                    try
                    {
                        if (record != null
                            && (!string.IsNullOrEmpty(record.UninstallFile)
                                || !string.IsNullOrEmpty(record.RegistryFolder)))
                        {
                            bool uninstalled = await _service
                                .RunUninstallerAsync(record, CancellationToken.None)
                                .ConfigureAwait(false);

                            if (!uninstalled)
                            {
                                var failed = _dispatcher.BeginInvoke(new Action(() =>
                                {
                                    job.HasError = true;
                                    job.ErrorText = "卸载程序没有完成卸载，游戏文件仍在：" + record.Folder;
                                    job.Status = "卸载失败";
                                }));

                                return;
                            }
                        }

                        DeleteDirectory(job.FolderPath);
                        if (record != null)
                        {
                            DeleteDirectory(record.Folder);
                        }

                        var ignored = _dispatcher.BeginInvoke(new Action(() =>
                        {
                            InstallRegistry.Instance.Remove(job.AppId);
                            _contexts.Remove(job);
                            Jobs.Remove(job);
                            SaveJobs();
                        }));
                    }
                    catch (Exception ex)
                    {
                        Log.Error("DownloadManager", "删除游戏失败: " + job.DisplayName, ex);
                        var ignored = _dispatcher.BeginInvoke(new Action(() =>
                        {
                            job.HasError = true;
                            job.ErrorText = "删除游戏失败：" + ex.Message;
                            job.Status = "删除失败";
                        }));
                    }
                });
        }

        public void OpenFolder(DownloadJob job)
        {
            if (job == null)
            {
                return;
            }

            try
            {
                string folder = string.IsNullOrEmpty(job.FolderPath)
                    ? SettingsStore.Instance.DownloadDirectory
                    : job.FolderPath;

                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                job.HasError = true;
                job.ErrorText = "无法打开目录：" + ex.Message;
                Log.Warn("DownloadManager", "无法打开目录", ex);
            }
        }

        // ----------------- Pipeline ----------------- //

        private void StartJob(DownloadJob job)
        {
            var context = new JobContext
            {
                Job = job,
                Source = new CancellationTokenSource(),
                LastSampleBytes = job.DownloadedBytes
            };

            _contexts[job] = context;
            _speedTimer.Start();

            // Fire and forget: RunAsync reports failures through the job state.
            var ignored = RunAsync(job, context);
        }

        private async Task RunAsync(DownloadJob job, JobContext context)
        {
            CancellationToken token = context.Source.Token;

            job.ResetState();
            job.IsRunning = true;
            job.IsPreparing = true;
            job.Status = "正在获取版本信息...";
            job.ErrorText = string.Empty;
            job.EtaText = "—";

            try
            {
                GameBuildInfo build = await _service
                    .GetBuildInfoAsync(job.AppId, token)
                    .ConfigureAwait(true);

                token.ThrowIfCancellationRequested();
                job.VersionText = build.VersionCode;

                var progress = new Progress<DownloadProgressReport>(report => OnProgress(job, report));
                DownloadOptions options = CreateOptions();

                bool classic = !string.IsNullOrEmpty(build.VersionCode)
                               && !build.VersionCode.StartsWith("v3_", StringComparison.OrdinalIgnoreCase);

                string folder;
                string version;
                DownloadResult result;

                ClassicPackage classicPackage = null;
                ClassicInstallResult installResult = null;

                if (classic)
                {
                    job.ModeText = "直链下载";
                    job.IsPreparing = false;
                    job.Status = "正在获取下载信息...";

                    ClassicPackage package = await _service
                        .GetClassicPackageAsync(job.AppId, progress, token)
                        .ConfigureAwait(true);

                    token.ThrowIfCancellationRequested();

                    folder = Path.Combine(
                        SettingsStore.Instance.DownloadDirectory,
                        SafeFolderName(job.DisplayName) + "_" + job.AppId);
                    version = package.VersionCode;
                    job.VersionText = package.VersionCode;
                    job.FolderPath = folder;
                    job.IsPreparing = false;
                    job.ModeText = package.IsInstaller ? "安装器安装" : "直链下载";
                    BuildFileList(job, context, package.Files.Select(
                        file => new ManifestFile { Name = file.Path, StageSize = file.Size }));
                    job.Status = "正在下载...";
                    SaveJobs();

                    result = await _service
                        .DownloadClassicAsync(
                            package,
                            folder,
                            options,
                            progress,
                            update => OnFileUpdate(job, update),
                            token)
                        .ConfigureAwait(true);

                    classicPackage = package;

                    if (result.FailedFiles == 0
                        && package.IsInstaller
                        && package.InstallScript.InstallProcesses.Count > 0
                        && package.InstallScript.IsRequired)
                    {
                        job.IsPreparing = true;
                        job.Status = "正在安装游戏...";

                        installResult = await _service
                            .RunInstallerAsync(package, folder, folder, progress, token)
                            .ConfigureAwait(true);

                        job.IsPreparing = false;

                        if (installResult != null && !string.IsNullOrEmpty(installResult.InstallDirectory))
                        {
                            folder = installResult.InstallDirectory;
                            job.FolderPath = folder;
                            job.DetailText = "已安装到：" + folder;
                        }

                        job.Status = "下载并安装完成。";
                    }
                }
                else
                {
                    job.ModeText = job.IsRepair ? "修复文件" : "分块下载";
                    job.IsPreparing = false;
                    job.Status = job.IsRepair ? "正在获取修复清单..." : "正在获取游戏清单...";

                    GameManifest manifest = await _service
                        .GetManifestAsync(build, progress, token)
                        .ConfigureAwait(true);

                    token.ThrowIfCancellationRequested();

                    if (!job.IsRepair
                        && (string.IsNullOrWhiteSpace(job.DisplayName)
                            || job.DisplayName.StartsWith("游戏 ", StringComparison.Ordinal)))
                    {
                        job.DisplayName = manifest.DisplayName ?? manifest.FolderName;
                    }

                    folder = !string.IsNullOrEmpty(job.RepairTargetFolder)
                        ? job.RepairTargetFolder
                        : Path.Combine(
                            SettingsStore.Instance.DownloadDirectory,
                            SafeFolderName(manifest.FolderName));
                    version = build.VersionCode;
                    job.FolderPath = folder;

                    if (job.IsRepair)
                    {
                        // Only the missing / corrupted files: the repair task must
                        // not list or re-download the intact ones.
                        var wanted = new HashSet<string>(job.RepairFileNames, StringComparer.Ordinal);
                        List<ManifestFile> selected = manifest.Files
                            .Where(file => wanted.Contains(file.Name))
                            .ToList();

                        BuildFileList(job, context, selected);
                        job.Status = "正在修复文件...";

                        result = await _service
                            .DownloadFilesAsync(
                                manifest,
                                folder,
                                job.RepairFileNames,
                                options,
                                progress,
                                update => OnFileUpdate(job, update),
                                token)
                            .ConfigureAwait(true);
                    }
                    else
                    {
                        BuildFileList(job, context, manifest.Files);
                        job.Status = "正在下载...";
                        SaveJobs();

                        result = await _service
                            .DownloadAsync(
                                manifest,
                                folder,
                                options,
                                progress,
                                update => OnFileUpdate(job, update),
                                token)
                            .ConfigureAwait(true);
                    }
                }

                if (result.FailedFiles == 0)
                {
                    job.IsCompleted = true;
                    job.Progress = 100;
                    job.ProgressText = "100%";
                    job.SpeedText = "—";
                    job.EtaText = "—";
                    job.Status = job.IsRepair
                        ? "修复完成，共 " + result.TotalFiles + " 个文件。"
                        : result.CompletedFiles == 0 && result.SkippedFiles > 0
                            ? "所有文件均已存在并通过校验。"
                            : "下载完成，共 " + result.TotalFiles + " 个文件。";
                    job.DetailText = job.IsRepair
                        ? "已修复到：" + folder
                        : "已保存到：" + folder;
                    job.SizeText = DownloadFileItem.FormatBytes(result.TotalBytes)
                                   + " / " + DownloadFileItem.FormatBytes(result.TotalBytes);

                    if (!job.IsRepair)
                    {
                        var installed = new InstalledGame
                        {
                            AppId = job.AppId,
                            Name = job.DisplayName,
                            AppName = job.AppName,
                            Folder = folder,
                            Version = version,
                            StartupPath = installResult != null
                                ? installResult.StartupPath
                                : classicPackage != null ? classicPackage.StartupPath : null,
                            WorkingDirectory = installResult != null
                                ? installResult.WorkingDirectory
                                : classicPackage != null ? classicPackage.WorkingDirectory : null,
                            DownloadMode = classicPackage != null ? classicPackage.DownloadMode : 0,
                            RegistryFolder = installResult != null ? installResult.RegistryFolder : null,
                            InstallValueName = installResult != null ? installResult.InstallValueName : null
                        };

                        if (classicPackage != null && classicPackage.InstallScript.UninstallProcesses.Count > 0)
                        {
                            // Use the uninstall step whose name mentions "uninstall".
                            ClassicProcess uninstall = classicPackage.InstallScript.UninstallProcesses.FirstOrDefault(
                                step => !string.IsNullOrEmpty(step.Name)
                                        && step.Name.IndexOf("uninstall", StringComparison.OrdinalIgnoreCase) >= 0);

                            if (uninstall == null)
                            {
                                uninstall = classicPackage.InstallScript.UninstallProcesses[0];
                            }

                            installed.UninstallFile = uninstall.File;
                            installed.UninstallCommand = uninstall.Command;
                        }

                        InstallRegistry.Instance.Set(installed);
                    }

                    if (context.View != null)
                    {
                        ShowCompletedFiles(job, context.View);

                        // The lookup table and pending queue are only needed while
                        // files are downloading; the item list itself is kept by
                        // the job for the detail view.
                        context.View = null;
                    }
                }
                else
                {
                    job.HasError = true;
                    job.ErrorText = "有 " + result.FailedFiles + " 个文件下载失败"
                                    + (string.IsNullOrEmpty(result.LastError)
                                        ? "。"
                                        : "：" + result.LastError);
                    job.Status = "下载未完成，可点击重试（已完成的区块会跳过）。";
                    job.DetailText = "成功 " + result.CompletedFiles + " 个，跳过 "
                                     + result.SkippedFiles + " 个，失败 " + result.FailedFiles + " 个。";
                }
            }
            catch (OperationCanceledException)
            {
                if (context.CancelRequested)
                {
                    job.Status = "正在删除已下载的文件...";
                    await RemovePartialFilesAsync(job).ConfigureAwait(true);
                    job.Status = "已取消。";
                    _contexts.Remove(job);
                    Jobs.Remove(job);
                    SaveJobs();
                }
                else if (job.IsPaused)
                {
                    job.Status = "已暂停，进度已保存。";
                    job.DetailText = "点击“继续下载”将从已完成的区块继续。";
                    SaveJobs();
                }
                else
                {
                    job.Status = "下载已停止。";
                    job.DetailText = "进度已保存，可重新开始继续下载。";
                    SaveJobs();
                }
            }
            catch (Exception ex)
            {
                job.HasError = true;
                job.ErrorText = ex.Message;
                job.Status = "下载失败。";
                Log.Error("DownloadManager", "下载失败: " + job.DisplayName, ex);
                job.DetailText = "请检查网络后点击重试，已完成的区块会被跳过。";
            }
            finally
            {
                job.IsRunning = false;
                job.IsPreparing = false;
                job.SpeedText = "—";

                JobContext current;
                if (_contexts.TryGetValue(job, out current) && ReferenceEquals(current, context))
                {
                    _contexts.Remove(job);
                }

                try
                {
                    context.Source.Dispose();
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed.
                }

                if (!Jobs.Any(item => item.IsRunning))
                {
                    _speedTimer.Stop();
                }

                SaveJobs();
            }
        }

        private static DownloadOptions CreateOptions()
        {
            return new DownloadOptions
            {
                MaxParallelFiles = SettingsStore.Instance.MaxParallelFiles,
                FileThreads = SettingsStore.Instance.FileThreads,
                RetryCount = SettingsStore.Instance.DownloadRetryCount,
                RetryBackoffMs = SettingsStore.Instance.DownloadRetryBackoffMs,
                MaxConnections = SettingsStore.Instance.MaxConnections
            };
        }

        // ----------------- Progress ----------------- //

        private void OnProgress(DownloadJob job, DownloadProgressReport report)
        {
            if (report == null)
            {
                return;
            }

            if (report.TotalBytes > 0)
            {
                job.TotalBytes = report.TotalBytes;
            }

            if (report.DownloadedBytes > 0)
            {
                job.DownloadedBytes = report.DownloadedBytes;
            }

            if (job.TotalBytes > 0)
            {
                job.Progress = Math.Max(0, Math.Min(100, job.DownloadedBytes * 100.0 / job.TotalBytes));
                job.ProgressText = job.Progress.ToString("0.0") + "%";
                job.SizeText = DownloadFileItem.FormatBytes(job.DownloadedBytes)
                               + " / " + DownloadFileItem.FormatBytes(job.TotalBytes);
            }

            if (!string.IsNullOrEmpty(report.CurrentFile))
            {
                job.DetailText = Shorten(report.CurrentFile);
            }
        }

        private void OnFileUpdate(DownloadJob job, DownloadFileUpdate update)
        {
            if (update == null || string.IsNullOrEmpty(update.Name))
            {
                return;
            }

            if (_dispatcher.CheckAccess())
            {
                ApplyFileUpdate(job, update);
                return;
            }

            _dispatcher.BeginInvoke(new Action(() => ApplyFileUpdate(job, update)));
        }

        private void ApplyFileUpdate(DownloadJob job, DownloadFileUpdate update)
        {
            JobContext context;
            if (!_contexts.TryGetValue(job, out context) || context.View == null)
            {
                return;
            }

            DownloadFileItem item;
            if (!context.View.Lookup.TryGetValue(update.Name, out item))
            {
                return;
            }

            item.Apply(update);

            // Finished files leave the list so the next queued file can show up.
            if (item.IsFinished && !string.Equals(update.Status, "失败", StringComparison.Ordinal))
            {
                job.Files.Remove(item);
                FillVisible(job, context.View);
            }
        }

        private void OnSpeedTick(object sender, EventArgs e)
        {
            bool anyRunning = false;

            foreach (KeyValuePair<DownloadJob, JobContext> pair in _contexts.ToList())
            {
                DownloadJob job = pair.Key;
                JobContext context = pair.Value;
                if (!job.IsRunning)
                {
                    continue;
                }

                anyRunning = true;
                long delta = job.DownloadedBytes - context.LastSampleBytes;
                context.LastSampleBytes = job.DownloadedBytes;

                if (delta <= 0)
                {
                    job.SpeedText = "0 B/s";
                    continue;
                }

                job.SpeedText = DownloadFileItem.FormatBytes(delta) + "/s";

                long remaining = job.TotalBytes - job.DownloadedBytes;
                if (remaining <= 0)
                {
                    job.EtaText = "即将完成";
                }
                else
                {
                    job.EtaText = FormatDuration(remaining / delta);
                }
            }

            if (anyRunning)
            {
                _saveCount++;
                if (_saveCount >= 10)
                {
                    _saveCount = 0;
                    SaveJobs();
                }
            }
            else
            {
                _speedTimer.Stop();
            }
        }

        private static string FormatDuration(long seconds)
        {
            if (seconds <= 0)
            {
                return "即将完成";
            }

            long hours = seconds / 3600;
            long minutes = (seconds % 3600) / 60;
            long remainingSeconds = seconds % 60;

            if (hours > 0)
            {
                return "剩余 " + hours + " 小时 " + minutes + " 分";
            }

            if (minutes > 0)
            {
                return "剩余 " + minutes + " 分 " + remainingSeconds + " 秒";
            }

            return "剩余 " + remainingSeconds + " 秒";
        }

        // ----------------- File list ----------------- //

        private void BuildFileList(DownloadJob job, JobContext context, IEnumerable<ManifestFile> files)
        {
            var view = new FileListView();
            context.View = view;

            job.Files.Clear();
            foreach (ManifestFile file in files)
            {
                var item = new DownloadFileItem(file.Name, file.StageSize);
                view.All.Add(item);
                view.Lookup[file.Name] = item;
                view.Pending.Enqueue(item);
            }

            FillVisible(job, view);
            job.FileCountText = "显示前 " + Math.Min(MaxVisibleFiles, view.All.Count)
                                + " 个 · 共 " + view.All.Count + " 个文件";
        }

        private static void FillVisible(DownloadJob job, FileListView view)
        {
            while (job.Files.Count < MaxVisibleFiles && view.Pending.Count > 0)
            {
                job.Files.Add(view.Pending.Dequeue());
            }
        }

        /// <summary>
        /// Puts the finished files back into the list so the detail view can show
        /// the complete file list of a finished download. Only the first few files
        /// are shown by default; the detail view can reveal the rest on demand.
        /// </summary>
        private static void ShowCompletedFiles(DownloadJob job, FileListView view)
        {
            const int initialVisible = 16;

            job.AllFiles = view.All;
            job.Files.Clear();

            int shown = 0;
            foreach (DownloadFileItem item in view.All)
            {
                if (shown >= initialVisible)
                {
                    break;
                }

                job.Files.Add(item);
                shown++;
            }

            job.FileCountText = view.All.Count > shown
                ? "显示 " + shown + " / 共 " + view.All.Count + " 个文件"
                : "共 " + view.All.Count + " 个文件";

            job.NotifyFileListChanged();
        }

        private sealed class JobContext
        {
            public DownloadJob Job { get; set; }

            public CancellationTokenSource Source { get; set; }

            public long LastSampleBytes { get; set; }

            public bool CancelRequested { get; set; }

            public FileListView View { get; set; }
        }

        private sealed class FileListView
        {
            public FileListView()
            {
                All = new List<DownloadFileItem>();
                Pending = new Queue<DownloadFileItem>();
                Lookup = new Dictionary<string, DownloadFileItem>(StringComparer.Ordinal);
            }

            public List<DownloadFileItem> All { get; private set; }

            public Queue<DownloadFileItem> Pending { get; private set; }

            public Dictionary<string, DownloadFileItem> Lookup { get; private set; }
        }

        // ----------------- Job persistence ----------------- //

        private static string JobsPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "FeverLauncher",
                    "downloads.json");
            }
        }

        /// <summary>Restores every task (running, paused and finished history).</summary>
        private void LoadJobs()
        {
            try
            {
                if (!File.Exists(JobsPath))
                {
                    return;
                }

                JObject json = JObject.Parse(File.ReadAllText(JobsPath));
                var jobs = json["jobs"] as JArray;
                if (jobs == null)
                {
                    return;
                }

                foreach (JToken token in jobs)
                {
                    var entry = token as JObject;
                    if (entry == null)
                    {
                        continue;
                    }

                    int appId = entry["app_id"] == null ? 0 : entry["app_id"].Value<int>();
                    if (appId <= 0)
                    {
                        continue;
                    }

                    var job = new DownloadJob(
                        appId,
                        entry["display_name"]?.ToString(),
                        entry["app_name"]?.ToString());

                    job.FolderPath = entry["folder"]?.ToString() ?? string.Empty;
                    job.VersionText = entry["version"]?.ToString() ?? string.Empty;

                    string mode = entry["mode"]?.ToString();
                    if (!string.IsNullOrEmpty(mode))
                    {
                        job.ModeText = mode;
                    }

                    long total;
                    long.TryParse(entry["total_bytes"]?.ToString(), out total);
                    long downloaded;
                    long.TryParse(entry["downloaded_bytes"]?.ToString(), out downloaded);
                    job.TotalBytes = total;
                    job.DownloadedBytes = downloaded;

                    string status = entry["status"]?.ToString();
                    string detail = entry["detail_text"]?.ToString();
                    bool completed = entry["is_completed"] != null && entry["is_completed"].Value<bool>();

                    if (completed)
                    {
                        job.IsCompleted = true;
                        job.Progress = 100;
                        job.ProgressText = entry["progress_text"]?.ToString() ?? "100%";
                        job.SizeText = entry["size_text"]?.ToString() ?? "—";
                        job.Status = string.IsNullOrEmpty(status) ? "下载完成。" : status;
                        job.DetailText = detail ?? string.Empty;
                        job.FileCountText = entry["file_count_text"]?.ToString() ?? string.Empty;
                        job.SpeedText = "—";
                        job.EtaText = "—";
                    }
                    else
                    {
                        if (total > 0)
                        {
                            job.Progress = Math.Max(0, Math.Min(100, downloaded * 100.0 / total));
                            job.ProgressText = job.Progress.ToString("0.0") + "%";
                            job.SizeText = DownloadFileItem.FormatBytes(downloaded)
                                           + " / " + DownloadFileItem.FormatBytes(total);
                        }

                        job.Status = "已暂停（上次退出时未完成）";
                        job.DetailText = "点击“继续下载”会从已完成的区块继续。";
                        job.IsPaused = true;

                        if (string.IsNullOrEmpty(job.FolderPath) || !Directory.Exists(job.FolderPath))
                        {
                            job.DetailText = "下载目录不存在，继续下载会重新开始。";
                        }
                    }

                    if (entry["has_error"] != null && entry["has_error"].Value<bool>())
                    {
                        job.HasError = true;
                        job.ErrorText = entry["error_text"]?.ToString() ?? string.Empty;
                    }

                    var repairFiles = entry["repair_files"] as JArray;
                    if (repairFiles != null)
                    {
                        foreach (JToken name in repairFiles)
                        {
                            if (name != null && name.Type != JTokenType.Null)
                            {
                                job.RepairFileNames.Add(name.ToString());
                            }
                        }
                    }

                    string repairTarget = entry["repair_target"]?.ToString();
                    if (!string.IsNullOrEmpty(repairTarget))
                    {
                        job.RepairTargetFolder = repairTarget;
                    }

                    Jobs.Add(job);
                }
            }
            catch (Exception ex)
            {
                Log.Error("DownloadManager", "读取下载任务失败", ex);
            }
        }

        /// <summary>Persists every download task, including the finished history.</summary>
        private void SaveJobs()
        {
            try
            {
                string directory = Path.GetDirectoryName(JobsPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var array = new JArray();
                foreach (DownloadJob job in Jobs)
                {
                    array.Add(new JObject
                    {
                        ["app_id"] = job.AppId,
                        ["display_name"] = job.DisplayName,
                        ["app_name"] = job.AppName,
                        ["folder"] = job.FolderPath,
                        ["version"] = job.VersionText,
                        ["mode"] = job.ModeText,
                        ["total_bytes"] = job.TotalBytes,
                        ["downloaded_bytes"] = job.DownloadedBytes,
                        ["status"] = job.Status,
                        ["detail_text"] = job.DetailText,
                        ["progress_text"] = job.ProgressText,
                        ["size_text"] = job.SizeText,
                        ["file_count_text"] = job.FileCountText,
                        ["is_completed"] = job.IsCompleted,
                        ["has_error"] = job.HasError,
                        ["error_text"] = job.ErrorText,
                        ["repair_files"] = new JArray(job.RepairFileNames),
                        ["repair_target"] = job.RepairTargetFolder
                    });
                }

                var json = new JObject { ["jobs"] = array };
                File.WriteAllText(JobsPath, json.ToString(Formatting.Indented));
            }
            catch (Exception ex)
            {
                Log.Error("DownloadManager", "保存下载任务失败", ex);
            }
        }

        /// <summary>Saves the current task list (used after clearing history).</summary>
        public void PersistJobs()
        {
            SaveJobs();
        }

        /// <summary>
        /// Drops the record of one finished task without touching its files and
        /// releases the per-file list it kept in memory.
        /// </summary>
        public void RemoveRecord(DownloadJob job)
        {
            if (job == null || job.IsRunning || job.IsPaused)
            {
                return;
            }

            _contexts.Remove(job);
            job.ReleaseFileList();
            Jobs.Remove(job);
            SaveJobs();
        }

        /// <summary>
        /// Deletes the partially downloaded files of a job. Installed games and
        /// folders outside the download root are left untouched.
        /// </summary>
        private Task RemovePartialFilesAsync(DownloadJob job)
        {
            return Task.Run(
                () =>
                {
                    if (job == null || job.IsCompleted || job.IsRepair)
                    {
                        return;
                    }

                    string folder = job.FolderPath;
                    if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                    {
                        return;
                    }

                    if (InstallRegistry.Instance.IsInstalled(job.AppId))
                    {
                        return;
                    }

                    string root = SettingsStore.Instance.DownloadDirectory
                        .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    if (!folder.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    DeleteDirectory(folder);
                });
        }

        // ----------------- Helpers ----------------- //

        private static void DeleteDirectory(string folder)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                return;
            }

            try
            {
                Directory.Delete(folder, true);
            }
            catch (Exception)
            {
                foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(folder, true);
            }
        }

        private static string SafeFolderName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "game";
            }

            string result = name.Trim();
            foreach (char invalid in Path.GetInvalidFileNameChars())
            {
                result = result.Replace(invalid, '_');
            }

            return string.IsNullOrWhiteSpace(result) ? "game" : result;
        }

        private static string Shorten(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return value;
            }

            const int MaxLength = 90;
            return value.Length <= MaxLength
                ? value
                : "..." + value.Substring(value.Length - MaxLength);
        }
    }
}
