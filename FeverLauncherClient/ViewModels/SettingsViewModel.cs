using System;
using System.Diagnostics;
using System.IO;
using System.Collections.Generic;
using System.Windows.Forms;
using System.Windows.Input;
using FeverLauncherClient.Common;
using FeverLauncherClient.Services;

namespace FeverLauncherClient.ViewModels
{
    public sealed class SettingsViewModel : ObservableObject
    {
        private readonly SettingsStore _settings;

        private int _selectedThemeIndex;
        private bool _checkUpdatesOnStartup;
        private bool _restoreLastAccount;
        private bool _minimizeToTray;
        private int _downloadConcurrencyIndex;

        public SettingsViewModel()
        {
            _settings = SettingsStore.Instance;
            _settings.Changed += OnSettingsChanged;

            _selectedThemeIndex = (int)ThemeService.CurrentMode;
            _checkUpdatesOnStartup = true;
            _restoreLastAccount = true;
            _minimizeToTray = false;
            _downloadConcurrencyIndex = 0;

            ParallelFileOptions = new List<int> { 1, 2, 3, 4, 5, 6, 8, 10, 12, 16 };
            FileThreadOptions = new List<int> { 4, 8, 12, 16, 24, 32, 48, 64 };
            RetryCountOptions = new List<int>
            {
                SettingsStore.MinDownloadRetryCount,
                2,
                3,
                4,
                5,
                8,
                SettingsStore.MaxDownloadRetryCount
            };
            RetryBackoffOptions = new List<int> { 0, 500, 1000, 2000, 3000, 5000, 10000 };
            MaxConnectionOptions = new List<int> { 4, 8, 12, 16, 24, 32, 48, 64 };

            BrowseDownloadDirectoryCommand = new RelayCommand(BrowseDownloadDirectory);
            OpenDownloadDirectoryCommand = new RelayCommand(OpenDownloadDirectory);
        }

        public int SelectedThemeIndex
        {
            get { return _selectedThemeIndex; }
            set
            {
                if (SetProperty(ref _selectedThemeIndex, value))
                {
                    ThemeService.Apply((AppThemeMode)value);
                }
            }
        }

        public bool CheckUpdatesOnStartup
        {
            get { return _checkUpdatesOnStartup; }
            set { SetProperty(ref _checkUpdatesOnStartup, value); }
        }

        public bool RestoreLastAccount
        {
            get { return _restoreLastAccount; }
            set { SetProperty(ref _restoreLastAccount, value); }
        }

        public bool MinimizeToTray
        {
            get { return _minimizeToTray; }
            set { SetProperty(ref _minimizeToTray, value); }
        }

        /// <summary>Root folder of downloaded games, persisted in settings.json.</summary>
        public string DownloadDirectory
        {
            get { return _settings.DownloadDirectory; }
            set
            {
                if (string.Equals(_settings.DownloadDirectory, value, StringComparison.Ordinal))
                {
                    return;
                }

                _settings.DownloadDirectory = value;
                OnPropertyChanged(nameof(DownloadDirectory));
            }
        }

        public IReadOnlyList<int> ParallelFileOptions { get; private set; }

        public IReadOnlyList<int> FileThreadOptions { get; private set; }

        public IReadOnlyList<int> RetryCountOptions { get; private set; }

        public IReadOnlyList<int> RetryBackoffOptions { get; private set; }

        public IReadOnlyList<int> MaxConnectionOptions { get; private set; }

        /// <summary>How many files are downloaded at the same time.</summary>
        public int ParallelFiles
        {
            get { return _settings.MaxParallelFiles; }
            set
            {
                if (_settings.MaxParallelFiles == value)
                {
                    return;
                }

                _settings.MaxParallelFiles = value;
                OnPropertyChanged(nameof(ParallelFiles));
            }
        }

        /// <summary>Threads used for the chunks of a single file.</summary>
        public int FileThreads
        {
            get { return _settings.FileThreads; }
            set
            {
                if (_settings.FileThreads == value)
                {
                    return;
                }

                _settings.FileThreads = value;
                OnPropertyChanged(nameof(FileThreads));
            }
        }

