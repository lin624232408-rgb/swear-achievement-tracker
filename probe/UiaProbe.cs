using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("SwearTracker UIA Probe")]
[assembly: AssemblyDescription("Read-only UIA and Raw Input diagnostics probe (no text stored or logged)")]
[assembly: AssemblyCompany("Local Dev")]
[assembly: AssemblyProduct("Local Swear Achievement Tracker")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

namespace SwearTrackerProbe
{
    internal static class NativeMethods
    {
        public const int WM_MOUSEACTIVATE = 0x0021;
        public const int MA_NOACTIVATE = 3;
        public const int WM_INPUT = 0x00FF;

        public const int WS_EX_TOPMOST = 0x00000008;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;

        public const int SW_SHOWNOACTIVATE = 4;

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;

        public const uint RIDEV_INPUTSINK = 0x00000100;
        public const uint RID_INPUT = 0x10000003;
        public const uint RIM_TYPEKEYBOARD = 1;
        public const ushort RI_KEY_BREAK = 0x0001;

        public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWKEYBOARD
        {
            public ushort MakeCode;
            public ushort Flags;
            public ushort Reserved;
            public ushort VKey;
            public uint Message;
            public uint ExtraInformation;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUT
        {
            public RAWINPUTHEADER header;
            public RAWKEYBOARD keyboard;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterRawInputDevices(
            [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] RAWINPUTDEVICE[] pRawInputDevices,
            uint uiNumDevices,
            uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetRawInputData(
            IntPtr hRawInput,
            uint uiCommand,
            IntPtr pData,
            ref uint pcbSize,
            uint cbSizeHeader);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr hWndInsertAfter,
            int X,
            int Y,
            int cx,
            int cy,
            uint uFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    }

    internal sealed class ProbeSnapshot
    {
        public string ProcessName;
        public string ControlType;
        public string RuntimeIdKey;
        public string Pattern;
        public bool IsPassword;
        public bool Readable;
        public int TextLen;
        public ulong TextHash;
        public double ElapsedMs;
        public bool TimedOut;
        public bool HasException;
        public string ExceptionType;
    }

    internal sealed class BucketStats
    {
        public string Key;
        public string ProcessName;
        public string ControlType;
        public string LastPattern;
        public bool IsPassword;
        public int Commits;
        public int Hit30;
        public int Hit60;
        public int Hit120;
        public int HitAny;
        public int Exceptions;
        public int Timeouts;
        public List<double> LatenciesMs = new List<double>();
    }

    internal sealed class CommitSignal
    {
        public long Seq;
        public long T0Ticks;
        public IntPtr ForegroundHwnd;
    }

    internal sealed class ProbeForm : Form
    {
        private const int TapTimeoutMs = 500;
        private static readonly int[] TapDelaysMs = new int[] { 30, 60, 120 };

        private readonly object _statsLock = new object();
        private readonly Dictionary<string, BucketStats> _buckets = new Dictionary<string, BucketStats>();
        private readonly ConcurrentDictionary<int, string> _pidNameCache = new ConcurrentDictionary<int, string>();

        private long _rawKeyDownCount;
        private long _commitSeqCounter;
        private bool _rawInputOk;
        private int _rawInputErr;

        private readonly object _commitLock = new object();
        private CommitSignal _latestCommit;
        private readonly AutoResetEvent _workerWake = new AutoResetEvent(false);
        private volatile bool _running = true;
        private Thread _mtaWorker;

        private string _baseRuntimeId = string.Empty;
        private int _baseLen = -1;
        private ulong _baseHash = 0;
        private IntPtr _lastBaselineHwnd = IntPtr.Zero;

        private readonly object _liveLock = new object();
        private string _liveFocusLine = "等待焦点与上屏事件...";
        private string _liveLastTapLine = "最近上屏: 暂无";

        // UI controls
        private Panel _headerPanel;
        private Label _titleLabel;
        private Button _btnReset;
        private Button _btnCopy;
        private Button _btnClose;
        private Label _lblRawStatus;
        private Label _lblLiveFocus;
        private Label _lblLiveTap;
        private ListView _listView;
        private Label _lblFooter;
        private System.Windows.Forms.Timer _uiTimer;

        // Dragging without activation
        private bool _dragging;
        private Point _dragStartScreen;
        private Point _dragStartForm;

        public ProbeForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(18, 24, 34);
            ForeColor = Color.FromArgb(230, 237, 243);
            Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
            Size = new Size(820, 440);
            DoubleBuffered = true;

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 16, wa.Top + 16);

            BuildUi();

            _mtaWorker = new Thread(MtaWorkerLoop);
            _mtaWorker.IsBackground = true;
            _mtaWorker.SetApartmentState(ApartmentState.MTA);
            _mtaWorker.Start();

            _uiTimer = new System.Windows.Forms.Timer();
            _uiTimer.Interval = 200;
            _uiTimer.Tick += OnUiTimerTick;
            _uiTimer.Start();
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_TOPMOST
                            | NativeMethods.WS_EX_NOACTIVATE
                            | NativeMethods.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RegisterRawKeyboard();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen p = new Pen(Color.FromArgb(102, 192, 244), 1))
            {
                e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _running = false;
            _workerWake.Set();
            if (_uiTimer != null)
            {
                _uiTimer.Stop();
            }
            base.OnFormClosing(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(NativeMethods.MA_NOACTIVATE);
                return;
            }

            if (m.Msg == NativeMethods.WM_INPUT)
            {
                HandleRawInputMessage(m.LParam);
            }

            base.WndProc(ref m);
        }

        private void BuildUi()
        {
            _headerPanel = new Panel();
            _headerPanel.Dock = DockStyle.Top;
            _headerPanel.Height = 34;
            _headerPanel.BackColor = Color.FromArgb(23, 26, 33);
            _headerPanel.Padding = new Padding(10, 4, 8, 4);
            _headerPanel.MouseDown += OnHeaderMouseDown;
            _headerPanel.MouseMove += OnHeaderMouseMove;
            _headerPanel.MouseUp += OnHeaderMouseUp;

            _titleLabel = new Label();
            _titleLabel.Text = "UIA + Raw Input 探针 (仅测可读性与耗时 · 无原文 · 不落盘)";
            _titleLabel.ForeColor = Color.FromArgb(245, 185, 66);
            _titleLabel.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            _titleLabel.AutoSize = true;
            _titleLabel.Location = new Point(10, 8);
            _titleLabel.MouseDown += OnHeaderMouseDown;
            _titleLabel.MouseMove += OnHeaderMouseMove;
            _titleLabel.MouseUp += OnHeaderMouseUp;

            _btnClose = MakeHeaderButton("关闭", 52, Color.FromArgb(130, 40, 45));
            _btnClose.Location = new Point(Width - 62, 5);
            _btnClose.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnClose.Click += delegate { Close(); };

            _btnCopy = MakeHeaderButton("复制统计表(无原文)", 130, Color.FromArgb(42, 71, 94));
            _btnCopy.Location = new Point(Width - 198, 5);
            _btnCopy.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnCopy.Click += OnCopyStatsClick;

            _btnReset = MakeHeaderButton("重置统计", 72, Color.FromArgb(45, 55, 70));
            _btnReset.Location = new Point(Width - 276, 5);
            _btnReset.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnReset.Click += OnResetClick;

            _headerPanel.Controls.Add(_titleLabel);
            _headerPanel.Controls.Add(_btnReset);
            _headerPanel.Controls.Add(_btnCopy);
            _headerPanel.Controls.Add(_btnClose);

            Panel statusPanel = new Panel();
            statusPanel.Dock = DockStyle.Top;
            statusPanel.Height = 68;
            statusPanel.BackColor = Color.FromArgb(27, 40, 56);
            statusPanel.Padding = new Padding(10, 6, 10, 6);

            _lblRawStatus = new Label();
            _lblRawStatus.Location = new Point(10, 6);
            _lblRawStatus.Size = new Size(Width - 20, 18);
            _lblRawStatus.ForeColor = Color.FromArgb(102, 192, 244);
            _lblRawStatus.Text = "Raw Input: 初始化中... | 累计按键次数(KeyDown): 0";

            _lblLiveFocus = new Label();
            _lblLiveFocus.Location = new Point(10, 26);
            _lblLiveFocus.Size = new Size(Width - 20, 18);
            _lblLiveFocus.ForeColor = Color.FromArgb(215, 224, 234);
            _lblLiveFocus.Text = _liveFocusLine;

            _lblLiveTap = new Label();
            _lblLiveTap.Location = new Point(10, 46);
            _lblLiveTap.Size = new Size(Width - 20, 18);
            _lblLiveTap.ForeColor = Color.FromArgb(154, 167, 184);
            _lblLiveTap.Text = _liveLastTapLine;

            statusPanel.Controls.Add(_lblRawStatus);
            statusPanel.Controls.Add(_lblLiveFocus);
            statusPanel.Controls.Add(_lblLiveTap);

            _lblFooter = new Label();
            _lblFooter.Dock = DockStyle.Bottom;
            _lblFooter.Height = 26;
            _lblFooter.BackColor = Color.FromArgb(23, 26, 33);
            _lblFooter.ForeColor = Color.FromArgb(143, 152, 160);
            _lblFooter.TextAlign = ContentAlignment.MiddleLeft;
            _lblFooter.Padding = new Padding(10, 0, 10, 0);
            _lblFooter.Text = "建议每场景上屏 20 次: 微信 | AutoCAD(命令行/动态输入/多行文字) | Edge(普通/富文本/密码/地址栏) | Word(短/长文档)";

            _listView = new ListView();
            _listView.Dock = DockStyle.Fill;
            _listView.View = View.Details;
            _listView.FullRowSelect = true;
            _listView.GridLines = true;
            _listView.BackColor = Color.FromArgb(14, 17, 23);
            _listView.ForeColor = Color.FromArgb(230, 237, 243);
            _listView.BorderStyle = BorderStyle.None;

            _listView.Columns.Add("进程", 95);
            _listView.Columns.Add("控件类型", 88);
            _listView.Columns.Add("读取模式", 88);
            _listView.Columns.Add("密码", 42);
            _listView.Columns.Add("上屏", 46);
            _listView.Columns.Add("30ms", 54);
            _listView.Columns.Add("60ms", 54);
            _listView.Columns.Add("120ms", 56);
            _listView.Columns.Add("任一", 54);
            _listView.Columns.Add("P50(ms)", 62);
            _listView.Columns.Add("P95(ms)", 62);
            _listView.Columns.Add("异常", 44);
            _listView.Columns.Add("超时", 44);

            Controls.Add(_listView);
            Controls.Add(statusPanel);
            Controls.Add(_headerPanel);
            Controls.Add(_lblFooter);
        }

        private Button MakeHeaderButton(string text, int width, Color bg)
        {
            Button b = new Button();
            b.Text = text;
            b.Width = width;
            b.Height = 24;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Color.FromArgb(80, 110, 140);
            b.BackColor = bg;
            b.ForeColor = Color.White;
            b.Font = new Font("Microsoft YaHei UI", 8f, FontStyle.Regular);
            b.TabStop = false;
            return b;
        }

        private void OnHeaderMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _dragStartScreen = Control.MousePosition;
                _dragStartForm = Location;
            }
        }

        private void OnHeaderMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragging)
            {
                Point cur = Control.MousePosition;
                Location = new Point(
                    _dragStartForm.X + (cur.X - _dragStartScreen.X),
                    _dragStartForm.Y + (cur.Y - _dragStartScreen.Y));
            }
        }

        private void OnHeaderMouseUp(object sender, MouseEventArgs e)
        {
            _dragging = false;
        }

        private void RegisterRawKeyboard()
        {
            NativeMethods.RAWINPUTDEVICE[] rid = new NativeMethods.RAWINPUTDEVICE[1];
            rid[0].usUsagePage = 0x01;
            rid[0].usUsage = 0x06;
            rid[0].dwFlags = NativeMethods.RIDEV_INPUTSINK;
            rid[0].hwndTarget = Handle;

            _rawInputOk = NativeMethods.RegisterRawInputDevices(
                rid,
                1,
                (uint)Marshal.SizeOf(typeof(NativeMethods.RAWINPUTDEVICE)));
            _rawInputErr = _rawInputOk ? 0 : Marshal.GetLastWin32Error();
        }

        private void HandleRawInputMessage(IntPtr hRawInput)
        {
            uint size = 0;
            uint headerSize = (uint)Marshal.SizeOf(typeof(NativeMethods.RAWINPUTHEADER));
            if (NativeMethods.GetRawInputData(hRawInput, NativeMethods.RID_INPUT, IntPtr.Zero, ref size, headerSize) != 0)
            {
                return;
            }
            if (size == 0 || size > 4096)
            {
                return;
            }

            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                uint read = NativeMethods.GetRawInputData(hRawInput, NativeMethods.RID_INPUT, buffer, ref size, headerSize);
                if (read != size)
                {
                    return;
                }

                NativeMethods.RAWINPUT raw = (NativeMethods.RAWINPUT)Marshal.PtrToStructure(buffer, typeof(NativeMethods.RAWINPUT));
                if (raw.header.dwType != NativeMethods.RIM_TYPEKEYBOARD)
                {
                    return;
                }

                bool isKeyDown = (raw.keyboard.Flags & NativeMethods.RI_KEY_BREAK) == 0;
                if (!isKeyDown)
                {
                    return;
                }

                Interlocked.Increment(ref _rawKeyDownCount);

                // Only check in-memory whether this key is an IME commit trigger; immediately discard VKey.
                if (IsCommitTriggerKey(raw.keyboard.VKey))
                {
                    long seq = Interlocked.Increment(ref _commitSeqCounter);
                    CommitSignal sig = new CommitSignal();
                    sig.Seq = seq;
                    sig.T0Ticks = Stopwatch.GetTimestamp();
                    sig.ForegroundHwnd = NativeMethods.GetForegroundWindow();

                    lock (_commitLock)
                    {
                        _latestCommit = sig;
                    }
                    _workerWake.Set();
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static bool IsCommitTriggerKey(ushort vkey)
        {
            // Space or Enter
            if (vkey == 0x20 || vkey == 0x0D) return true;
            // Number row 1..9 (IME candidate selection)
            if (vkey >= 0x31 && vkey <= 0x39) return true;
            // OEM punctuation keys (commit IME with punctuation)
            if (vkey >= 0xBA && vkey <= 0xC0) return true;
            if (vkey >= 0xDB && vkey <= 0xDF) return true;
            if (vkey == 0xE2) return true;
            return false;
        }

        private void MtaWorkerLoop()
        {
            while (_running)
            {
                CommitSignal sig = null;
                lock (_commitLock)
                {
                    if (_latestCommit != null)
                    {
                        sig = _latestCommit;
                        _latestCommit = null;
                    }
                }

                if (sig != null)
                {
                    ProcessCommitSignal(sig);
                    continue;
                }

                // Idle wait (250ms) to refresh baseline when user switches focus before typing
                bool signaled = _workerWake.WaitOne(250);
                if (!_running) break;
                if (!signaled)
                {
                    RefreshBaselineIfNeeded();
                }
            }
        }

        private void RefreshBaselineIfNeeded()
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == Handle)
            {
                return;
            }

            ProbeSnapshot snap = ExecuteUiaReadWithTimeout(TapTimeoutMs);
            if (snap == null || snap.TimedOut || snap.HasException)
            {
                return;
            }

            if (snap.RuntimeIdKey != _baseRuntimeId || fg != _lastBaselineHwnd)
            {
                _lastBaselineHwnd = fg;
                _baseRuntimeId = snap.RuntimeIdKey;
                _baseLen = snap.Readable ? snap.TextLen : -1;
                _baseHash = snap.Readable ? snap.TextHash : 0;
            }
            else if (snap.Readable)
            {
                _baseLen = snap.TextLen;
                _baseHash = snap.TextHash;
            }

            lock (_liveLock)
            {
                _liveFocusLine = string.Format(
                    "当前焦点: {0} | 控件: {1} | 模式: {2} | IsPassword: {3} | 基线长度: {4}",
                    snap.ProcessName,
                    snap.ControlType,
                    snap.Pattern,
                    snap.IsPassword ? "True" : "False",
                    snap.Readable ? snap.TextLen.ToString() : "N/A");
            }
        }

        private void ProcessCommitSignal(CommitSignal sig)
        {
            // Snapshot pre-commit baseline
            string preRid = _baseRuntimeId;
            int preLen = _baseLen;
            ulong preHash = _baseHash;

            bool hit30 = false;
            bool hit60 = false;
            bool hit120 = false;
            int tapExceptions = 0;
            int tapTimeouts = 0;
            List<double> tapLatencies = new List<double>(3);
            ProbeSnapshot lastGood = null;
            string[] tapSummary = new string[] { "-", "-", "-" };

            for (int i = 0; i < TapDelaysMs.Length; i++)
            {
                if (!_running) return;

                // If a newer commit already arrived, stop remaining taps of this older commit
                if (Interlocked.Read(ref _commitSeqCounter) != sig.Seq)
                {
                    return;
                }

                int targetMs = TapDelaysMs[i];
                double elapsedSinceT0 = (Stopwatch.GetTimestamp() - sig.T0Ticks) * 1000.0 / Stopwatch.Frequency;
                int remain = (int)Math.Ceiling(targetMs - elapsedSinceT0);
                if (remain > 0)
                {
                    Thread.Sleep(remain);
                }

                if (!_running || Interlocked.Read(ref _commitSeqCounter) != sig.Seq)
                {
                    return;
                }

                ProbeSnapshot snap = ExecuteUiaReadWithTimeout(TapTimeoutMs);
                if (snap.TimedOut)
                {
                    tapTimeouts++;
                    tapSummary[i] = string.Format("{0}ms:超时", targetMs);
                    continue;
                }
                if (snap.HasException)
                {
                    tapExceptions++;
                    tapSummary[i] = string.Format("{0}ms:异常({1})", targetMs, snap.ExceptionType);
                    continue;
                }

                lastGood = snap;
                tapLatencies.Add(snap.ElapsedMs);

                bool changed = false;
                if (snap.Readable && preLen >= 0 && snap.RuntimeIdKey == preRid)
                {
                    changed = (snap.TextLen != preLen) || (snap.TextHash != preHash);
                }

                if (i == 0 && changed) hit30 = true;
                if (i == 1 && changed) hit60 = true;
                if (i == 2 && changed) hit120 = true;

                if (snap.IsPassword)
                {
                    tapSummary[i] = string.Format("{0}ms:密码跳过({1:0.0}ms)", targetMs, snap.ElapsedMs);
                }
                else if (!snap.Readable)
                {
                    tapSummary[i] = string.Format("{0}ms:不可读({1:0.0}ms)", targetMs, snap.ElapsedMs);
                }
                else
                {
                    int delta = (preLen >= 0 && snap.RuntimeIdKey == preRid) ? (snap.TextLen - preLen) : 0;
                    tapSummary[i] = string.Format(
                        "{0}ms:{1}(Δ{2}, {3:0.0}ms)",
                        targetMs,
                        changed ? "变" : "稳",
                        delta >= 0 ? ("+" + delta.ToString()) : delta.ToString(),
                        snap.ElapsedMs);
                }
            }

            if (lastGood != null)
            {
                _baseRuntimeId = lastGood.RuntimeIdKey;
                _baseLen = lastGood.Readable ? lastGood.TextLen : -1;
                _baseHash = lastGood.Readable ? lastGood.TextHash : 0;
                _lastBaselineHwnd = sig.ForegroundHwnd;
            }

            string proc = lastGood != null ? lastGood.ProcessName : "Unknown";
            string ctrl = lastGood != null ? lastGood.ControlType : "Unknown";
            string pat = lastGood != null ? lastGood.Pattern : (tapTimeouts > 0 ? "Timeout" : "Exception");
            bool isPwd = lastGood != null && lastGood.IsPassword;

            string key = string.Format("{0}|{1}|{2}", proc, ctrl, isPwd ? "1" : "0");
            lock (_statsLock)
            {
                BucketStats b;
                if (!_buckets.TryGetValue(key, out b))
                {
                    b = new BucketStats();
                    b.Key = key;
                    b.ProcessName = proc;
                    b.ControlType = ctrl;
                    b.IsPassword = isPwd;
                    _buckets[key] = b;
                }
                b.LastPattern = pat;
                b.Commits++;
                if (hit30) b.Hit30++;
                if (hit60) b.Hit60++;
                if (hit120) b.Hit120++;
                if (hit30 || hit60 || hit120) b.HitAny++;
                b.Exceptions += tapExceptions;
                b.Timeouts += tapTimeouts;
                for (int k = 0; k < tapLatencies.Count; k++)
                {
                    b.LatenciesMs.Add(tapLatencies[k]);
                }
            }

            lock (_liveLock)
            {
                _liveFocusLine = string.Format(
                    "当前焦点: {0} | 控件: {1} | 模式: {2} | IsPassword: {3} | 基线长度: {4}",
                    proc,
                    ctrl,
                    pat,
                    isPwd ? "True" : "False",
                    (lastGood != null && lastGood.Readable) ? lastGood.TextLen.ToString() : "N/A");

                _liveLastTapLine = string.Format(
                    "最近上屏: {0}  |  {1}  |  {2}",
                    tapSummary[0],
                    tapSummary[1],
                    tapSummary[2]);
            }
        }

        private ProbeSnapshot ExecuteUiaReadWithTimeout(int timeoutMs)
        {
            ProbeSnapshot result = null;
            ManualResetEventSlim done = new ManualResetEventSlim(false);

            ThreadPool.QueueUserWorkItem(delegate
            {
                result = ReadFocusedElementCore();
                try { done.Set(); } catch { }
            });

            bool finished = done.Wait(timeoutMs);
            if (!finished)
            {
                ProbeSnapshot to = new ProbeSnapshot();
                to.ProcessName = "Timeout";
                to.ControlType = "Timeout";
                to.Pattern = "Timeout";
                to.TimedOut = true;
                to.ElapsedMs = timeoutMs;
                return to;
            }

            done.Dispose();
            return result ?? new ProbeSnapshot { ProcessName = "Unknown", ControlType = "Unknown", Pattern = "None" };
        }

        private ProbeSnapshot ReadFocusedElementCore()
        {
            ProbeSnapshot snap = new ProbeSnapshot();
            snap.ProcessName = "Unknown";
            snap.ControlType = "Unknown";
            snap.RuntimeIdKey = string.Empty;
            snap.Pattern = "None";

            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                AutomationElement el = AutomationElement.FocusedElement;
                if (el == null)
                {
                    snap.ElapsedMs = sw.Elapsed.TotalMilliseconds;
                    return snap;
                }

                int pid = el.Current.ProcessId;
                snap.ProcessName = GetProcessNameCached(pid);

                ControlType ct = el.Current.ControlType;
                string ctName = ct != null ? ct.ProgrammaticName : "Unknown";
                if (ctName.StartsWith("ControlType."))
                {
                    ctName = ctName.Substring("ControlType.".Length);
                }
                snap.ControlType = ctName;

                int[] rid = el.GetRuntimeId();
                if (rid != null && rid.Length > 0)
                {
                    snap.RuntimeIdKey = string.Join(".", rid);
                }

                bool isPwd = el.Current.IsPassword;
                snap.IsPassword = isPwd;
                if (isPwd)
                {
                    snap.Pattern = "PasswordSkipped";
                    snap.Readable = false;
                    snap.ElapsedMs = sw.Elapsed.TotalMilliseconds;
                    return snap;
                }

                // 1. Prefer TextPattern: read only last 64 chars before caret
                object patObj;
                if (el.TryGetCurrentPattern(TextPattern.Pattern, out patObj))
                {
                    TextPattern tp = patObj as TextPattern;
                    if (tp != null)
                    {
                        TextPatternRange[] sel = tp.GetSelection();
                        if (sel != null && sel.Length > 0)
                        {
                            TextPatternRange r = sel[0].Clone();
                            r.MoveEndpointByRange(TextPatternRangeEndpoint.End, sel[0], TextPatternRangeEndpoint.Start);
                            r.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -64);
                            string tail = r.GetText(64);
                            if (tail != null)
                            {
                                snap.Pattern = "TextPattern";
                                snap.Readable = true;
                                snap.TextLen = tail.Length;
                                snap.TextHash = ComputeFnv1a64(tail);
                                snap.ElapsedMs = sw.Elapsed.TotalMilliseconds;
                                return snap;
                            }
                        }
                    }
                }

                // 2. Fallback ValuePattern (skip Document to avoid pulling giant multi-page text)
                if (ct != ControlType.Document && el.TryGetCurrentPattern(ValuePattern.Pattern, out patObj))
                {
                    ValuePattern vp = patObj as ValuePattern;
                    if (vp != null)
                    {
                        string val = vp.Current.Value;
                        if (val != null)
                        {
                            snap.Pattern = "ValuePattern";
                            snap.Readable = true;
                            snap.TextLen = val.Length;
                            string tailSlice = val.Length > 64 ? val.Substring(val.Length - 64) : val;
                            snap.TextHash = ComputeFnv1a64(tailSlice);
                            snap.ElapsedMs = sw.Elapsed.TotalMilliseconds;
                            return snap;
                        }
                    }
                }

                snap.Pattern = "None";
                snap.Readable = false;
                snap.ElapsedMs = sw.Elapsed.TotalMilliseconds;
                return snap;
            }
            catch (ElementNotAvailableException ex)
            {
                snap.HasException = true;
                snap.ExceptionType = ex.GetType().Name;
            }
            catch (COMException ex)
            {
                snap.HasException = true;
                snap.ExceptionType = ex.GetType().Name;
            }
            catch (InvalidOperationException ex)
            {
                snap.HasException = true;
                snap.ExceptionType = ex.GetType().Name;
            }
            catch (TimeoutException ex)
            {
                snap.HasException = true;
                snap.ExceptionType = ex.GetType().Name;
            }
            catch (Exception ex)
            {
                snap.HasException = true;
                snap.ExceptionType = ex.GetType().Name;
            }

            snap.ElapsedMs = sw.Elapsed.TotalMilliseconds;
            return snap;
        }

        private string GetProcessNameCached(int pid)
        {
            string name;
            if (_pidNameCache.TryGetValue(pid, out name))
            {
                return name;
            }
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    name = p.ProcessName;
                }
            }
            catch
            {
                name = "pid:" + pid.ToString();
            }
            _pidNameCache[pid] = name;
            return name;
        }

        private static ulong ComputeFnv1a64(string text)
        {
            ulong hash = 14695981039346656037UL;
            for (int i = 0; i < text.Length; i++)
            {
                hash ^= text[i];
                hash *= 1099511628211UL;
            }
            return hash;
        }

        private static double Percentile(List<double> sorted, double p)
        {
            if (sorted == null || sorted.Count == 0) return 0.0;
            double idx = p * (sorted.Count - 1);
            int lo = (int)Math.Floor(idx);
            int hi = (int)Math.Ceiling(idx);
            if (lo == hi) return sorted[lo];
            double frac = idx - lo;
            return sorted[lo] * (1.0 - frac) + sorted[hi] * frac;
        }

        private void OnUiTimerTick(object sender, EventArgs e)
        {
            long keyCount = Interlocked.Read(ref _rawKeyDownCount);
            _lblRawStatus.Text = string.Format(
                "Raw Input: {0} | 累计按键次数(KeyDown): {1}",
                _rawInputOk ? "OK (RIDEV_INPUTSINK)" : ("FAILED (err=" + _rawInputErr.ToString() + ")"),
                keyCount);

            lock (_liveLock)
            {
                _lblLiveFocus.Text = _liveFocusLine;
                _lblLiveTap.Text = _liveLastTapLine;
            }

            List<BucketStats> snapshot = new List<BucketStats>();
            lock (_statsLock)
            {
                foreach (BucketStats b in _buckets.Values)
                {
                    BucketStats copy = new BucketStats();
                    copy.ProcessName = b.ProcessName;
                    copy.ControlType = b.ControlType;
                    copy.LastPattern = b.LastPattern;
                    copy.IsPassword = b.IsPassword;
                    copy.Commits = b.Commits;
                    copy.Hit30 = b.Hit30;
                    copy.Hit60 = b.Hit60;
                    copy.Hit120 = b.Hit120;
                    copy.HitAny = b.HitAny;
                    copy.Exceptions = b.Exceptions;
                    copy.Timeouts = b.Timeouts;
                    copy.LatenciesMs = new List<double>(b.LatenciesMs);
                    snapshot.Add(copy);
                }
            }

            snapshot.Sort(delegate(BucketStats a, BucketStats b)
            {
                int cmp = b.Commits.CompareTo(a.Commits);
                if (cmp != 0) return cmp;
                return string.Compare(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase);
            });

            _listView.BeginUpdate();
            _listView.Items.Clear();
            for (int i = 0; i < snapshot.Count; i++)
            {
                BucketStats b = snapshot[i];
                b.LatenciesMs.Sort();
                double p50 = Percentile(b.LatenciesMs, 0.50);
                double p95 = Percentile(b.LatenciesMs, 0.95);

                ListViewItem item = new ListViewItem(b.ProcessName);
                item.SubItems.Add(b.ControlType);
                item.SubItems.Add(b.LastPattern);
                item.SubItems.Add(b.IsPassword ? "是" : "否");
                item.SubItems.Add(b.Commits.ToString());
                item.SubItems.Add(string.Format("{0}/{1}", b.Hit30, b.Commits));
                item.SubItems.Add(string.Format("{0}/{1}", b.Hit60, b.Commits));
                item.SubItems.Add(string.Format("{0}/{1}", b.Hit120, b.Commits));
                item.SubItems.Add(string.Format("{0}/{1}", b.HitAny, b.Commits));
                item.SubItems.Add(b.LatenciesMs.Count > 0 ? p50.ToString("0.0") : "-");
                item.SubItems.Add(b.LatenciesMs.Count > 0 ? p95.ToString("0.0") : "-");
                item.SubItems.Add(b.Exceptions.ToString());
                item.SubItems.Add(b.Timeouts.ToString());
                _listView.Items.Add(item);
            }
            _listView.EndUpdate();
        }

        private void OnResetClick(object sender, EventArgs e)
        {
            Interlocked.Exchange(ref _rawKeyDownCount, 0);
            lock (_statsLock)
            {
                _buckets.Clear();
            }
            lock (_liveLock)
            {
                _liveLastTapLine = "最近上屏: 已重置统计";
            }
        }

        private void OnCopyStatsClick(object sender, EventArgs e)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(string.Format(
                "Raw Input: {0} | KeyDownCount: {1}",
                _rawInputOk ? "OK" : ("FAILED(" + _rawInputErr.ToString() + ")"),
                Interlocked.Read(ref _rawKeyDownCount)));
            sb.AppendLine();
            sb.AppendLine("| 进程 | 控件类型 | 读取模式 | 密码框 | 上屏次数 | 30ms变化 | 60ms变化 | 120ms变化 | 任一变化 | P50(ms) | P95(ms) | 异常 | 超时 |");
            sb.AppendLine("| :--- | :--- | :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");

            lock (_statsLock)
            {
                foreach (BucketStats b in _buckets.Values)
                {
                    List<double> sorted = new List<double>(b.LatenciesMs);
                    sorted.Sort();
                    double p50 = Percentile(sorted, 0.50);
                    double p95 = Percentile(sorted, 0.95);
                    sb.AppendLine(string.Format(
                        "| {0} | {1} | {2} | {3} | {4} | {5}/{4} | {6}/{4} | {7}/{4} | {8}/{4} | {9} | {10} | {11} | {12} |",
                        b.ProcessName,
                        b.ControlType,
                        b.LastPattern,
                        b.IsPassword ? "是" : "否",
                        b.Commits,
                        b.Hit30,
                        b.Hit60,
                        b.Hit120,
                        b.HitAny,
                        sorted.Count > 0 ? p50.ToString("0.0") : "-",
                        sorted.Count > 0 ? p95.ToString("0.0") : "-",
                        b.Exceptions,
                        b.Timeouts));
                }
            }

            try
            {
                Clipboard.SetText(sb.ToString());
                lock (_liveLock)
                {
                    _liveLastTapLine = "已复制纯数字统计表到剪贴板（无任何原文或键值）";
                }
            }
            catch
            {
                lock (_liveLock)
                {
                    _liveLastTapLine = "复制统计表失败，请重试";
                }
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            EnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            ProbeForm form = new ProbeForm();
            form.CreateControl();
            NativeMethods.ShowWindow(form.Handle, NativeMethods.SW_SHOWNOACTIVATE);
            NativeMethods.SetWindowPos(
                form.Handle,
                NativeMethods.HWND_TOPMOST,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);

            Application.Run(form);
        }

        private static void EnableDpiAwareness()
        {
            try
            {
                if (!NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2))
                {
                    NativeMethods.SetProcessDPIAware();
                }
            }
            catch
            {
                try { NativeMethods.SetProcessDPIAware(); } catch { }
            }
        }
    }
}
