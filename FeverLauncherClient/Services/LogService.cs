using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using FeverLauncherClient.Auth;

namespace FeverLauncherClient.Services
{
    public enum LogLevel
    {
        Trace = 0,
        Debug = 1,
        Info = 2,
        Warning = 3,
        Error = 4,
        Fatal = 5
    }

    /// <summary>One immutable log record.</summary>
    public sealed class LogEntry
    {
        private static long _sequence;

        public LogEntry(LogLevel level, string source, string message, Exception exception)
        {
            Id = Interlocked.Increment(ref _sequence);
            Timestamp = DateTime.Now;
            Level = level;
            Source = string.IsNullOrWhiteSpace(source) ? "App" : source.Trim();
            Message = message ?? string.Empty;
            Exception = exception;
            ThreadId = Thread.CurrentThread.ManagedThreadId;
        }

        public long Id { get; }

        public DateTime Timestamp { get; }

        public LogLevel Level { get; }

        public string Source { get; }

        public string Message { get; }

        public Exception Exception { get; }

        public int ThreadId { get; }

        public string TimeText
        {
            get { return Timestamp.ToString("HH:mm:ss.fff"); }
        }

        public string LevelText
        {
            get
            {
                switch (Level)
                {
                    case LogLevel.Trace: return "TRC";
                    case LogLevel.Debug: return "DBG";
                    case LogLevel.Info: return "INF";
                    case LogLevel.Warning: return "WRN";
                    case LogLevel.Error: return "ERR";
                    default: return "FTL";
                }
            }
        }

        public bool HasException
        {
            get { return Exception != null; }
        }

        public string ExceptionSummary
        {
            get { return Exception == null ? null : Exception.GetType().Name + ": " + Exception.Message; }
        }

        public string ExceptionText
        {
            get { return Exception == null ? null : Exception.ToString(); }
        }

        public string ToLine()
        {
            string line = Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff")
                + " [" + LevelText + "] [" + Source + "] (T" + ThreadId + ") " + Message;
            return Exception == null ? line : line + Environment.NewLine + Exception;
        }
    }

    /// <summary>
    /// Application wide logger. Thread safe; keeps the most recent entries in
    /// memory for the log page and appends every entry to a daily file under
    /// %LOCALAPPDATA%\FeverLauncher\logs.
    /// </summary>
    public static class Log
    {
        public const int MaxBufferedEntries = 5000;

        private const int RetentionDays = 14;

        private static readonly object Sync = new object();
        private static readonly Queue<LogEntry> Buffer = new Queue<LogEntry>();
        private static readonly BlockingCollection<LogEntry> FileQueue =
            new BlockingCollection<LogEntry>(new ConcurrentQueue<LogEntry>());

        private static Thread _writer;

#if DEBUG
        private static LogLevel _minimumLevel = LogLevel.Debug;
#else
        private static LogLevel _minimumLevel = LogLevel.Info;
#endif

        /// <summary>Raised on the logging thread for every accepted entry.</summary>
        public static event EventHandler<LogEntry> EntryAdded;

        /// <summary>Raised when the in-memory buffer is cleared.</summary>
        public static event EventHandler Cleared;

        public static LogLevel MinimumLevel
        {
            get { return _minimumLevel; }
            set { _minimumLevel = value; }
        }