        /// <summary>Attempts made when downloading a chunk.</summary>
        public int DownloadRetryCount
        {
            get { return _settings.DownloadRetryCount; }
            set
            {
                if (_settings.DownloadRetryCount == value)
                {
                    return;
                }

                _settings.DownloadRetryCount = value;
                OnPropertyChanged(nameof(DownloadRetryCount));
                OnPropertyChanged(nameof(RetrySummaryText));
            }
        }

        /// <summary>Base backoff delay in milliseconds between chunk retries.</summary>
        public int DownloadRetryBackoffMs
        {
            get { return _settings.DownloadRetryBackoffMs; }
            set
            {
                if (_settings.DownloadRetryBackoffMs == value)
                {
                    return;
                }

                _settings.DownloadRetryBackoffMs = value;
                OnPropertyChanged(nameof(DownloadRetryBackoffMs));
                OnPropertyChanged(nameof(RetrySummaryText));
            }
        }

        /// <summary>Upper bound of concurrent HTTP requests across all downloads.</summary>
        public int MaxConnections
        {
            get { return _settings.MaxConnections; }
            set
            {
                if (_settings.MaxConnections == value)
                {
                    return;
                }

                _settings.MaxConnections = value;
                OnPropertyChanged(nameof(MaxConnections));
            }
        }

        /// <summary>Plain-language summary of the current retry behaviour.</summary>
        public string RetrySummaryText
        {
            get
            {
                int attempts = _settings.DownloadRetryCount;
                int retries = Math.Max(0, attempts - 1);

                if (retries == 0)
                {
                    return "下载失败时不重试。";
                }

                int backoff = _settings.DownloadRetryBackoffMs;
                string delay = backoff <= 0
                    ? "重试之间不等待"
                    : "首次等待约 " + FormatDelay(backoff) + "，之后逐次翻倍";

                return "失败后最多重试 " + retries + " 次，" + delay + "。";
            }
        }

        private static string FormatDelay(int milliseconds)
        {
            if (milliseconds < 1000)
            {
                return milliseconds + " 毫秒";
            }

            double seconds = milliseconds / 1000.0;
            return seconds.ToString(seconds % 1 == 0 ? "0" : "0.#") + " 秒";
        }

        /// <summary>Skip the integrity check the launcher runs before starting a game.</summary>
        public bool SkipIntegrityCheck
        {
            get { return _settings.SkipIntegrityCheck; }
            set
            {
                if (_settings.SkipIntegrityCheck == value)
                {
                    return;
                }

                _settings.SkipIntegrityCheck = value;
                OnPropertyChanged(nameof(SkipIntegrityCheck));
            }
        }

        public int DownloadConcurrencyIndex
        {
            get { return _downloadConcurrencyIndex; }
            set { SetProperty(ref _downloadConcurrencyIndex, value); }
        }

        public ICommand BrowseDownloadDirectoryCommand { get; }

        public ICommand OpenDownloadDirectoryCommand { get; }

        public string LauncherVersion
        {
            get { return "1.0.0"; }
        }

        private void BrowseDownloadDirectory()
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "选择游戏下载位置";
                dialog.ShowNewFolderButton = true;

                string current = DownloadDirectory;
                if (Directory.Exists(current))
                {
                    dialog.SelectedPath = current;
                }

                if (dialog.ShowDialog() == DialogResult.OK
                    && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
                {
                    DownloadDirectory = dialog.SelectedPath;
                }
            }
        }

        private void OpenDownloadDirectory()
        {
            try
            {
                string directory = DownloadDirectory;
                Directory.CreateDirectory(directory);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + directory + "\"")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Settings] 打开下载目录失败: " + ex.Message);
            }
        }

        private void OnSettingsChanged(object sender, EventArgs e)
        {
            OnPropertyChanged(nameof(DownloadDirectory));
            OnPropertyChanged(nameof(ParallelFiles));
            OnPropertyChanged(nameof(FileThreads));
            OnPropertyChanged(nameof(DownloadRetryCount));
            OnPropertyChanged(nameof(DownloadRetryBackoffMs));
            OnPropertyChanged(nameof(MaxConnections));
            OnPropertyChanged(nameof(RetrySummaryText));
        }
    }
}
