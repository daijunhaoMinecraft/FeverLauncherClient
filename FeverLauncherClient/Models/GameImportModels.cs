using FeverLauncherClient.Common;

namespace FeverLauncherClient.Models
{
    /// <summary>
    /// A game found in the official FeverGames store registry entries that can be
    /// imported into this launcher without downloading it again.
    /// </summary>
    public sealed class ImportCandidate : ObservableObject
    {
        private bool _isSelected;

        public ImportCandidate()
        {
            _isSelected = true;
        }

        public int AppId { get; set; }

        public string DisplayName { get; set; }

        /// <summary>Install directory the official launcher used.</summary>
        public string InstallPath { get; set; }

        /// <summary>Executable relative to <see cref="InstallPath"/>.</summary>
        public string StartupPath { get; set; }

        public string StartupParams { get; set; }

        public string VersionCode { get; set; }

        public bool IsSelected
        {
            get { return _isSelected; }
            set { SetProperty(ref _isSelected, value); }
        }

        public string DetailText
        {
            get
            {
                return (string.IsNullOrEmpty(StartupPath) ? "启动程序未知" : StartupPath)
                       + " · " + InstallPath;
            }
        }

        public string VersionText
        {
            get
            {
                return string.IsNullOrEmpty(VersionCode) ? "版本未知" : "版本 " + VersionCode;
            }
        }
    }
}
