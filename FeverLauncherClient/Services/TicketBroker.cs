using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using FeverLauncherClient.Models;

namespace FeverLauncherClient.Services
{
    /// <summary>
    /// Keeps the store login channel ("LHMW_FG_Main") open for the whole life of
    /// the launcher process and answers every login ticket request of a game.
    ///
    /// The channel is not tied to the launch pipeline anymore: a game that was
    /// started straight from its own executable also finds the channel, asks for
    /// its ticket, and the broker creates the mpay ticket for the signed-in
    /// account and hands it over. Every request and hand-over is written to the
    /// log (without the ticket itself).
    /// </summary>
    public sealed class TicketBroker : IDisposable
    {
        /// <summary>bill_pid sent to mpay when no launch recorded a game id.</summary>
        public const string DefaultBillPid = "x19";

        /// <summary>How often the request pump wakes up to look for a shutdown.</summary>
        private static readonly TimeSpan IdleSlice = TimeSpan.FromSeconds(2);

        /// <summary>A ticket older than this is recreated before it is sent again.</summary>
        private static readonly TimeSpan TicketLifetime = TimeSpan.FromMinutes(2);

        private static readonly Lazy<TicketBroker> LazyInstance =
            new Lazy<TicketBroker>(() => new TicketBroker());

        private readonly object _gate = new object();
        private readonly HashSet<int> _launchedProcesses = new HashSet<int>();
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private readonly SemaphoreSlim _ticketGate = new SemaphoreSlim(1, 1);

        private TicketBridge _bridge;
        private Task _pump;
        private string _billPid;
        private string _ticket;
        private string _ticketAccountId;
        private string _ticketBillPid;
        private DateTime _ticketCreatedUtc;
        private volatile bool _disposed;

        private TicketBroker()
        {
        }

        public static TicketBroker Instance
        {
            get { return LazyInstance.Value; }
        }

        /// <summary>True while the login channel accepts requests.</summary>
        public bool IsServing
        {
            get
            {
                lock (_gate)
                {
                    return _bridge != null;
                }
            }
        }

        /// <summary>
        /// Opens the login channel once. Safe to call from any thread; later
        /// calls just return when the channel already runs.
        /// </summary>
        public void EnsureStarted()
        {
            lock (_gate)
            {
                if (_bridge != null)
                {
                    return;
                }

                if (_disposed)
                {
                    throw new GameLaunchException("登录票据通道已关闭，请重新启动启动器。");
                }

                var bridge = new TicketBridge();
                bridge.Start();

                _bridge = bridge;
                _pump = Task.Run(() => PumpAsync(bridge));

                Log.Info("Ticket", "登录票据通道已开启，游戏请求登录时会自动创建并传递票据");
            }
        }

        /// <summary>
        /// Remembers the game id a launch reported, so tickets created for that
        /// game use the same bill_pid as the store launcher does.
        /// </summary>
        public void NoteBillPid(string billPid)
        {
            if (string.IsNullOrWhiteSpace(billPid))
            {
                return;
            }

            lock (_gate)
            {
                _billPid = billPid.Trim();
            }
        }

