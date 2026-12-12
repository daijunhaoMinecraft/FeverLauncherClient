using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FeverLauncherClient.Common;

namespace FeverLauncherClient.Models
{
    /// <summary>State of one stage of the launch pipeline.</summary>
    public enum LaunchStageStatus
    {
        Pending,
        Current,
        Completed,
        Failed
    }

    /// <summary>One row of the launch dialog.</summary>
    public sealed class LaunchStage : ObservableObject
    {
        private LaunchStageStatus _status;
        private string _detail;

        public LaunchStage(string stageName)
        {
            StageName = stageName;
            _detail = string.Empty;
        }

        public string StageName { get; private set; }

        public string Detail
        {
            get { return _detail; }
            set { SetProperty(ref _detail, value ?? string.Empty); }
        }

        public LaunchStageStatus Status
        {
            get { return _status; }
            set
            {
                if (SetProperty(ref _status, value))
                {
                    OnPropertyChanged(nameof(Icon));
                    OnPropertyChanged(nameof(IsCurrent));
                    OnPropertyChanged(nameof(IsFailed));
                    OnPropertyChanged(nameof(IsCompleted));
                }
            }
        }

        /// <summary>Text icon shown in front of the stage name.</summary>
        public string Icon
        {
            get
            {
                switch (_status)
                {
                    case LaunchStageStatus.Current:
                        return "◉";
                    case LaunchStageStatus.Completed:
                        return "✔";
                    case LaunchStageStatus.Failed:
                        return "✖";
                    default:
                        return "○";
                }
            }
        }

        public bool IsCurrent
        {
            get { return _status == LaunchStageStatus.Current; }
        }

        public bool IsCompleted
        {
            get { return _status == LaunchStageStatus.Completed; }
        }

        public bool IsFailed
        {
            get { return _status == LaunchStageStatus.Failed; }
        }
    }

    /// <summary>Progress notification sent by <see cref="Services.GameLaunchService"/>.</summary>
    public sealed class LaunchStageUpdate
    {
        public string StageName { get; set; }

        public LaunchStageStatus Status { get; set; }

        public string Detail { get; set; }

        /// <summary>0-100 for the stage progress bar, or a negative value for none.</summary>
        public double Progress { get; set; } = -1;

        /// <summary>Lines to append to the detail list (problems, update info...).</summary>
        public List<string> Details { get; set; }

        /// <summary>Key of one detail line that is updated in place (file progress).</summary>
        public string DetailKey { get; set; }

        /// <summary>New text of the detail line identified by <see cref="DetailKey"/>.</summary>
        public string DetailLine { get; set; }
    }

    /// <summary>Executable + parameters returned by /app/v1/game_library/app/startup.</summary>
    public sealed class GameStartupInfo
    {
        public int AppId { get; set; }

        public string StartupPath { get; set; }

        public string StartupParams { get; set; }

        public string MacStartupPath { get; set; }

        public string GameId { get; set; }

        public long TickRecordId { get; set; }
    }

    /// <summary>Result of checking the installed files of one game.</summary>
    public sealed class IntegrityVerificationResult
    {
        public IntegrityVerificationResult()
        {
            Problems = new List<string>();
            ProblemNames = new List<string>();
        }

        public int TotalFiles { get; set; }

        /// <summary>False for installer games that have no per-file manifest.</summary>
        public bool IsSupported { get; set; } = true;

        public int MissingFiles { get; set; }

        public int CorruptedFiles { get; set; }

        public string FirstProblem { get; set; }

        /// <summary>First few problem files, shown in the launch dialog.</summary>
        public List<string> Problems { get; private set; }

        /// <summary>Raw manifest names of the missing / corrupted files.</summary>
        public List<string> ProblemNames { get; private set; }

        public int ProblemFiles
        {
            get { return MissingFiles + CorruptedFiles; }
        }

        public bool IsHealthy
        {
            get { return ProblemFiles == 0; }
        }
    }

    /// <summary>What the launch pipeline did.</summary>
    public sealed class LaunchResult
    {
        public bool Succeeded { get; set; }

        public int ProcessId { get; set; }

        public string Message { get; set; }

        /// <summary>
        /// Completes when the launched game process exits. The shortcuts keep
        /// the launcher process alive while it runs so the game can still ask
        /// for its login ticket. Null when no process was started.
        /// </summary>
        public Task Session { get; set; }
    }
}
