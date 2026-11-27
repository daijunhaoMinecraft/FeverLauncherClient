using FeverLauncherClient.ViewModels;
using iNKORE.UI.WPF.Modern.Controls;

namespace FeverLauncherClient.Views
{
    /// <summary>
    /// Chooses how a desktop shortcut starts its game: with the launcher UI
    /// (which closes itself after the launch) or headless (no UI at all).
    /// The shortcut file itself is created by the caller once this dialog is
    /// confirmed.
    /// </summary>
    public partial class CreateShortcutDialog : ContentDialog
    {
        public CreateShortcutDialog(int appId, string title)
        {
            InitializeComponent();

            ViewModel = new CreateShortcutViewModel(appId, title);
            DataContext = ViewModel;
        }

        public CreateShortcutViewModel ViewModel { get; }
    }
}