        /// <summary>Remembers a process the launcher started itself.</summary>
        public void NoteLaunchedProcess(int processId)
        {
            if (processId <= 0)
            {
                return;
            }

            lock (_gate)
            {
                _launchedProcesses.Add(processId);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            TicketBridge bridge;
            lock (_gate)
            {
                bridge = _bridge;
                _bridge = null;
            }

            try
            {
                _shutdown.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already shutting down.
            }

            if (bridge != null)
            {
                bridge.Dispose();
            }

            Task pump = _pump;
            if (pump != null)
            {
                try
                {
                    pump.Wait(TimeSpan.FromSeconds(2));
                }
                catch (Exception)
                {
                    // The pump is a background task; a failure changes nothing.
                }
            }

            Log.Debug("Ticket", "登录票据通道已关闭");
        }

        // ----------------- Request pump ----------------- //

        private async Task PumpAsync(TicketBridge bridge)
        {
            while (!_shutdown.IsCancellationRequested)
            {
                TicketRequestEventArgs request;
                try
                {
                    request = await bridge
                        .WaitForRequestAsync(IdleSlice, _shutdown.Token)
                        .ConfigureAwait(false);
                }
                catch (Exception)
                {
                    break;
                }

                if (request == null)
                {
                    continue;
                }

                try
                {
                    await AnswerRequestAsync(bridge, request).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Error("Ticket", "自动应答游戏登录请求失败", ex);
                }
            }
        }

        /// <summary>Creates the ticket for one request and hands it to the game.</summary>
        private async Task AnswerRequestAsync(TicketBridge bridge, TicketRequestEventArgs request)
        {
            int processId = TicketBridge.GetSenderProcessId(request.SenderHandle);

            bool launchedByLauncher;
            lock (_gate)
            {
                launchedByLauncher = processId > 0 && _launchedProcesses.Contains(processId);
            }

            string sourceText = launchedByLauncher
                ? "由启动器启动"
                : "未通过启动器启动的游戏";

            Log.Info("Ticket", "检测到" + sourceText + "请求登录票据"
                + "（PID " + (processId > 0 ? processId.ToString() : "未知")
                + "，进程 " + DescribeProcess(processId)
                + "，序号 " + request.Sequence + "）");

            LauncherAccount account = AccountStore.Instance.CurrentAccount;
            if (account == null)
            {
                Log.Warn("Ticket", "当前没有登录的账号，无法自动创建登录票据");
                return;
            }

            string ticket;
            try
            {
                ticket = await GetOrCreateTicketAsync(account).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Error("Ticket", "自动创建登录票据失败", ex);
                return;
            }

            // The created ticket is sent right away; the game only needs it once
            // per login, and a fresh one is created when it asks again later.
            bool sent = request.Respond(ticket);
            if (sent)
            {
                Log.Info("Ticket", "登录票据已自动传递"
                    + "（" + sourceText + "，PID " + (processId > 0 ? processId.ToString() : "未知")
                    + "，序号 " + request.Sequence + "，长度 " + ticket.Length + "）");
            }
            else
            {
                Log.Warn("Ticket", "登录票据传递失败，游戏窗口可能已关闭"
                    + "（PID " + (processId > 0 ? processId.ToString() : "未知") + "）");
            }
        }

        /// <summary>
        /// Returns a cached ticket while it is fresh and belongs to the current
        /// account, otherwise creates a new one.
        /// </summary>
        private async Task<string> GetOrCreateTicketAsync(LauncherAccount account)
        {
            string billPid;
            lock (_gate)
            {
                billPid = string.IsNullOrEmpty(_billPid) ? DefaultBillPid : _billPid;
            }

            await _ticketGate.WaitAsync().ConfigureAwait(false);
            try
            {
                bool reusable = !string.IsNullOrEmpty(_ticket)
                                && string.Equals(_ticketAccountId, account.Id, StringComparison.Ordinal)
                                && string.Equals(_ticketBillPid, billPid, StringComparison.Ordinal)
                                && DateTime.UtcNow - _ticketCreatedUtc < TicketLifetime;

                if (reusable)
                {
                    Log.Debug("Ticket", "复用仍然有效的登录票据（长度 " + _ticket.Length + "）");
                    return _ticket;
                }

                string ticket = await TicketService.Instance
                    .CreateTicketAsync(account, billPid, CancellationToken.None)
                    .ConfigureAwait(false);

                _ticket = ticket;
                _ticketAccountId = account.Id;
                _ticketBillPid = billPid;
                _ticketCreatedUtc = DateTime.UtcNow;
                return ticket;
            }
            finally
            {
                _ticketGate.Release();
            }
        }

        private static string DescribeProcess(int processId)
        {
            if (processId <= 0)
            {
                return "未知";
            }

            try
            {
                using (Process process = Process.GetProcessById(processId))
                {
                    return process.ProcessName;
                }
            }
            catch (Exception)
            {
                return "未知";
            }
        }
    }
}
