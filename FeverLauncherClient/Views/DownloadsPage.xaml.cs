using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FeverLauncherClient.Common;
using FeverLauncherClient.Models;
using FeverLauncherClient.Services;
using FeverLauncherClient.ViewModels;

namespace FeverLauncherClient.Views
{
    public partial class DownloadsPage : UserControl
    {
        private readonly DownloadsViewModel _viewModel;

        public DownloadsPage()
        {
            InitializeComponent();

            _viewModel = new DownloadsViewModel();
            DataContext = _viewModel;
        }

        public DownloadsViewModel ViewModel
        {
            get { return _viewModel; }
        }

        private void OnPageUnloaded(object sender, RoutedEventArgs e)
        {
            // Releasing the selected task collapses its expanded file list and
            // drops the bindings while the page is not visible.
            _viewModel.CloseDetail();
        }

        private void OnJobClick(object sender, MouseButtonEventArgs e)
        {
            var element = sender as FrameworkElement;
            if (element == null)
            {
                return;
            }

            var job = element.DataContext as DownloadJob;
            if (job == null)
            {
                return;
            }

            _viewModel.OpenJobCommand.Execute(job);
            e.Handled = true;
        }

        private async void OnImportClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new ImportGameDialog();
                Window owner = Window.GetWindow(this);

                if (owner != null)
                {
                    await dialog.ShowAsync(owner);
                }
                else
                {
                    await dialog.ShowAsync();
                }
            }
            catch (Exception ex)
            {
                await AppDialog.ShowMessageAsync("导入游戏", "导入游戏失败：" + ex.Message);
            }
        }

        private async void OnOpenDownloadFolderClick(object sender, RoutedEventArgs e)
        {
            try
            {
                string directory = SettingsStore.Instance.DownloadDirectory;
                System.IO.Directory.CreateDirectory(directory);

                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + directory + "\"")
                    {
                        UseShellExecute = true
                    });
            }
            catch (Exception ex)
            {
                await AppDialog.ShowMessageAsync("打开游戏文件夹", ex.Message);
            }
        }
    }
}
