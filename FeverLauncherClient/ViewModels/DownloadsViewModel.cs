using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using FeverLauncherClient.Common;
using FeverLauncherClient.Models;
using FeverLauncherClient.Services;

namespace FeverLauncherClient.ViewModels
{
    /// <summary>
    /// Download center: a task list with the overall state of every job, plus a
    /// detail view (per-file progress and actions) for the selected job.
    /// </summary>
    public sealed class DownloadsViewModel : ObservableObject
    {
        private readonly DownloadManager _manager;
        private DownloadJob _selectedJob;

        public DownloadsViewModel()
        {
            _manager = DownloadManager.Instance;
            _manager.Jobs.CollectionChanged += OnJobsChanged;
            _manager.OpenJobRequested += OnOpenJobRequested;

            foreach (DownloadJob job in _manager.Jobs)
            {
                job.PropertyChanged += OnJobPropertyChanged;
            }

            OpenJobCommand = new RelayCommand(OpenJob);
            BackCommand = new RelayCommand(Back);
            PauseCommand = new RelayCommand(Pause);
            ResumeCommand = new RelayCommand(Resume);
            RetryCommand = new RelayCommand(Retry);
            CancelCommand = new AsyncRelayCommand(CancelAsync);
            DeleteCommand = new AsyncRelayCommand(DeleteAsync);
            ClearRecordCommand = new AsyncRelayCommand(ClearRecordAsync);
            OpenFolderCommand = new RelayCommand(OpenFolder);
            ShowMoreFilesCommand = new RelayCommand(ShowMoreFiles);

            DownloadJob pending = _manager.TakePendingOpenJob();
            if (pending != null)
            {
                OpenJob(pending);
            }
        }

        public ObservableCollection<DownloadJob> Jobs
        {
            get { return _manager.Jobs; }
        }

        public DownloadJob SelectedJob
        {
            get { return _selectedJob; }
            private set
            {
                if (SetProperty(ref _selectedJob, value))
                {
                    OnPropertyChanged(nameof(IsDetailView));
                    OnPropertyChanged(nameof(IsListView));
                }
            }
        }

        public bool IsDetailView
        {
            get { return _selectedJob != null; }
        }

        public bool IsListView
        {
            get { return _selectedJob == null; }
        }

        public bool HasJobs
        {
            get { return Jobs.Count > 0; }
        }

        public bool HasNoJobs
        {
            get { return Jobs.Count == 0; }
        }

        public string SummaryText
        {
            get
            {
                if (Jobs.Count == 0)
                {
                    return "暂无下载任务。";
                }

                int running = Jobs.Count(job => job.IsRunning);
                int completed = Jobs.Count(job => job.IsCompleted);
                int paused = Jobs.Count(job => job.IsPaused && !job.IsRunning);

                var parts = new List<string>();
                if (running > 0)
                {
                    parts.Add(running + " 个下载中");
                }

                if (paused > 0)
                {
                    parts.Add(paused + " 个已暂停");
                }

                if (completed > 0)
                {
                    parts.Add(completed + " 个已完成");
                }

                return parts.Count == 0 ? Jobs.Count + " 个任务" : string.Join(" · ", parts);
            }
        }

        public double OverallProgress
        {
            get
            {
                long total = Jobs.Sum(job => job.TotalBytes);
                long downloaded = Jobs.Sum(job => job.DownloadedBytes);
                return total <= 0 ? 0 : Math.Max(0, Math.Min(100, downloaded * 100.0 / total));
            }
        }

        public string OverallSizeText
        {
            get
            {
                long total = Jobs.Sum(job => job.TotalBytes);
                long downloaded = Jobs.Sum(job => job.DownloadedBytes);
                return DownloadFileItem.FormatBytes(downloaded) + " / " + DownloadFileItem.FormatBytes(total);
            }
        }

        public string OverallProgressText
        {
            get { return OverallProgress.ToString("0.0") + "%"; }
        }

        public ICommand OpenJobCommand { get; }

        public ICommand BackCommand { get; }

        public ICommand PauseCommand { get; }

        public ICommand ResumeCommand { get; }

        public ICommand RetryCommand { get; }

        public ICommand CancelCommand { get; }

        public ICommand DeleteCommand { get; }

        public ICommand OpenFolderCommand { get; }

        public ICommand ClearRecordCommand { get; }

        public ICommand ShowMoreFilesCommand { get; }

        // ----------------- Commands ----------------- //

        private void OpenJob(object parameter)
        {
            OpenJob(parameter as DownloadJob);
        }

        private void OpenJob(DownloadJob job)
        {
            if (job == null)
            {
                return;
            }

            // "Show more files" is temporary: every visit starts with the first
            // few files again instead of keeping the expanded list alive.
            job.ResetFileList();
            SelectedJob = job;
        }

        private void Back(object parameter)
        {
            // Collapse the expanded list of the task we are leaving, then release
            // the selection so the detail view is unbound.
            DownloadJob leaving = _selectedJob;
            SelectedJob = null;

            if (leaving != null)
            {
                leaving.ResetFileList();
            }
        }

