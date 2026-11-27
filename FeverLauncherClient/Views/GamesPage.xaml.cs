using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FeverLauncherClient.Models;
using FeverLauncherClient.Services;
using FeverLauncherClient.ViewModels;

namespace FeverLauncherClient.Views
{
    /// <summary>
    /// Online game list. Each load signs the current account in again through
    /// the launcher web gateway before reading the store hot list.
    /// </summary>
    public partial class GamesPage : UserControl
    {
        private readonly GamesViewModel _viewModel;
        private bool _isClearingSelection;

        public GamesPage(INavigationService navigation)
        {
            InitializeComponent();

            _viewModel = new GamesViewModel(navigation);
            DataContext = _viewModel;

            Loaded += OnLoaded;
            PreviewKeyDown += OnPreviewKeyDown;
        }

        public GamesViewModel ViewModel
        {
            get { return _viewModel; }
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                await _viewModel.EnsureLoadedAsync();
            }
            catch (System.Exception)
            {
                // The view model reports failures through its own state.
            }
        }

        private void OnGameSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isClearingSelection)
            {
                return;
            }

            var list = sender as ListView;
            if (list == null || e.AddedItems.Count == 0)
            {
                return;
            }

            var item = e.AddedItems[0] as GameStoreItem;

            // Clear the selection so the same card can be clicked again later.
            _isClearingSelection = true;
            try
            {
                list.SelectedItem = null;
            }
            finally
            {
                _isClearingSelection = false;
            }

            if (item != null)
            {
                _viewModel.OpenDetailCommand.Execute(item);
            }
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _viewModel.IsDetailOpen)
            {
                _viewModel.CloseDetailCommand.Execute(null);
                e.Handled = true;
            }
        }
    }
}
