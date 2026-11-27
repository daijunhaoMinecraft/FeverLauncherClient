using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using FeverLauncherClient.Models;
using FeverLauncherClient.Services;
using iNKORE.UI.WPF.Modern.Controls;

namespace FeverLauncherClient.Views
{
    /// <summary>
    /// Lists the games installed by the official FeverGames store and registers
    /// the selected ones as installed without downloading them again.
    /// </summary>
    public partial class ImportGameDialog : ContentDialog
    {
        public ImportGameDialog()
        {
            InitializeComponent();

            Candidates = new ObservableCollection<ImportCandidate>(
                GameMaintenanceService.Instance.DetectImportCandidates());

            DataContext = this;
            PrimaryButtonClick += OnPrimaryButtonClick;
        }

        public ObservableCollection<ImportCandidate> Candidates { get; }

        public bool HasCandidates
        {
            get { return Candidates.Count > 0; }
        }

        public bool HasNoCandidates
        {
            get { return Candidates.Count == 0; }
        }

        private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            var selected = Candidates.Where(candidate => candidate.IsSelected).ToList();
            if (selected.Count == 0)
            {
                args.Cancel = true;
                return;
            }

            GameMaintenanceService.Instance.ImportGames(selected);
        }
    }
}