        /// <summary>
        /// Leaves the detail view; called when the download center is navigated
        /// away from so the file rows of that task are not kept alive.
        /// </summary>
        public void CloseDetail()
        {
            Back(null);
        }

        private void Pause(object parameter)
        {
            _manager.Pause(parameter as DownloadJob ?? _selectedJob);
        }

        private void Resume(object parameter)
        {
            var job = parameter as DownloadJob ?? _selectedJob;
            if (job != null)
            {
                _manager.ResumeAsync(job);
            }
        }

        /// <summary>
        /// Retries a failed task. Completed chunks are still in the resume
        /// journal, so only the missing ones are downloaded again.
        /// </summary>
        private void Retry(object parameter)
        {
            var job = parameter as DownloadJob ?? _selectedJob;
            if (job == null || job.IsRunning)
            {
                return;
            }

            // Drop the stale error so the panel does not keep showing the
            // previous failure while the retry runs.
            job.HasError = false;
            job.ErrorText = string.Empty;
            _manager.ResumeAsync(job);
        }

        private async Task CancelAsync(object parameter)
        {
            DownloadJob job = parameter as DownloadJob ?? _selectedJob;
            if (job == null)
            {
                return;
            }

            bool confirmed = await AppDialog.ConfirmAsync(
                "取消下载",
                "确定取消下载 “" + job.DisplayName + "” 吗？已下载的文件会被删除。",
                "取消下载",
                "继续下载");

            if (!confirmed)
            {
                return;
            }

            _manager.Cancel(job);
        }

        private async Task DeleteAsync(object parameter)
        {
            DownloadJob job = parameter as DownloadJob ?? _selectedJob;
            if (job == null)
            {
                return;
            }

            bool confirmed = await AppDialog.ConfirmAsync(
                "删除游戏",
                "确定删除 “" + job.DisplayName + "” 的所有本地文件吗？此操作不可恢复。",
                "删除",
                "取消");

            if (!confirmed)
            {
                return;
            }

            _manager.DeleteGame(job);
        }

        private void OpenFolder(object parameter)
        {
            _manager.OpenFolder(parameter as DownloadJob ?? _selectedJob);
        }

        /// <summary>
        /// Drops the record of one finished task. The downloaded game files stay
        /// on disk; clearing the whole history means clearing the tasks one by one.
        /// </summary>
        private async Task ClearRecordAsync(object parameter)
        {
            DownloadJob job = parameter as DownloadJob ?? _selectedJob;
            if (job == null || job.IsRunning || job.IsPaused)
            {
                return;
            }

            bool confirmed = await AppDialog.ConfirmAsync(
                "清除下载记录",
                "确定清除 “" + job.DisplayName + "” 的下载记录吗？已下载的游戏文件不会被删除。",
                "清除",
                "取消");

            if (!confirmed)
            {
                return;
            }

            bool wasSelected = ReferenceEquals(_selectedJob, job);
            _manager.RemoveRecord(job);

            if (wasSelected)
            {
                SelectedJob = null;
            }

            RaiseSummaryProperties();
        }

        private void OnOpenJobRequested(object sender, DownloadJob job)
        {
            OpenJob(job);
        }

        private void ShowMoreFiles(object parameter)
        {
            DownloadJob job = parameter as DownloadJob ?? _selectedJob;
            if (job != null)
            {
                job.ShowMoreFiles();
            }
        }

        // ----------------- Change notifications ----------------- //

        private void OnJobsChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.NewItems != null)
            {
                foreach (DownloadJob job in e.NewItems)
                {
                    job.PropertyChanged += OnJobPropertyChanged;
                }
            }

            if (e.OldItems != null)
            {
                foreach (DownloadJob job in e.OldItems)
                {
                    job.PropertyChanged -= OnJobPropertyChanged;
                }
            }

            if (_selectedJob != null && !_manager.Jobs.Contains(_selectedJob))
            {
                SelectedJob = null;
            }

            RaiseSummaryProperties();
        }

        private void OnJobPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (string.Equals(e.PropertyName, nameof(DownloadJob.TotalBytes), StringComparison.Ordinal)
                || string.Equals(e.PropertyName, nameof(DownloadJob.DownloadedBytes), StringComparison.Ordinal)
                || string.Equals(e.PropertyName, nameof(DownloadJob.Status), StringComparison.Ordinal)
                || string.Equals(e.PropertyName, nameof(DownloadJob.IsRunning), StringComparison.Ordinal)
                || string.Equals(e.PropertyName, nameof(DownloadJob.IsPaused), StringComparison.Ordinal)
                || string.Equals(e.PropertyName, nameof(DownloadJob.IsCompleted), StringComparison.Ordinal))
            {
                RaiseSummaryProperties();
            }
        }

        private void RaiseSummaryProperties()
        {
            OnPropertyChanged(nameof(HasJobs));
            OnPropertyChanged(nameof(HasNoJobs));
            OnPropertyChanged(nameof(SummaryText));
            OnPropertyChanged(nameof(OverallProgress));
            OnPropertyChanged(nameof(OverallProgressText));
            OnPropertyChanged(nameof(OverallSizeText));
        }
    }
}
