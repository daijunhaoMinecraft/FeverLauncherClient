using FeverLauncherClient.Common;

namespace FeverLauncherClient.Models
{
    public sealed class DownloadTask : ObservableObject
    {
        private string _status;
        private double _progress;
        private string _speed;
        private bool _isPaused;
        private bool _hasFailed;

        public DownloadTask(string name, string version, string status, double progress, string speed)
        {
            Name = name;
            Version = version;
            _status = status;
            _progress = progress;
            _speed = speed;
        }

        public string Name { get; }

        public string Version { get; }

        public string Status
        {
            get { return _status; }
            set
            {
                if (SetProperty(ref _status, value))
                {
                    OnPropertyChanged(nameof(IsCompleted));
                    OnPropertyChanged(nameof(ActionText));
                }
            }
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

        public string Speed
        {
            get { return _speed; }
            set { SetProperty(ref _speed, value); }
        }

        public bool IsPaused
        {
            get { return _isPaused; }
            set
            {
                if (SetProperty(ref _isPaused, value))
                {
                    OnPropertyChanged(nameof(ActionText));
                }
            }
        }

        public bool HasFailed
        {
            get { return _hasFailed; }
            set { SetProperty(ref _hasFailed, value); }
        }

        public bool IsCompleted
        {
            get { return _progress >= 100; }
        }

        public string ProgressText
        {
            get { return _progress.ToString("0") + "%"; }
        }

        public string ActionText
        {
            get { return _isPaused ? "继续" : "暂停"; }
        }
    }
}
