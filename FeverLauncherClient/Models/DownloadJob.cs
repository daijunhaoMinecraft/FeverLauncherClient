using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using FeverLauncherClient.Common;

namespace FeverLauncherClient.Models
{
    /// <summary>One active or finished download shown in the download center.</summary>
    public sealed class DownloadJob : ObservableObject
    {
        private string _displayName;
        private string _versionText;
        private string _folderPath;
        private string _status;
        private string _detailText;
        private string _errorText;
        private string _progressText;
        private string _sizeText;
        private string _speedText;
        private string _fileCountText;
        private string _appName;
        private string _etaText;
        private string _modeText;
        private double _progress;
        private bool _isRunning;
        private bool _isPaused;
        private bool _isCompleted;
        private bool _hasError;
        private bool _isPreparing;

        public DownloadJob(int appId, string displayName, string appName)
        {
            AppId = appId;
            _appName = appName ?? string.Empty;
            _displayName = string.IsNullOrWhiteSpace(displayName) ? "游戏 " + appId : displayName.Trim();
            _etaText = "—";
            _modeText = "分块下载";
            _versionText = string.Empty;
            _folderPath = string.Empty;
            _status = "等待开始";
            _detailText = "正在准备下载...";
            _errorText = string.Empty;
            _progressText = "0%";
            _sizeText = "—";
            _speedText = "—";
            _fileCountText = string.Empty;
            Files = new ObservableCollection<DownloadFileItem>();
            AllFiles = new List<DownloadFileItem>();
            RepairFileNames = new List<string>();
        }

        public int AppId { get; private set; }

        /// <summary>
        /// Names of the files this job has to fix. Empty for a normal download;
        /// a repair job only downloads the missing / corrupted files.
        /// </summary>
        public List<string> RepairFileNames { get; private set; }

        /// <summary>
        /// Folder a repair job writes into (imported games live outside the
        /// configured download root). Null uses the normal download folder.
        /// </summary>
        public string RepairTargetFolder { get; set; }

        public bool IsRepair
        {
            get { return RepairFileNames.Count > 0; }
        }

        /// <summary>Every file of the job, used by the "show more files" button.</summary>
        public List<DownloadFileItem> AllFiles { get; set; }

        /// <summary>True while the detail view still hides files of a finished job.</summary>
        public bool CanShowMoreFiles
        {
            get { return AllFiles != null && AllFiles.Count > Files.Count; }
        }

        /// <summary>Aggregate counters used by the speed sampler (not bound).</summary>
        public long TotalBytes { get; set; }

        public long DownloadedBytes { get; set; }

        public string DisplayName
        {
            get { return _displayName; }
            set
            {
                if (SetProperty(ref _displayName, value))
                {
                    OnPropertyChanged(nameof(PrefixedTitle));
                }
            }
        }

        /// <summary>Internal app name (e.g. MC / MCBedrock) shown before the title.</summary>
        public string AppName
        {
            get { return _appName; }
            set
            {
                if (SetProperty(ref _appName, value))
                {
                    OnPropertyChanged(nameof(PrefixedTitle));
                }
            }
        }

        public string PrefixedTitle
        {
            get
            {
                return string.IsNullOrWhiteSpace(_appName)
                    ? _displayName
                    : _appName + " · " + _displayName;
            }
        }

        public string EtaText
        {
            get { return _etaText; }
            set { SetProperty(ref _etaText, value); }
        }

        public string ModeText
        {
            get { return _modeText; }
            set { SetProperty(ref _modeText, value); }
        }

        public string VersionText
        {
            get { return _versionText; }
            set { SetProperty(ref _versionText, value); }
        }

        public string FolderPath
        {
            get { return _folderPath; }
            set { SetProperty(ref _folderPath, value); }
        }

        public string Status
        {
            get { return _status; }
            set { SetProperty(ref _status, value); }
        }

        public string DetailText
        {
            get { return _detailText; }
            set { SetProperty(ref _detailText, value); }
        }

        public string ErrorText
        {
            get { return _errorText; }
            set { SetProperty(ref _errorText, value); }
        }

        public string ProgressText
        {
            get { return _progressText; }
            set { SetProperty(ref _progressText, value); }
        }

        public string SizeText
        {
            get { return _sizeText; }
            set { SetProperty(ref _sizeText, value); }
        }

        public string SpeedText
        {
            get { return _speedText; }
            set { SetProperty(ref _speedText, value); }
        }

