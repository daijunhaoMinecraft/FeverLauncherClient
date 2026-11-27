using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FeverLauncherClient.Common;
using FeverLauncherClient.Models;
using FeverLauncherClient.Services;

namespace FeverLauncherClient.ViewModels
{
    /// <summary>State behind the launch dialog: stage list, progress and details.</summary>
    public sealed class LaunchGameViewModel : ObservableObject
    {
        /// <summary>Upper bound of detail rows, so a large repair can't grow unbounded.</summary>
        private const int MaxDetailLines = 300;

        private readonly int _appId;
        private readonly string _title;
        private readonly Dictionary<string, int> _detailIndices =
            new Dictionary<string, int>(StringComparer.Ordinal);

        private string _statusText;
        private string _progressText;
        private double _progressValue;
        private bool _showProgress;
        private bool _hasDetails;

        public LaunchGameViewModel(int appId, string title)
        {
            _appId = appId;
            _title = title;
            _statusText = "准备启动...";

            Stages = new ObservableCollection<LaunchStage>
            {
                new LaunchStage(GameLaunchService.StageVersion),
                new LaunchStage(GameLaunchService.StageIntegrity),
                new LaunchStage(GameLaunchService.StageStartup),
                new LaunchStage(GameLaunchService.StageStart),
                new LaunchStage(GameLaunchService.StageWaitLogin),
                new LaunchStage(GameLaunchService.StageCreateTicket),
                new LaunchStage(GameLaunchService.StageDeliverTicket)
            };

            Details = new ObservableCollection<string>();
        }

        public string Title
        {
            get { return _title; }
        }

        public ObservableCollection<LaunchStage> Stages { get; }

        /// <summary>Problem files / update notes shown under the stage list.</summary>
        public ObservableCollection<string> Details { get; }

        public string StatusText
        {
            get { return _statusText; }
            set { SetProperty(ref _statusText, value); }
        }

        public string ProgressText
        {
            get { return _progressText; }
            set { SetProperty(ref _progressText, value); }
        }

        public double ProgressValue
        {
            get { return _progressValue; }
            set { SetProperty(ref _progressValue, value); }
        }

        public bool ShowProgress
        {
            get { return _showProgress; }
            set { SetProperty(ref _showProgress, value); }
        }

        public bool HasDetails
        {
            get { return _hasDetails; }
            set { SetProperty(ref _hasDetails, value); }
        }

        public bool IsFinished { get; private set; }

        public bool Succeeded { get; private set; }

        /// <summary>True when the pipeline stopped because the user cancelled it.</summary>
        public bool WasCancelled { get; private set; }

        /// <summary>Result of the pipeline (null until it succeeded).</summary>
        public LaunchResult Result { get; private set; }

        /// <summary>Runs the pipeline and updates the stage list while it works.</summary>
        public async Task<bool> StartAsync(CancellationToken cancellationToken)
        {
            try
            {
                var progress = new Progress<LaunchStageUpdate>(ApplyUpdate);

                Result = await GameLaunchService.Instance
                    .LaunchAsync(_appId, _title, progress, cancellationToken)
                    .ConfigureAwait(true);

                Succeeded = true;
                StatusText = "启动完成，游戏正在运行。";
                ProgressValue = 100;
                ProgressText = "100%";
                return true;
            }
            catch (OperationCanceledException)
            {
                WasCancelled = true;
                StatusText = "已取消启动。";
                MarkRunningStageFailed();
                return false;
            }
            catch (Exception ex)
            {
                StatusText = ex.Message;
                MarkRunningStageFailed();
                return false;
            }
            finally
            {
                IsFinished = true;
                ShowProgress = false;
            }
        }

        private void ApplyUpdate(LaunchStageUpdate update)
        {
            if (update == null)
            {
                return;
            }

            LaunchStage stage = Stages.FirstOrDefault(s => s.StageName == update.StageName);
            if (stage != null)
            {
                stage.Status = update.Status;
                if (!string.IsNullOrEmpty(update.Detail))
                {
                    stage.Detail = update.Detail;
                }
            }

            if (!string.IsNullOrEmpty(update.Detail))
            {
                StatusText = update.Detail;
            }

            if (update.Progress >= 0)
            {
                ShowProgress = true;
                ProgressValue = Math.Max(0, Math.Min(100, update.Progress));
                ProgressText = ((int)ProgressValue).ToString() + "%";
            }
            else if (update.Status == LaunchStageStatus.Completed
                     || update.Status == LaunchStageStatus.Failed)
            {
                ShowProgress = false;
            }

            if (!string.IsNullOrEmpty(update.DetailKey) && update.DetailLine != null)
            {
                UpsertDetail(update.DetailKey, update.DetailLine);
            }

            if (update.Details != null && update.Details.Count > 0)
            {
                foreach (string line in update.Details)
                {
                    AddDetailLine(line);
                }
            }
        }

        /// <summary>
        /// Appends one detail row, stopping at <see cref="MaxDetailLines"/> so a
        /// repair of thousands of files cannot grow the list without bound.
        /// </summary>
        private void AddDetailLine(string line)
        {
            if (Details.Count >= MaxDetailLines)
            {
                return;
            }

            Details.Add(line);
            HasDetails = Details.Count > 0;
        }

        /// <summary>Adds a detail line or replaces the line for the same file.</summary>
        private void UpsertDetail(string key, string line)
        {
            int index;
            if (_detailIndices.TryGetValue(key, out index) && index >= 0 && index < Details.Count)
            {
                Details[index] = line;
            }
            else
            {
                if (Details.Count >= MaxDetailLines)
                {
                    return;
                }

                _detailIndices[key] = Details.Count;
                Details.Add(line);
            }

            HasDetails = Details.Count > 0;
        }

        /// <summary>Shows that the user cancelled and the pipeline is winding down.</summary>
        public void MarkCancelRequested()
        {
            StatusText = "正在取消启动，请稍候...";
            ShowProgress = false;
        }

        /// <summary>Drops the detail rows once the dialog is closed.</summary>
        public void ClearDetails()
        {
            Details.Clear();
            _detailIndices.Clear();
            HasDetails = false;
            ShowProgress = false;
        }

        private void MarkRunningStageFailed()
        {
            LaunchStage running = Stages.LastOrDefault(s => s.Status == LaunchStageStatus.Current)
                                  ?? Stages.LastOrDefault(s => s.Status == LaunchStageStatus.Pending);

            if (running != null)
            {
                running.Status = LaunchStageStatus.Failed;
            }
        }
    }
}
