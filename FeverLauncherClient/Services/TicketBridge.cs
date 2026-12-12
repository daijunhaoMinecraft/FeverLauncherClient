using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FeverLauncherClient.Services
{
    /// <summary>
    /// Impersonates the Fever store IPC window ("LHMW_FG_Main") so the game can
    /// ask for its login ticket exactly like it does with FeverGamesInstaller:
    /// the game sends opcode 13 over WM_COPYDATA and the store answers opcode 14
    /// with the ticket. Payloads use a fixed 496 byte XOR table (no signature).
    /// </summary>
    public sealed class TicketBridge : IDisposable
    {
        /// <summary>Window class AND title the game searches for.</summary>
        public const string StoreWindowClass = "LHMW_FG_Main";

        private const int WM_COPYDATA = 0x4A;
        private const int WM_CLOSE = 0x0010;
        private const int WM_DESTROY = 0x0002;
        private const int ErrorClassAlreadyExists = 1410;
        private const int OpCodeRequestTicket = 13;
        private const int OpCodeTicket = 14;
        private const int TicketPayloadSize = 0x200;
        private const uint MessageFilterAllow = 1;

        private static readonly IntPtr HwndMessage = new IntPtr(-3);

        /// <summary>496 byte XOR table read from Netease.Ncg.Pay.dll (.rdata).</summary>
        private static readonly byte[] XorKey = Convert.FromBase64String(
            "TIVmfPIkl2YjAIGajgPLx5AdFepGPXusw2+9pyd4E7SOfO4xGqKnLQnlsxXeFjeclAx/U5SQB6ewFlNMMvZB3IjkF16xA4zUhFbuThCMIPNkjMWRrnXzQ6PWQxbPkym9y4WByNsQDRoF8IfLExj1xPmU7rVz0FweQclvQJtWGEY+4NP4omkBFwylxv0qHskM/qIcPejs+dQGIgo/97bac8jE7+/6MwYkma32G6MtIw9F1NFsWUdkd6ZT5KUqr2LcwYl7+5v9A+//kywc1ZxukZaLGb3IJTEoihrLOpLf+gl7DZFUrdwzeYUaQaJXRq5tI7skgLFVtospf9nSLC5fvM/RvtAVdfY6C5Zto7GScaIsIkyd3lGwJHs6K8rER2O0R8E8DOzngACg0ZH5N5ryvgUvIakBWnIg+0yRRJnJxnb0/ro7+RkSkrkqgtfE0OwlYqsXYbWVgHtwNZr7iJrBo9MUwAJXaEUU1EwkKZSuw6XvTMFOQXPC4yT2JOL9TewVSOJdt8M2rYB7RG+auKsyviOAbHGjvL938PExtXICHirJRg6fJaoULcUrLbpUwQ6FE8ebh6AgowE5RaM677OJTFTPG5gFXzc+h3sQpoMNMr9AOEIOhidnektbV6WnPAOfduUFxlaYnv/1KEuQESXLeA==");

        private static readonly object CurrentGate = new object();
        private static TicketBridge _current;
        private static WndProcDelegate _classWndProc;
        private static bool _classRegistered;

        private readonly ConcurrentQueue<TicketRequestEventArgs> _requests =
            new ConcurrentQueue<TicketRequestEventArgs>();

        private readonly SemaphoreSlim _requestSignal = new SemaphoreSlim(0);
        private readonly ManualResetEventSlim _ready = new ManualResetEventSlim(false);

        private Thread _thread;
        private IntPtr _hwnd;
        private Exception _startError;
        private volatile bool _disposed;

        /// <summary>Raised on the bridge thread whenever the game asks for a ticket.</summary>
        public event EventHandler<TicketRequestEventArgs> TicketRequested;

        /// <summary>Process that owns the window which sent the request (0 when unknown).</summary>
        public static int GetSenderProcessId(IntPtr window)
        {
            if (window == IntPtr.Zero)
            {
                return 0;
            }

            uint processId;
            GetWindowThreadProcessId(window, out processId);
            return (int)processId;
        }

        /// <summary>Creates the message-only window that the game can find.</summary>
        public void Start()
        {
            lock (CurrentGate)
            {
                if (_current != null)
                {
                    throw new InvalidOperationException("另一个登录票据通道已经打开。");
                }

                _current = this;
            }

            try
            {
                EnsureWindowClassRegistered();

                _thread = new Thread(WindowThread)
                {
                    IsBackground = true,
                    Name = "FeverTicketBridge"
                };
                _thread.Start();

                if (!_ready.Wait(5000))
                {
                    throw new GameLaunchException("登录票据通道没有在预期时间内就绪。");
                }

                if (_startError != null)
                {
                    Log.Error("TicketBridge", "创建登录票据通道失败", _startError);
                    throw new GameLaunchException(
                        "无法创建登录票据通道：" + _startError.Message,
                        _startError);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("TicketBridge", "登录票据通道启动失败", ex);
                Dispose();
                throw;
            }

            Log.Debug("TicketBridge", "登录票据通道已就绪");
        }

        /// <summary>Waits for the next ticket request of the game.</summary>
        public async Task<TicketRequestEventArgs> WaitForRequestAsync(
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                linked.CancelAfter(timeout);
                try
                {
                    await _requestSignal.WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
            }

            TicketRequestEventArgs request;
            return _requests.TryDequeue(out request) ? request : null;
        }

        /// <summary>Sends opcode 14 with the ticket JSON to the requesting window.</summary>
        internal bool SendTicket(IntPtr target, string ticket)
        {
            if (_disposed || _hwnd == IntPtr.Zero || target == IntPtr.Zero || string.IsNullOrEmpty(ticket))
            {
                return false;
            }

            string json = "{\"login_channel\":\"netease\",\"ticket\":\""
                          + ticket.Replace("\\", "\\\\").Replace("\"", "\\\"")
                          + "\"}";
            byte[] data = Encoding.ASCII.GetBytes(json);
            byte[] payload = new byte[TicketPayloadSize];
            Array.Copy(data, payload, Math.Min(data.Length, payload.Length - 1));

            byte[] frame = BuildFrame(OpCodeTicket, payload);
            bool sent = SendCopyData(target, frame);
            if (sent)
            {
                // The hand-over itself is logged by the caller (TicketBroker) so
                // every ticket event appears once, with its source and length.
                Log.Debug("TicketBridge", "已向游戏发送登录票据");
            }
            else
            {
                Log.Warn("TicketBridge", "向游戏发送登录票据失败（窗口未响应或已关闭）");
            }

            return sent;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            IntPtr hwnd = _hwnd;
            if (hwnd != IntPtr.Zero)
            {
                PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }

            if (_thread != null)
            {
                try
                {
                    _thread.Join(2000);
                }
                catch (Exception)
                {
                    // Ignore: the thread is a background thread.
                }
            }

            lock (CurrentGate)
            {
                if (ReferenceEquals(_current, this))
                {
                    _current = null;
                }
            }
        }

        // ----------------- Window plumbing ----------------- //

        private void WindowThread()
        {
            try
            {
                IntPtr hInstance = GetModuleHandle(null);
                _hwnd = CreateWindowEx(
                    0,
                    StoreWindowClass,
                    StoreWindowClass,
                    0,
                    0,
                    0,
                    1,
                    1,
                    HwndMessage,
                    IntPtr.Zero,
                    hInstance,
                    IntPtr.Zero);

                if (_hwnd == IntPtr.Zero)
                {
                    _startError = new Win32Exception(Marshal.GetLastWin32Error());
                    _ready.Set();
                    return;
                }

                ChangeWindowMessageFilterEx(_hwnd, WM_COPYDATA, MessageFilterAllow, IntPtr.Zero);
                _ready.Set();

                MSG message;
                while (GetMessage(out message, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref message);
                    DispatchMessage(ref message);
                }
            }
            catch (Exception ex)
            {
                _startError = ex;
                _ready.Set();
            }
        }

        private static void EnsureWindowClassRegistered()
        {
            if (_classRegistered)
            {
                return;
            }

            lock (CurrentGate)
            {
                if (_classRegistered)
                {
                    return;
                }

                _classWndProc = StaticWndProc;
                IntPtr hInstance = GetModuleHandle(null);
                var windowClass = new WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX)),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_classWndProc),
                    hInstance = hInstance,
                    lpszClassName = StoreWindowClass
                };

                if (RegisterClassEx(ref windowClass) == 0)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error != ErrorClassAlreadyExists)
                    {
                        throw new GameLaunchException(
                            "无法注册登录票据窗口类：" + new Win32Exception(error).Message);
                    }
                }

                _classRegistered = true;
            }
        }

        private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            TicketBridge current = _current;
            if (current != null)
            {
                try
                {
                    if (current.HandleMessage(hWnd, msg, wParam, lParam))
                    {
                        return IntPtr.Zero;
                    }
                }
                catch (Exception ex)
                {
                    // Never let an exception cross the unmanaged boundary.
                    Log.Error("TicketBridge", "处理窗口消息时出错", ex);
                }
            }
            else if (msg == WM_CLOSE)
            {
                // Dispose() may have cleared the instance before the posted
                // close message arrives; still tear the window down.
                DestroyWindow(hWnd);
                return IntPtr.Zero;
            }

            return DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private bool HandleMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_CLOSE)
            {
                DestroyWindow(hWnd);
                return true;
            }

            if (msg == WM_DESTROY)
            {
                PostQuitMessage(0);
                return true;
            }

            if (msg != WM_COPYDATA || lParam == IntPtr.Zero)
            {
                return false;
            }

            var copyData = (COPYDATASTRUCT)Marshal.PtrToStructure(lParam, typeof(COPYDATASTRUCT));
            if (copyData.cbData < 12 || copyData.lpData == IntPtr.Zero)
            {
                return true;
            }

            byte[] raw = new byte[copyData.cbData];
            Marshal.Copy(copyData.lpData, raw, 0, raw.Length);

            int payloadLength = BitConverter.ToInt32(raw, 0);
            int opcode = BitConverter.ToInt32(raw, 4);
            payloadLength = Math.Max(0, Math.Min(payloadLength, raw.Length - 12));

            if (opcode != OpCodeRequestTicket)
            {
                return true;
            }

            byte[] payload = new byte[payloadLength];
            for (int i = 0; i < payloadLength; i++)
            {
                payload[i] = (byte)(raw[12 + i] ^ XorKey[i % XorKey.Length]);
            }

            int sequence = payloadLength >= 4 ? BitConverter.ToInt32(payload, 0) : -1;
            string partyId = string.Empty;
            if (payloadLength > 4)
            {
                int end = Array.IndexOf(payload, (byte)0, 4);
                int count = (end < 0 ? payload.Length : end) - 4;
                if (count > 0)
                {
                    partyId = Encoding.ASCII.GetString(payload, 4, Math.Min(count, 256)).Trim();
                }
            }

            // TicketBroker writes the user visible entry for the request.
            Log.Debug("TicketBridge", "收到游戏的登录票据请求，序号 " + sequence
                + (string.IsNullOrEmpty(partyId) ? string.Empty : "，party " + partyId));

            var request = new TicketRequestEventArgs(this, wParam, sequence, partyId);
            _requests.Enqueue(request);
            _requestSignal.Release();

            EventHandler<TicketRequestEventArgs> handler = TicketRequested;
            if (handler != null)
            {
                handler(this, request);
            }

            return true;
        }

        private bool SendCopyData(IntPtr target, byte[] frame)
        {
            IntPtr buffer = Marshal.AllocHGlobal(frame.Length);
            try
            {
                Marshal.Copy(frame, 0, buffer, frame.Length);

                var copyData = new COPYDATASTRUCT
                {
                    dwData = new IntPtr(OpCodeTicket),
                    cbData = frame.Length,
                    lpData = buffer
                };

                IntPtr result;
                return SendMessageTimeout(
                    target,
                    WM_COPYDATA,
                    _hwnd,
                    ref copyData,
                    0,
                    2000,
                    out result) != IntPtr.Zero;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static byte[] BuildFrame(int opcode, byte[] payload)
        {
            byte[] frame = new byte[12 + payload.Length];
            WriteInt32(frame, 0, payload.Length);
            WriteInt32(frame, 4, opcode);

            for (int i = 0; i < payload.Length; i++)
            {
                frame[12 + i] = (byte)(payload[i] ^ XorKey[i % XorKey.Length]);
            }

            return frame;
        }

        private static void WriteInt32(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }

        // ----------------- Interop ----------------- //

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct COPYDATASTRUCT
        {
            public IntPtr dwData;
            public int cbData;
            public IntPtr lpData;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(
            uint dwExStyle,
            string lpClassName,
            string lpWindowName,
            uint dwStyle,
            int x,
            int y,
            int nWidth,
            int nHeight,
            IntPtr hWndParent,
            IntPtr hMenu,
            IntPtr hInstance,
            IntPtr lpParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern void PostQuitMessage(int nExitCode);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ChangeWindowMessageFilterEx(
            IntPtr hWnd,
            uint message,
            uint action,
            IntPtr pChangeFilterStruct);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            uint msg,
            IntPtr wParam,
            ref COPYDATASTRUCT lParam,
            uint flags,
            uint timeout,
            out IntPtr result);
    }

    /// <summary>One ticket request received from the game.</summary>
    public sealed class TicketRequestEventArgs : EventArgs
    {
        private readonly TicketBridge _bridge;

        internal TicketRequestEventArgs(
            TicketBridge bridge,
            IntPtr senderHandle,
            int sequence,
            string partyId)
        {
            _bridge = bridge;
            SenderHandle = senderHandle;
            Sequence = sequence;
            PartyId = partyId ?? string.Empty;
        }

        /// <summary>Window of the game that must receive the ticket reply.</summary>
        public IntPtr SenderHandle { get; private set; }

        public int Sequence { get; private set; }

        public string PartyId { get; private set; }

        /// <summary>Sends the ticket back (opcode 14).</summary>
        public bool Respond(string ticket)
        {
            return _bridge.SendTicket(SenderHandle, ticket);
        }
    }
}