        public string FileCountText
        {
            get { return _fileCountText; }
            set { SetProperty(ref _fileCountText, value); }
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

        public bool IsRunning
        {
            get { return _isRunning; }
            set
            {
                if (SetProperty(ref _isRunning, value))
                {
                    RaiseActionProperties();
                }
            }
        }

        public bool IsPaused
        {
            get { return _isPaused; }
            set
            {
                if (SetProperty(ref _isPaused, value))
                {
                    RaiseActionProperties();
                }
            }
        }

        public bool IsPreparing
        {
            get { return _isPreparing; }
            set { SetProperty(ref _isPreparing, value); }
        }

        public bool IsCompleted
        {
            get { return _isCompleted; }
            set
            {
                if (SetProperty(ref _isCompleted, value))
                {
                    RaiseActionProperties();
                }
            }
        }

        public bool HasError
        {
            get { return _hasError; }
            set
            {
                if (SetProperty(ref _hasError, value))
                {
                    OnPropertyChanged(nameof(CanRetry));
                }
            }
        }

        /// <summary>True when this task's download record can be dropped (files stay).</summary>
        public bool CanClearRecord
        {
            get { return !_isRunning && !_isPaused; }
        }

        public bool CanPause
        {
            get { return _isRunning && !_isPaused; }
        }

        public bool CanResume
        {
            get { return _isPaused || (!_isRunning && !_isCompleted && !_isPreparing); }
        }

        /// <summary>
        /// A failed download shows "重试" instead of "继续下载": the resume
        /// journal keeps the chunks that already landed, so the retry only
        /// fetches what is missing.
        /// </summary>
        public bool CanRetry
        {
            get { return _hasError && !_isRunning && !_isPaused && !_isCompleted; }
        }

        public bool CanCancel
        {
            get { return _isRunning || _isPaused; }
        }

        public bool CanDelete
        {
            get { return !_isRunning || _isPaused; }
        }

        public ObservableCollection<DownloadFileItem> Files { get; private set; }

        public bool HasFiles
        {
            get { return Files.Count > 0; }
        }

        /// <summary>Adds the next batch of finished files to the visible list.</summary>
        public void ShowMoreFiles(int batch = 48)
        {
            if (AllFiles == null)
            {
                return;
            }

            int start = Files.Count;
            int end = Math.Min(AllFiles.Count, start + Math.Max(1, batch));
            for (int i = start; i < end; i++)
            {
                Files.Add(AllFiles[i]);
            }

            FileCountText = AllFiles.Count > Files.Count
                ? "显示 " + Files.Count + " / 共 " + AllFiles.Count + " 个文件"
                : "共 " + AllFiles.Count + " 个文件";

            NotifyFileListChanged();
        }

        /// <summary>Lets the file list bindings refresh after it was rebuilt.</summary>
        public void NotifyFileListChanged()
        {
            OnPropertyChanged(nameof(HasFiles));
            OnPropertyChanged(nameof(CanShowMoreFiles));
        }

        /// <summary>
        /// Collapses an expanded file list back to its first entries. The detail
        /// view calls this every time it is opened, so "show more files" is only
        /// temporary and the task list never keeps a large list alive.
        /// </summary>
        public void ResetFileList(int initialCount = 16)
        {
            // A running download owns its visible list; rebuilding it would break
            // the live progress rows the downloader updates in place.
            if (_isRunning || _isPreparing || AllFiles == null || AllFiles.Count == 0)
            {
                return;
            }

            int shown = Math.Min(Math.Max(1, initialCount), AllFiles.Count);
            Files.Clear();
            for (int i = 0; i < shown; i++)
            {
                Files.Add(AllFiles[i]);
            }

            FileCountText = AllFiles.Count > shown
                ? "显示 " + shown + " / 共 " + AllFiles.Count + " 个文件"
                : "共 " + AllFiles.Count + " 个文件";

            NotifyFileListChanged();
        }

        /// <summary>Drops the per-file list of a finished record to free memory.</summary>
        public void ReleaseFileList()
        {
            Files.Clear();
            AllFiles = new List<DownloadFileItem>();
            FileCountText = string.Empty;
            NotifyFileListChanged();
        }

        private void RaiseActionProperties()
        {
            OnPropertyChanged(nameof(CanPause));
            OnPropertyChanged(nameof(CanResume));
            OnPropertyChanged(nameof(CanRetry));
            OnPropertyChanged(nameof(CanCancel));
            OnPropertyChanged(nameof(CanDelete));
            OnPropertyChanged(nameof(CanClearRecord));
        }

        public void ResetState()
        {
            IsRunning = false;
            IsPaused = false;
            IsCompleted = false;
            IsPreparing = false;
            HasError = false;
            ErrorText = string.Empty;
            SpeedText = "—";
        }
    }
}
