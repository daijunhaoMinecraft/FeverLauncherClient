using System.Windows.Controls;
using FeverLauncherClient.ViewModels;

namespace FeverLauncherClient.Views
{
    public partial class SettingsPage : UserControl
    {
        public SettingsPage()
        {
            InitializeComponent();
            DataContext = new SettingsViewModel();
        }
    }
}
