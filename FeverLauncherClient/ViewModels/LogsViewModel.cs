using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using FeverLauncherClient.Common;
using FeverLauncherClient.Services;
using Microsoft.Win32;

namespace FeverLauncherClient.ViewModels
{
    /// <summary>
    /// Backs the log page: mirrors <see cref="Log"/> into an observable list
    /// (batched on the UI thread) and filters it by level, source and keywords.
    /// </summary>
    public sealed class LogsViewModel : ObservableObject
    {
        public const string AllSources = "全部来源";

        private readonly ConcurrentQueue<LogEntry> _pending = new ConcurrentQueue<LogEntry>();
        private readonly ListCollectionView _view;
        private readonly DispatcherTimer _flushTimer;

        private string _searchText = string.Empty;
        private string[] _terms = new string[0];
        private string _selectedSource = AllSources;
        private bool _matchCase;
        private bool _autoScroll = true;
        private bool _showTrace;
        private bool _showDebug = true;
        private bool _showInfo = true;
        private bool _showWarning = true;
        private bool _showError = true;
        private bool _clearRequested;

        private int _traceCount;
        private int _debugCount;
        private int _infoCount;
        private int _warningCount;
        private int _errorCount;
        private int _visibleCount;

        public LogsViewModel()
        {
            Entries = new ObservableCollection<LogEntry>();
            Sources = new ObservableCollection<string> { AllSources };

            foreach (LogEntry entry in Log.Snapshot())
            {
                Entries.Add(entry);
                AddSource(entry.Source);
            }

            _view = new ListCollectionView(Entries) { Filter = FilterEntry };

            ClearCommand = new RelayCommand(Log.ClearBuffer);
            CopyVisibleCommand = new RelayCommand(CopyVisible);
            ExportCommand = new RelayCommand(Export);
            OpenLogFolderCommand = new RelayCommand(OpenLogFolder);
            ResetFiltersCommand = new RelayCommand(ResetFilters);

            Log.EntryAdded += OnEntryAdded;
            Log.Cleared += OnLogCleared;

            _flushTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(200),
                DispatcherPriority.Background,
                OnFlushTick,
                Dispatcher.CurrentDispatcher);

            Recount();
        }

        /// <summary>Raised after new visible entries were appended (UI thread).</summary>
        public event EventHandler EntriesAppended;

        public ObservableCollection<LogEntry> Entries { get; }

        public ICollectionView EntriesView
        {
            get { return _view; }
        }

        public ObservableCollection<string> Sources { get; }

        public ICommand ClearCommand { get; }

        public ICommand CopyVisibleCommand { get; }

        public ICommand ExportCommand { get; }

        public ICommand OpenLogFolderCommand { get; }

        public ICommand ResetFiltersCommand { get; }

        public string LogFilePath
        {
            get { return Log.CurrentLogFile; }
        }

        public string SearchText
        {
            get { return _searchText; }
            set
            {
                if (SetProperty(ref _searchText, value ?? string.Empty))
                {
                    _terms = _searchText.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    RefreshView();
                }
            }
        }

        public string SelectedSource
        {
            get { return _selectedSource; }
            set
            {
                if (SetProperty(ref _selectedSource, string.IsNullOrEmpty(value) ? AllSources : value))
                {
                    RefreshView();
                }
            }
        }

        public bool MatchCase
        {
            get { return _matchCase; }
            set { if (SetProperty(ref _matchCase, value)) RefreshView(); }
        }

        public bool AutoScroll
        {
            get { return _autoScroll; }
            set { SetProperty(ref _autoScroll, value); }
        }

        public bool ShowTrace
        {
            get { return _showTrace; }
            set { if (SetProperty(ref _showTrace, value)) RefreshView(); }
        }

        public bool ShowDebug
        {
            get { return _showDebug; }
            set { if (SetProperty(ref _showDebug, value)) RefreshView(); }
        }

        public bool ShowInfo
        {
            get { return _showInfo; }
            set { if (SetProperty(ref _showInfo, value)) RefreshView(); }
        }

        public bool ShowWarning
        {
            get { return _showWarning; }
            set { if (SetProperty(ref _showWarning, value)) RefreshView(); }
        }

        /// <summary>Covers both Error and Fatal.</summary>
        public bool ShowError
        {
            get { return _showError; }
            set { if (SetProperty(ref _showError, value)) RefreshView(); }
        }

        public int TraceCount
        {
            get { return _traceCount; }
            private set { SetProperty(ref _traceCount, value); }
        }

        public int DebugCount
        {
            get { return _debugCount; }
            private set { SetProperty(ref _debugCount, value); }
        }

        public int InfoCount
        {
            get { return _infoCount; }
            private set { SetProperty(ref _infoCount, value); }
        }

        public int WarningCount
        {
            get { return _warningCount; }
            private set { SetProperty(ref _warningCount, value); }
        }

        public int ErrorCount
        {
            get { return _errorCount; }
            private set { SetProperty(ref _errorCount, value); }
        }

        public int VisibleCount
        {
            get { return _visibleCount; }
            private set
            {
                if (SetProperty(ref _visibleCount, value))
                {
                    OnPropertyChanged(nameof(HasNoVisibleEntries));
                }
            }
        }

        public bool HasNoVisibleEntries
        {
            get { return _visibleCount == 0; }
        }

        public string SummaryText
        {
            get
            {
                return "共 " + Entries.Count + " 条，显示 " + VisibleCount + " 条 · 错误 " + ErrorCount
                    + " · 警告 " + WarningCount + " · 最多保留最近 " + Log.MaxBufferedEntries + " 条";
            }
        }

