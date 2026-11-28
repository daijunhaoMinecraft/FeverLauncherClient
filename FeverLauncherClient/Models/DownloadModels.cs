using System;
using System.Collections.Generic;
using FeverLauncherClient.Common;
using FeverLauncherClient.Services;

namespace FeverLauncherClient.Models
{
    /// <summary>One file entry of an official game manifest.</summary>
    public sealed class ManifestFile
    {
        public string Name { get; set; }

        public string IndexUrl { get; set; }

        public int CompressMethod { get; set; }

        public long StageSize { get; set; }

        public string Md5 { get; set; }

        public bool IsDirectory { get; set; }

        public string SizeText
        {
            get { return DownloadFileItem.FormatBytes(StageSize); }
        }
    }

    /// <summary>Current build of one app (from file_distribution/latest_build).</summary>
    public sealed class GameBuildInfo
    {
        public GameBuildInfo()
        {
            UpdateActions = new List<string>();
        }

        public int AppId { get; set; }

        public int MainContentId { get; set; }

        public string VersionCode { get; set; }

        public long Size { get; set; }

        /// <summary>Process name(s) the game runs under, e.g. "WPFLauncher.exe".</summary>
        public string RunningProcessName { get; set; }

        /// <summary>Process name(s) used by the uninstaller.</summary>
        public string UninstallProcessName { get; set; }

        /// <summary>Update steps reported by the server for an outdated build.</summary>
        public List<string> UpdateActions { get; private set; }

        /// <summary>The server reported the installed version differently, if not null.</summary>
        public string OriginVersionCode { get; set; }

