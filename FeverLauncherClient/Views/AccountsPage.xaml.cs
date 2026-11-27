using System.Windows;
using System.Windows.Controls;
using FeverLauncherClient.ViewModels;

namespace FeverLauncherClient.Views
{
    public partial class AccountsPage : UserControl
    {
        private readonly AccountsViewModel _viewModel;

        public AccountsPage()
        {
            InitializeComponent();

            _viewModel = new AccountsViewModel();
            DataContext = _viewModel;
            _viewModel.LoginPanelOpened += OnLoginPanelOpened;
        }

        private void OnLoginPanelOpened(object sender, System.EventArgs e)
        {
            PasswordInput.Clear();
        }

        private void OnPasswordChanged(object sender, RoutedEventArgs e)
        {
            var box = sender as PasswordBox;
            if (box != null)
            {
                _viewModel.Password = box.Password;
            }
        }
    }
}
