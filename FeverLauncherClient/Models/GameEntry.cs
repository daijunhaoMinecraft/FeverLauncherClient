using FeverLauncherClient.Common;

namespace FeverLauncherClient.Models
{
    public sealed class GameEntry : ObservableObject
    {
        private string _statusText;
        private bool _isInstalled;

        public GameEntry(string name, string version, string description, string statusText, bool isInstalled)
        {
            Name = name;
            Version = version;
            Description = description;
            _statusText = statusText;
            _isInstalled = isInstalled;
        }

        public string Name { get; }

        public string Version { get; }

        public string Description { get; }

        public string StatusText
        {
            get { return _statusText; }
            set { SetProperty(ref _statusText, value); }
        }

        public bool IsInstalled
        {
            get { return _isInstalled; }
            set
            {
                if (SetProperty(ref _isInstalled, value))
                {
                    OnPropertyChanged(nameof(ActionText));
                }
            }
        }

        public string ActionText
        {
            get { return _isInstalled ? "启动" : "安装"; }
        }
    }
}