        /// <summary>
        /// True when the installed version differs from the build the server
        /// reports. The server also sends informational update_actions (for
        /// example a documentation cache patch) for current builds, so those
        /// alone must not be treated as a required update: doing that made the
        /// launcher re-check a whole game on every start.
        /// </summary>
        public bool HasUpdate
        {
            get
            {
                return !string.IsNullOrEmpty(OriginVersionCode)
                       && !string.IsNullOrEmpty(VersionCode)
                       && !string.Equals(OriginVersionCode, VersionCode, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>The parsed manifest of one game build.</summary>
    public sealed class GameManifest
    {
        public GameManifest()
        {
            Files = new List<ManifestFile>();
        }

        public string AesKey { get; set; }

        public string ManifestUrl { get; set; }

        public int AppId { get; set; }

        /// <summary>Internal package name reported by the distribution server.</summary>
        public string DisplayName { get; set; }

        /// <summary>Folder name used under the configured download root.</summary>
        public string FolderName { get; set; }

        public List<ManifestFile> Files { get; private set; }

        public long TotalBytes { get; set; }

        public int TotalFiles
        {
            get { return Files.Count; }
        }
    }

    /// <summary>One direct file of a classic (v1) package.</summary>
    public sealed class ClassicFile
    {
        public string Path { get; set; }

        public string Url { get; set; }

        public long Size { get; set; }

        public string Md5 { get; set; }
    }

    /// <summary>One process of a classic package install/uninstall script.</summary>
    public sealed class ClassicProcess
    {
        public string Name { get; set; }

        public string File { get; set; }

        public string Command { get; set; }
    }

    /// <summary>One registry value written by an installer-type game.</summary>
    public sealed class ClassicRegistryKey
    {
        public string Name { get; set; }

        public string Type { get; set; }

        public string Key { get; set; }
    }

    /// <summary>Registry folder + values an installer-type game writes.</summary>
    public sealed class ClassicRegistryEntry
    {
        public ClassicRegistryEntry()
        {
            Keys = new List<ClassicRegistryKey>();
        }

        public string Folder { get; set; }

        public List<ClassicRegistryKey> Keys { get; private set; }
    }

    /// <summary>Install / uninstall description of a classic package.</summary>
    public sealed class ClassicInstallScript
    {
        public ClassicInstallScript()
        {
            InstallProcesses = new List<ClassicProcess>();
            UninstallProcesses = new List<ClassicProcess>();
            RegistryEntries = new List<ClassicRegistryEntry>();
        }

        public List<ClassicProcess> InstallProcesses { get; private set; }

        public List<ClassicProcess> UninstallProcesses { get; private set; }

        public List<ClassicRegistryEntry> RegistryEntries { get; private set; }

        public bool IsRequired { get; set; }
    }

    /// <summary>
    /// Package returned by /app/v1/file_distribution/download_app.
    /// download_mode 1 = installer type (run files[0] and read the registry),
    /// download_mode 2 = direct file list (download every file into the folder).
    /// </summary>
    public sealed class ClassicPackage
    {
        public ClassicPackage()
        {
            Files = new List<ClassicFile>();
            Directories = new List<string>();
            InstallScript = new ClassicInstallScript();
        }

        public int AppId { get; set; }

        public int AppContentId { get; set; }

        public string VersionCode { get; set; }

        public int DownloadMode { get; set; }

        public bool IsEncrypted { get; set; }

        public string StartupPath { get; set; }

        public string MacStartupPath { get; set; }

        public string GameProcessSubPath { get; set; }

        public string WorkingDirectory { get; set; }

        public long TotalBytes { get; set; }

        public List<ClassicFile> Files { get; private set; }

        public List<string> Directories { get; private set; }

        public ClassicInstallScript InstallScript { get; private set; }

        public bool IsInstaller
        {
            get { return DownloadMode == 1; }
        }
    }

    /// <summary>Where an installer-type game ended up after running its installer.</summary>
    public sealed class ClassicInstallResult
    {
        public string InstallDirectory { get; set; }

        public string StartupPath { get; set; }

        public string WorkingDirectory { get; set; }

        /// <summary>Registry folder that holds the "install" value.</summary>
        public string RegistryFolder { get; set; }

        /// <summary>Name of the registry value that stores the install path.</summary>
        public string InstallValueName { get; set; }
    }

    /// <summary>Tunes how many files and chunks are downloaded at the same time.</summary>
    public sealed class DownloadOptions
    {
        private static readonly Random Jitter = new Random();

        public int MaxParallelFiles { get; set; } = SettingsStore.DefaultMaxParallelFiles;

        public int FileThreads { get; set; } = SettingsStore.DefaultFileThreads;

        /// <summary>Total attempts per transfer (1 = no retry).</summary>
        public int RetryCount { get; set; } = SettingsStore.DefaultDownloadRetryCount;

        /// <summary>Base delay of the exponential retry backoff, in milliseconds.</summary>
        public int RetryBackoffMs { get; set; } = SettingsStore.DefaultDownloadRetryBackoffMs;

        /// <summary>
        /// Upper bound of HTTP requests that may run at the same time. Several
        /// files download in parallel and every file uses several chunk threads,
        /// so without a shared cap the server and the local connection pool are
        /// easily flooded, which is what made downloads fail at high concurrency.
        /// </summary>
        public int MaxConnections { get; set; } = SettingsStore.DefaultMaxConnections;

        /// <summary>
        /// Delay before the next attempt: 0 for the first retry, then growing
        /// exponentially with a little jitter so parallel chunks that failed
        /// together do not retry in lockstep.
        /// </summary>
        public int GetRetryDelayMs(int retryNumber)
        {
            if (RetryBackoffMs <= 0 || retryNumber <= 0)
            {
                return 0;
            }

            double delay = RetryBackoffMs * Math.Pow(2, Math.Min(retryNumber - 1, 5));
            if (delay > 30000)
            {
                delay = 30000;
            }

            // +0..30% jitter: keeps the average close to the configured base.
            double jitter;
            lock (Jitter)
            {
                jitter = Jitter.NextDouble();
            }

            return (int)(delay + jitter * delay * 0.3);
        }
    }

    /// <summary>Overall download progress snapshot.</summary>
    public sealed class DownloadProgressReport
    {
        public long TotalBytes { get; set; }

        public long DownloadedBytes { get; set; }

        public int TotalFiles { get; set; }

        public int CompletedFiles { get; set; }

        public int FailedFiles { get; set; }

        public string CurrentFile { get; set; }

        public string Phase { get; set; }
    }

    /// <summary>Per-file state change raised by the downloader.</summary>
    public sealed class DownloadFileUpdate
    {
        public string Name { get; set; }

        public long Size { get; set; }

        public long DownloadedBytes { get; set; }

        public double Progress { get; set; }

        public string Status { get; set; }

        /// <summary>Attempt that is being made, 0 when the file is not retried.</summary>
        public int RetryAttempt { get; set; }

        /// <summary>Allowed attempts, used to describe a retry in the file list.</summary>
        public int RetryAttempts { get; set; }

        /// <summary>Short retry note, e.g. "第 2/3 次重试".</summary>
        public string RetryText { get; set; }
    }

    /// <summary>Result of a whole download run.</summary>
    public sealed class DownloadResult
    {
        public DownloadResult()
        {
            FailedNames = new List<string>();
        }

        public int TotalFiles { get; set; }

        public long TotalBytes { get; set; }

        public int CompletedFiles { get; set; }

        public int SkippedFiles { get; set; }

        public int FailedFiles { get; set; }

        public List<string> FailedNames { get; private set; }

        public string LastError { get; set; }

        public string Directory { get; set; }

        public bool IsSuccess
        {
            get { return FailedFiles == 0; }
        }
    }

    /// <summary>Row model of the download center file list.</summary>
    public sealed class DownloadFileItem : ObservableObject
    {
        private string _status;
        private long _downloadedBytes;
        private double _progress;
        private int _retryAttempt;
        private string _retryText;

        public DownloadFileItem(string name, long size)
        {
            Name = name;
            Size = size;
            _status = "等待中";
            _retryText = string.Empty;
        }

        public string Name { get; private set; }

        public long Size { get; private set; }

        public string Status
        {
            get { return _status; }
            set
            {
                if (SetProperty(ref _status, value))
                {
                    OnPropertyChanged(nameof(IsActive));
                    OnPropertyChanged(nameof(IsFinished));
                    OnPropertyChanged(nameof(IsRetrying));
                }
            }
        }

        public long DownloadedBytes
        {
            get { return _downloadedBytes; }
            set
            {
                if (SetProperty(ref _downloadedBytes, value))
                {
                    OnPropertyChanged(nameof(SizeText));
                }
            }
        }

        /// <summary>Current attempt number of this file (0 until it is retried).</summary>
        public int RetryAttempt
        {
            get { return _retryAttempt; }
            set { SetProperty(ref _retryAttempt, value); }
        }

        /// <summary>Short retry note of the file, e.g. "第 2/3 次重试".</summary>
        public string RetryText
        {
            get { return _retryText; }
            set { SetProperty(ref _retryText, value); }
        }

        public double Progress
        {
            get { return _progress; }
            set
            {
                if (SetProperty(ref _progress, value))
                {
                    OnPropertyChanged(nameof(ProgressText));
                }
            }
        }

        public string ProgressText
        {
            get { return _progress.ToString("0") + "%"; }
        }

        public string SizeText
        {
            get
            {
                if (_downloadedBytes <= 0)
                {
                    return FormatBytes(Size);
                }

                return FormatBytes(_downloadedBytes) + " / " + FormatBytes(Size);
            }
        }

        public bool IsActive
        {
            get { return string.Equals(_status, "下载中", StringComparison.Ordinal); }
        }

        /// <summary>True while the file is waiting for the next attempt.</summary>
        public bool IsRetrying
        {
            get { return string.Equals(_status, "重试中", StringComparison.Ordinal); }
        }

        public bool IsFinished
        {
            get
            {
                return string.Equals(_status, "已完成", StringComparison.Ordinal)
                       || string.Equals(_status, "已存在", StringComparison.Ordinal)
                       || string.Equals(_status, "失败", StringComparison.Ordinal);
            }
        }

        public string FolderText
        {
            get
            {
                int index = Name.LastIndexOfAny(new[] { '/', '\\' });
                if (index <= 0)
                {
                    return string.Empty;
                }

                return Name.Substring(0, index);
            }
        }

        public string FileText
        {
            get
            {
                int index = Name.LastIndexOfAny(new[] { '/', '\\' });
                return index < 0 ? Name : Name.Substring(index + 1);
            }
        }

        public void Apply(DownloadFileUpdate update)
        {
            if (update == null)
            {
                return;
            }

            if (update.DownloadedBytes >= 0)
            {
                DownloadedBytes = update.DownloadedBytes;
            }

            if (!string.IsNullOrEmpty(update.Status))
            {
                Status = update.Status;
            }

            RetryAttempt = update.RetryAttempt;
            RetryText = update.RetryText ?? string.Empty;

            if (Size > 0)
            {
                // Use the stored byte count, not the payload: a retry update only
                // carries the status and must not reset the file's progress bar.
                Progress = Math.Max(0, Math.Min(100, (DownloadedBytes * 100.0) / Size));
            }

            if (IsFinished && string.Equals(Status, "已完成", StringComparison.Ordinal))
            {
                Progress = 100;
            }
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes <= 0)
            {
                return "0 B";
            }

            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }

            return value.ToString(unit == 0 ? "0" : "0.##") + " " + units[unit];
        }
    }
}