        public IEnumerable<LogEntry> VisibleEntries
        {
            get { return _view.Cast<LogEntry>(); }
        }

        private void OnEntryAdded(object sender, LogEntry entry)
        {
            _pending.Enqueue(entry);
        }

        private void OnLogCleared(object sender, EventArgs e)
        {
            _clearRequested = true;
        }

        private void OnFlushTick(object sender, EventArgs e)
        {
            bool changed = false;

            if (_clearRequested)
            {
                _clearRequested = false;
                LogEntry ignored;
                while (_pending.TryDequeue(out ignored))
                {
                }

                Entries.Clear();
                changed = true;
            }

            bool appendedVisible = false;
            LogEntry entry;
            while (_pending.TryDequeue(out entry))
            {
                Entries.Add(entry);
                AddSource(entry.Source);
                appendedVisible |= FilterEntry(entry);
                changed = true;
            }

            while (Entries.Count > Log.MaxBufferedEntries)
            {
                Entries.RemoveAt(0);
            }

            if (!changed)
            {
                return;
            }

            Recount();
            if (appendedVisible)
            {
                EntriesAppended?.Invoke(this, EventArgs.Empty);
            }
        }

        private bool FilterEntry(object item)
        {
            var entry = item as LogEntry;
            if (entry == null || !IsLevelVisible(entry.Level))
            {
                return false;
            }

            if (!string.Equals(_selectedSource, AllSources, StringComparison.Ordinal)
                && !string.Equals(entry.Source, _selectedSource, StringComparison.Ordinal))
            {
                return false;
            }

            if (_terms.Length == 0)
            {
                return true;
            }

            StringComparison comparison = _matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            string exceptionText = entry.ExceptionText;
            foreach (string term in _terms)
            {
                bool hit = entry.Message.IndexOf(term, comparison) >= 0
                    || entry.Source.IndexOf(term, comparison) >= 0
                    || entry.LevelText.IndexOf(term, comparison) >= 0
                    || (exceptionText != null && exceptionText.IndexOf(term, comparison) >= 0);
                if (!hit)
                {
                    return false;
                }
            }

            return true;
        }

        private bool IsLevelVisible(LogLevel level)
        {
            switch (level)
            {
                case LogLevel.Trace: return _showTrace;
                case LogLevel.Debug: return _showDebug;
                case LogLevel.Info: return _showInfo;
                case LogLevel.Warning: return _showWarning;
                default: return _showError;
            }
        }

        private void RefreshView()
        {
            _view.Refresh();
            Recount();
        }

        private void Recount()
        {
            int trace = 0, debug = 0, info = 0, warning = 0, error = 0;
            foreach (LogEntry entry in Entries)
            {
                switch (entry.Level)
                {
                    case LogLevel.Trace: trace++; break;
                    case LogLevel.Debug: debug++; break;
                    case LogLevel.Info: info++; break;
                    case LogLevel.Warning: warning++; break;
                    default: error++; break;
                }
            }

            TraceCount = trace;
            DebugCount = debug;
            InfoCount = info;
            WarningCount = warning;
            ErrorCount = error;
            VisibleCount = _view.Count;
            OnPropertyChanged(nameof(SummaryText));
        }

        private void AddSource(string source)
        {
            if (Sources.Contains(source))
            {
                return;
            }

            int index = 1;
            while (index < Sources.Count && string.Compare(Sources[index], source, StringComparison.OrdinalIgnoreCase) < 0)
            {
                index++;
            }

            Sources.Insert(index, source);
        }

        private void ResetFilters()
        {
            _searchText = string.Empty;
            _terms = new string[0];
            _selectedSource = AllSources;
            _matchCase = false;
            _showTrace = false;
            _showDebug = true;
            _showInfo = true;
            _showWarning = true;
            _showError = true;

            OnPropertyChanged(nameof(SearchText));
            OnPropertyChanged(nameof(SelectedSource));
            OnPropertyChanged(nameof(MatchCase));
            OnPropertyChanged(nameof(ShowTrace));
            OnPropertyChanged(nameof(ShowDebug));
            OnPropertyChanged(nameof(ShowInfo));
            OnPropertyChanged(nameof(ShowWarning));
            OnPropertyChanged(nameof(ShowError));
            RefreshView();
        }

        public static string FormatEntries(IEnumerable<LogEntry> entries)
        {
            var builder = new StringBuilder();
            foreach (LogEntry entry in entries)
            {
                builder.AppendLine(entry.ToLine());
            }

            return builder.ToString();
        }

        public static bool TrySetClipboard(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Logs", "复制到剪贴板失败", ex);
                return false;
            }
        }

        private void CopyVisible()
        {
            TrySetClipboard(FormatEntries(VisibleEntries));
        }

        private void Export()
        {
            var dialog = new SaveFileDialog
            {
                Title = "导出日志",
                Filter = "日志文件 (*.log)|*.log|文本文件 (*.txt)|*.txt",
                FileName = "FeverLauncher-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log"
            };

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            try
            {
                File.WriteAllText(dialog.FileName, FormatEntries(VisibleEntries), new UTF8Encoding(false));
                Log.Info("Logs", "已导出 " + VisibleCount + " 条日志到 " + dialog.FileName);
            }
            catch (Exception ex)
            {
                Log.Error("Logs", "导出日志失败", ex);
            }
        }

        private void OpenLogFolder()
        {
            try
            {
                Directory.CreateDirectory(Log.LogDirectory);
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + Log.LogDirectory + "\"")
                    {
                        UseShellExecute = true
                    });
            }
            catch (Exception ex)
            {
                Log.Error("Logs", "打开日志文件夹失败", ex);
            }
        }
    }
}