        public static string LogDirectory
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    MpayOptions.AppDataFolderName,
                    "logs");
            }
        }

        public static string CurrentLogFile
        {
            get { return Path.Combine(LogDirectory, DateTime.Now.ToString("yyyy-MM-dd") + ".log"); }
        }

        /// <summary>Starts the file writer and removes expired log files. Safe to call more than once.</summary>
        public static void Initialize()
        {
            EnsureWriter();
            CleanupOldFiles();
        }

        public static void Trace(string source, string message)
        {
            Write(LogLevel.Trace, source, message, null);
        }

        public static void Debug(string source, string message)
        {
            Write(LogLevel.Debug, source, message, null);
        }

        public static void Info(string source, string message)
        {
            Write(LogLevel.Info, source, message, null);
        }

        public static void Warn(string source, string message, Exception exception = null)
        {
            Write(LogLevel.Warning, source, message, exception);
        }

        public static void Error(string source, string message, Exception exception = null)
        {
            Write(LogLevel.Error, source, message, exception);
        }

        public static void Fatal(string source, string message, Exception exception = null)
        {
            Write(LogLevel.Fatal, source, message, exception);
        }

        public static void Write(LogLevel level, string source, string message, Exception exception)
        {
            if (level < _minimumLevel)
            {
                return;
            }

            var entry = new LogEntry(level, source, message, exception);

            lock (Sync)
            {
                Buffer.Enqueue(entry);
                while (Buffer.Count > MaxBufferedEntries)
                {
                    Buffer.Dequeue();
                }
            }

            System.Diagnostics.Debug.WriteLine(entry.ToLine());

            EnsureWriter();
            if (!FileQueue.IsAddingCompleted)
            {
                try
                {
                    FileQueue.TryAdd(entry);
                }
                catch (InvalidOperationException)
                {
                    // Shutting down; the entry is still in memory.
                }
            }

            EventHandler<LogEntry> handler = EntryAdded;
            if (handler != null)
            {
                try
                {
                    handler(null, entry);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("[Log] 日志订阅者异常: " + ex.Message);
                }
            }
        }

        /// <summary>Returns a copy of the buffered entries, oldest first.</summary>
        public static LogEntry[] Snapshot()
        {
            lock (Sync)
            {
                return Buffer.ToArray();
            }
        }

        /// <summary>Clears the in-memory entries; log files are kept.</summary>
        public static void ClearBuffer()
        {
            lock (Sync)
            {
                Buffer.Clear();
            }

            Cleared?.Invoke(null, EventArgs.Empty);
        }

        /// <summary>Flushes pending entries to disk. Call once on exit.</summary>
        public static void Shutdown()
        {
            Thread writer;
            lock (Sync)
            {
                writer = _writer;
                if (!FileQueue.IsAddingCompleted)
                {
                    FileQueue.CompleteAdding();
                }
            }

            if (writer != null)
            {
                writer.Join(TimeSpan.FromSeconds(2));
            }
        }

        private static void EnsureWriter()
        {
            if (_writer != null)
            {
                return;
            }

            lock (Sync)
            {
                if (_writer != null || FileQueue.IsAddingCompleted)
                {
                    return;
                }

                _writer = new Thread(WriterLoop)
                {
                    IsBackground = true,
                    Name = "FeverLauncher.LogWriter"
                };
                _writer.Start();
            }
        }

        private static void WriterLoop()
        {
            StreamWriter writer = null;
            string currentPath = null;
            try
            {
                foreach (LogEntry entry in FileQueue.GetConsumingEnumerable())
                {
                    try
                    {
                        string path = Path.Combine(LogDirectory, entry.Timestamp.ToString("yyyy-MM-dd") + ".log");
                        if (writer == null || !string.Equals(path, currentPath, StringComparison.OrdinalIgnoreCase))
                        {
                            if (writer != null)
                            {
                                writer.Dispose();
                            }

                            Directory.CreateDirectory(LogDirectory);
                            var stream = new FileStream(path, FileMode.Append, FileAccess.Write,
                                FileShare.ReadWrite | FileShare.Delete);
                            writer = new StreamWriter(stream, new UTF8Encoding(false));
                            currentPath = path;
                        }

                        writer.WriteLine(entry.ToLine());
                        if (FileQueue.Count == 0)
                        {
                            writer.Flush();
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine("[Log] 写入日志文件失败: " + ex.Message);
                        if (writer != null)
                        {
                            try { writer.Dispose(); } catch { }
                        }

                        writer = null;
                        currentPath = null;
                    }
                }
            }
            finally
            {
                if (writer != null)
                {
                    try { writer.Dispose(); } catch { }
                }
            }
        }

        private static void CleanupOldFiles()
        {
            try
            {
                if (!Directory.Exists(LogDirectory))
                {
                    return;
                }

                DateTime threshold = DateTime.Now.AddDays(-RetentionDays);
                foreach (string file in Directory.GetFiles(LogDirectory, "*.log"))
                {
                    if (File.GetLastWriteTime(file) < threshold)
                    {
                        File.Delete(file);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[Log] 清理旧日志失败: " + ex.Message);
            }
        }
    }
}
