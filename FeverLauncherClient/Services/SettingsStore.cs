using System;
using System.Diagnostics;
using System.IO;
using FeverLauncherClient.Auth;
using FeverLauncherClient.Common;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FeverLauncherClient.Services
{
    /// <summary>
    /// Launcher preferences persisted under %LOCALAPPDATA%\FeverLauncher\settings.json.
    /// Currently only the game download directory is configurable.
    /// </summary>
    public sealed class SettingsStore : ObservableObject
    {
        private static readonly Lazy<SettingsStore> LazyInstance =
            new Lazy<SettingsStore>(() => new SettingsStore());

        private string _downloadDirectory;
        private int _maxParallelFiles;
        private int _fileThreads;
        private int _downloadRetryCount;
        private int _downloadRetryBackoffMs;
        private int _maxConnections;
        private bool _skipIntegrityCheck;

        private SettingsStore()
        {
            _downloadDirectory = DefaultDownloadDirectory;
            _maxParallelFiles = DefaultMaxParallelFiles;
            _fileThreads = DefaultFileThreads;
            _downloadRetryCount = DefaultDownloadRetryCount;
            _downloadRetryBackoffMs = DefaultDownloadRetryBackoffMs;
            _maxConnections = DefaultMaxConnections;
            _skipIntegrityCheck = false;
            Load();
        }

        public static SettingsStore Instance
        {
            get { return LazyInstance.Value; }
        }

        public const int DefaultMaxParallelFiles = 1;

        public const int DefaultFileThreads = 8;

        /// <summary>Total attempts per transfer, so 3 means one try plus two retries.</summary>
        public const int DefaultDownloadRetryCount = 3;

        public const int DefaultDownloadRetryBackoffMs = 1000;

        /// <summary>Upper bound of concurrent HTTP requests over all downloads.</summary>
        public const int DefaultMaxConnections = 16;

        public const int MinDownloadRetryCount = 1;

        public const int MaxDownloadRetryCount = 10;

        public const int MinDownloadRetryBackoffMs = 0;

        public const int MaxDownloadRetryBackoffMs = 30000;

        public static string DefaultDownloadDirectory
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    MpayOptions.AppDataFolderName,
                    "Games");
            }
        }

        /// <summary>Root folder under which every game gets its own sub folder.</summary>
        public string DownloadDirectory
        {
            get { return _downloadDirectory; }
            set
            {
                string normalized = string.IsNullOrWhiteSpace(value)
                    ? DefaultDownloadDirectory
                    : value.Trim();

                if (!SetProperty(ref _downloadDirectory, normalized))
                {
                    return;
                }

                Save();
                RaiseChanged();
            }
        }

        /// <summary>How many files are downloaded at the same time.</summary>
        public int MaxParallelFiles
        {
            get { return _maxParallelFiles; }
            set
            {
                int normalized = Math.Max(1, Math.Min(16, value));
                if (SetProperty(ref _maxParallelFiles, normalized))
                {
                    Save();
                    RaiseChanged();
                }
            }
        }

        /// <summary>How many chunks of one file are downloaded in parallel.</summary>
        public int FileThreads
        {
            get { return _fileThreads; }
            set
            {
                int normalized = Math.Max(1, Math.Min(64, value));
                if (SetProperty(ref _fileThreads, normalized))
                {
                    Save();
                    RaiseChanged();
                }
            }
        }

        /// <summary>How many attempts are made when downloading a chunk.</summary>
        public int DownloadRetryCount
        {
            get { return _downloadRetryCount; }
            set
            {
                int normalized = Math.Max(MinDownloadRetryCount, Math.Min(MaxDownloadRetryCount, value));
                if (SetProperty(ref _downloadRetryCount, normalized))
                {
                    Save();
                    RaiseChanged();
                }
            }
        }

        /// <summary>Base delay in milliseconds between chunk download retries.</summary>
        public int DownloadRetryBackoffMs
        {
            get { return _downloadRetryBackoffMs; }
            set
            {
                int normalized = Math.Max(MinDownloadRetryBackoffMs, Math.Min(MaxDownloadRetryBackoffMs, value));
                if (SetProperty(ref _downloadRetryBackoffMs, normalized))
                {
                    Save();
                    RaiseChanged();
                }
            }
        }

        /// <summary>
        /// Upper bound of concurrent HTTP requests across every running download.
        /// Lowering it trades a little speed for stability on slow networks.
        /// </summary>
        public int MaxConnections
        {
            get { return _maxConnections; }
            set
            {
                int normalized = Math.Max(1, Math.Min(64, value));
                if (SetProperty(ref _maxConnections, normalized))
                {
                    Save();
                    RaiseChanged();
                }
            }
        }

        /// <summary>Skip the file integrity check before launching a game.</summary>
        public bool SkipIntegrityCheck
        {
            get { return _skipIntegrityCheck; }
            set
            {
                if (SetProperty(ref _skipIntegrityCheck, value))
                {
                    Save();
                    RaiseChanged();
                }
            }
        }

        public event EventHandler Changed;

        private void RaiseChanged()
        {
            EventHandler handler = Changed;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        private static string SettingsPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    MpayOptions.AppDataFolderName,
                    "settings.json");
            }
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(SettingsPath))
                {
                    return;
                }

                JObject json = JObject.Parse(File.ReadAllText(SettingsPath));
                string directory = json["download_directory"]?.ToString();
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    _downloadDirectory = directory.Trim();
                }

                JToken parallel = json["max_parallel_files"];
                if (parallel != null && parallel.Type != JTokenType.Null)
                {
                    _maxParallelFiles = Math.Max(1, Math.Min(16, parallel.Value<int>()));
                }

                JToken threads = json["file_threads"];
                if (threads != null && threads.Type != JTokenType.Null)
                {
                    _fileThreads = Math.Max(1, Math.Min(64, threads.Value<int>()));
                }

                JToken retryCount = json["download_retry_count"];
                if (retryCount != null && retryCount.Type != JTokenType.Null)
                {
                    _downloadRetryCount = Math.Max(
                        MinDownloadRetryCount,
                        Math.Min(MaxDownloadRetryCount, retryCount.Value<int>()));
                }

                JToken retryBackoff = json["download_retry_backoff_ms"];
                if (retryBackoff != null && retryBackoff.Type != JTokenType.Null)
                {
                    _downloadRetryBackoffMs = Math.Max(
                        MinDownloadRetryBackoffMs,
                        Math.Min(MaxDownloadRetryBackoffMs, retryBackoff.Value<int>()));
                }

                JToken connections = json["max_connections"];
                if (connections != null && connections.Type != JTokenType.Null)
                {
                    _maxConnections = Math.Max(1, Math.Min(64, connections.Value<int>()));
                }

                JToken skipIntegrity = json["skip_integrity_check"];
                if (skipIntegrity != null && skipIntegrity.Type != JTokenType.Null)
                {
                    _skipIntegrityCheck = skipIntegrity.Value<bool>();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[SettingsStore] 读取设置失败: " + ex.Message);
            }
        }

        private void Save()
        {
            try
            {
                string directory = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var json = new JObject
                {
                    ["download_directory"] = _downloadDirectory,
                    ["max_parallel_files"] = _maxParallelFiles,
                    ["file_threads"] = _fileThreads,
                    ["download_retry_count"] = _downloadRetryCount,
                    ["download_retry_backoff_ms"] = _downloadRetryBackoffMs,
                    ["max_connections"] = _maxConnections,
                    ["skip_integrity_check"] = _skipIntegrityCheck
                };
                File.WriteAllText(SettingsPath, json.ToString(Formatting.Indented));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[SettingsStore] 保存设置失败: " + ex.Message);
            }
        }
    }
}
