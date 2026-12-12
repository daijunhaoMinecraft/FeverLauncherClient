using System;
using System.Threading;
using System.Threading.Tasks;
using FeverLauncherClient.ViewModels;
using iNKORE.UI.WPF.Modern.Controls;

namespace FeverLauncherClient.Views
{
    /// <summary>
    /// Modal dialog that shows the launch pipeline of one game: version check,
    /// file integrity check, startup parameters and the process start. The login
    /// ticket is created and handed over by <see cref="Services.TicketBroker"/>
    /// whenever the game asks for it.
    ///
    /// Closing the dialog while the pipeline runs cancels it, and the dialog
    /// stays open until the pipeline has actually stopped. This way cancelling
    /// never leaves version repairs or downloads running in the background.
    /// </summary>
    public partial class LaunchGameDialog : ContentDialog
    {
        private readonly LaunchGameViewModel _viewModel;
        private readonly CancellationTokenSource _cancellation = new CancellationTokenSource();

        private bool _started;
        private bool _finished;

        public LaunchGameDialog(int appId, string title)
        {
            InitializeComponent();

            _viewModel = new LaunchGameViewModel(appId, title);
            DataContext = _viewModel;

            Opened += OnOpened;
            Closing += OnClosing;
            Closed += OnClosed;
        }

        public LaunchGameViewModel ViewModel
        {
            get { return _viewModel; }
        }

        /// <summary>True as soon as the user asked to cancel the launch pipeline.</summary>
        public bool CancelRequested { get; private set; }

        private async void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
        {
            if (_started)
            {
                return;
            }

            _started = true;

            bool success;
            try
            {
                success = await _viewModel.StartAsync(_cancellation.Token);
            }
            catch (Exception)
            {
                success = false;
            }

            _finished = true;

            // The pipeline has stopped, so the dialog can close now.
            if (_cancellation.IsCancellationRequested)
            {
                HideQuietly();
                return;
            }

            if (!success)
            {
                // Keep the error visible; the user closes the dialog manually.
                return;
            }

            try
            {
                await Task.Delay(700);
                HideQuietly();
            }
            catch (Exception)
            {
                // The dialog may already be closed by the user.
            }
        }

        private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
        {
            if (_finished)
            {
                return;
            }

            if (_cancellation.IsCancellationRequested)
            {
                // Second close request while cancelling: let the dialog close
                // even if the pipeline is still winding down.
                args.Cancel = false;
                return;
            }

            // Keep the dialog on screen and show that the cancellation is being
            // processed; the pipeline stops before the dialog disappears.
            args.Cancel = true;
            CancelRequested = true;
            _viewModel.MarkCancelRequested();

            try
            {
                _cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The dialog is already closing.
            }
            catch (AggregateException)
            {
                // A cancellation callback failed; the pipeline still stops.
            }
        }

        private void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
        {
            if (!_finished)
            {
                // Fallback: the dialog was closed while the pipeline was still
                // running (for example the second close request), so make sure
                // the work stops too.
                CancelRequested = true;

                try
                {
                    _cancellation.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed.
                }
                catch (AggregateException)
                {
                    // A cancellation callback failed; the pipeline still stops.
                }
            }

            _viewModel.ClearDetails();

            if (_finished)
            {
                try
                {
                    _cancellation.Dispose();
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed.
                }
            }
        }

        private void HideQuietly()
        {
            try
            {
                Hide();
            }
            catch (Exception)
            {
                // The dialog is already gone.
            }
        }
    }
}
