using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FeverLauncherClient.Services;
using FeverLauncherClient.ViewModels;

namespace FeverLauncherClient.Views
{
    public partial class LogsPage : UserControl
    {
        private readonly LogsViewModel _viewModel;

        public LogsPage()
        {
            InitializeComponent();

            _viewModel = new LogsViewModel();
            DataContext = _viewModel;

            _viewModel.EntriesAppended += OnEntriesAppended;
            LogList.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, OnCopyCommand));
            Loaded += (sender, e) => ScrollToEnd();
        }

        public LogsViewModel ViewModel
        {
            get { return _viewModel; }
        }

        private void OnEntriesAppended(object sender, EventArgs e)
        {
            if (_viewModel.AutoScroll && IsVisible)
            {
                ScrollToEnd();
            }
        }

        private void ScrollToEnd()
        {
            int count = LogList.Items.Count;
            if (count > 0)
            {
                LogList.ScrollIntoView(LogList.Items[count - 1]);
            }
        }

        private void CopySelected()
        {
            var selected = LogList.SelectedItems.OfType<LogEntry>().OrderBy(entry => entry.Id);
            LogsViewModel.TrySetClipboard(LogsViewModel.FormatEntries(selected));
        }

        private void OnCopyCommand(object sender, ExecutedRoutedEventArgs e)
        {
            CopySelected();
            e.Handled = true;
        }

        private void OnCopySelectedClick(object sender, RoutedEventArgs e)
        {
            CopySelected();
        }

        private void OnCopyEntryClick(object sender, RoutedEventArgs e)
        {
            var entry = (sender as FrameworkElement)?.DataContext as LogEntry;
            if (entry != null)
            {
                LogsViewModel.TrySetClipboard(entry.ToLine());
            }
        }

        private void OnFilterSourceClick(object sender, RoutedEventArgs e)
        {
            var entry = (sender as FrameworkElement)?.DataContext as LogEntry;
            if (entry != null)
            {
                _viewModel.SelectedSource = entry.Source;
            }
        }
    }
}
