using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using SwearTracker.Core;

namespace SwearTracker.Helper
{
    public enum ProcessPolicyResult
    {
        Allowed = 0,
        NotWhitelisted = 1,
        BlockedPermanent = 2,
        BlockedSelf = 3,
        BlockedUnknown = 4
    }

    public enum FocusMode
    {
        UnknownUnsafe = 0,
        BlockedPermanent = 1,
        BlockedNotWhitelisted = 2,
        BlockedPassword = 3,
        UiaReadable = 4,
        UiaUnreadableSafe = 5
    }

    public sealed class MonitorStatusSnapshot
    {
        public string activeFocusApp { get; set; }
        public string activeFocusMode { get; set; }
        public long rawKeyDownCount { get; set; }
        public long uiaReads { get; set; }
        public List<string> recentSeenApps { get; set; }
        public List<string> blockedApps { get; set; }

        public MonitorStatusSnapshot()
        {
            recentSeenApps = new List<string>();
            blockedApps = new List<string>();
        }
    }

    public sealed class InputMonitor : IDisposable
    {
        private const int TapTimeoutMs = 500;
        private const int RawIdleFlushMs = 350;
        private const int IdleUiaCheckMs = 180;
        private const int PeriodicBaselineMs = 320;
        private const int MaxRawBufferChars = 120;
        private const int MaxRecentApps = 25;
        private const string DashboardTitleMarker = "激情工作 · 脏话成就系统";
        private static readonly int[] TapDelaysMs = new int[] { 15, 55 };
        private static readonly int[] EnterTapDelaysMs = new int[] { 0, 25 };

        private static readonly HashSet<string> PermanentBlocklist = new HashSet<string>(
            new string[]
            {
                // Terminals & shells (fail-closed)
                "cmd", "powershell", "pwsh", "windowsterminal", "wt", "conhost",
                "mintty", "bash", "wsl", "git-bash", "putty", "kitty", "alacritty",
                "wezterm-gui", "hyper", "tabby", "xshell", "securecrt", "mobaxterm", "winscp",
                // Password managers & credential / security UI (fail-closed)
                "keepass", "keepassxc", "1password", "bitwarden", "enpass", "dashlane",
                "lastpass", "credentialuibroker", "consent", "logonui", "lockapp",
                "mstsc", "vmconnect", "anydesk", "teamviewer"
            },
            StringComparer.OrdinalIgnoreCase);

        private sealed class CommitSignal
        {
            public long Seq;
            public long T0Ticks;
            public IntPtr ForegroundHwnd;
            public bool RefreshOnly;
            public bool IsEnter;
        }

        private sealed class UiaReadSnapshot
        {
            public string ProcessName;
            public string ControlType;
            public string RuntimeIdKey;
            public bool IsPassword;
            public bool Readable;
            public string TailText;
            public bool TimedOut;
            public bool HasException;
        }

        private readonly StateStore _store;
        private readonly Action<MatchResult, string, string, string, string> _onMatchCallback;
        private readonly int _selfPid;
        private readonly ConcurrentDictionary<int, string> _pidNameCache = new ConcurrentDictionary<int, string>();

        private readonly object _commitLock = new object();
        private CommitSignal _latestCommit;
        private CommitSignal _pendingEnterCommit;
        private long _commitSeqCounter;
        private readonly AutoResetEvent _workerWake = new AutoResetEvent(false);
        private volatile bool _running = true;
        private readonly Thread _mtaWorker;

        private readonly object _rawLock = new object();
        private readonly StringBuilder _rawBuffer = new StringBuilder(128);
        private IntPtr _rawBufferHwnd = IntPtr.Zero;
        private string _rawBufferApp = string.Empty;
        private long _lastRawKeyTicks;
        private bool _rawFlushRequested;
        private bool _rawSoftFlushRequested;
        private IntPtr _lastKeyHwnd = IntPtr.Zero;
        private long _lastTypingTicks;
        private long _lastPeriodicBaselineTicks;
        private volatile bool _idleUiaCheckPending;

        private readonly object _statusLock = new object();
        private string _activeFocusApp = string.Empty;
        private volatile FocusMode _focusMode = FocusMode.UnknownUnsafe;
        private IntPtr _verifiedSafeHwnd = IntPtr.Zero;
        private readonly List<string> _recentSeenApps = new List<string>();
        private long _rawKeyDownCount;
        private long _uiaReadCount;

        // Baseline state (owned exclusively by MTA worker thread)
        private IntPtr _baseHwnd = IntPtr.Zero;
        private string _baseRuntimeId = string.Empty;
        private string _baseTail = string.Empty;

        public InputMonitor(
            StateStore store,
            Action<MatchResult, string, string, string, string> onMatchCallback)
        {
            if (store == null) throw new ArgumentNullException("store");
            _store = store;
            _onMatchCallback = onMatchCallback;
            _selfPid = Process.GetCurrentProcess().Id;

            _mtaWorker = new Thread(MtaWorkerLoop);
            _mtaWorker.IsBackground = true;
            _mtaWorker.SetApartmentState(ApartmentState.MTA);
            _mtaWorker.Start();
        }

        public static bool IsPermanentlyBlockedProcess(string procName)
        {
            if (string.IsNullOrWhiteSpace(procName)) return true;
            string norm = NormalizeProcName(procName);
            return PermanentBlocklist.Contains(norm);
        }

        public static List<string> GetPermanentBlocklist()
        {
            List<string> list = new List<string>(PermanentBlocklist);
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        public static bool IsSelfDashboardTitle(string windowTitle)
        {
            if (string.IsNullOrEmpty(windowTitle)) return false;
            return windowTitle.IndexOf(DashboardTitleMarker, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string NormalizeProcName(string procName)
        {
            if (string.IsNullOrWhiteSpace(procName)) return string.Empty;
            string s = procName.Trim().ToLowerInvariant();
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(0, s.Length - 4);
            }
            return s;
        }

        public static ProcessPolicyResult EvaluateProcessPolicy(
            string procName,
            string windowTitle,
            IList<string> allowedApps)
        {
            return EvaluateProcessPolicy(procName, windowTitle, allowedApps, false);
        }

        public static ProcessPolicyResult EvaluateProcessPolicy(
            string procName,
            string windowTitle,
            IList<string> allowedApps,
            bool monitorAllApps)
        {
            string norm = NormalizeProcName(procName);
            if (string.IsNullOrEmpty(norm))
            {
                return ProcessPolicyResult.BlockedUnknown;
            }
            if (IsSelfDashboardTitle(windowTitle))
            {
                return ProcessPolicyResult.BlockedSelf;
            }
            if (PermanentBlocklist.Contains(norm))
            {
                return ProcessPolicyResult.BlockedPermanent;
            }
            if (monitorAllApps)
            {
                return ProcessPolicyResult.Allowed;
            }
            if (allowedApps == null || allowedApps.Count == 0)
            {
                return ProcessPolicyResult.NotWhitelisted;
            }
            for (int i = 0; i < allowedApps.Count; i++)
            {
                if (string.Equals(NormalizeProcName(allowedApps[i]), norm, StringComparison.OrdinalIgnoreCase))
                {
                    return ProcessPolicyResult.Allowed;
                }
            }
            return ProcessPolicyResult.NotWhitelisted;
        }

        public static bool ShouldAcceptRawBufferForMode(FocusMode mode)
        {
            return mode == FocusMode.UiaUnreadableSafe;
        }

        public static bool ShouldFallbackRawAfterEmptyEnter(
            FocusMode mode,
            bool isEnter,
            bool uiaDeltaFound,
            bool verifiedSafeHwnd)
        {
            return isEnter
                && !uiaDeltaFound
                && verifiedSafeHwnd
                && (mode == FocusMode.UiaReadable || mode == FocusMode.UiaUnreadableSafe);
        }

        /// <summary>
        /// Computes newly inserted text delta between prevTail and currTail with up to 8 chars of prefix context
        /// so multi-char words split across two commits still match, while FilterNewHits prevents re-counting.
        /// </summary>
        public static bool ExtractDeltaWithContext(
            string prevTail,
            string currTail,
            out string contextWindow,
            out int prefixLen)
        {
            contextWindow = string.Empty;
            prefixLen = 0;

            if (string.IsNullOrEmpty(currTail)) return false;
            if (string.Equals(prevTail, currTail, StringComparison.Ordinal)) return false;

            if (string.IsNullOrEmpty(prevTail))
            {
                contextWindow = currTail;
                prefixLen = 0;
                return true;
            }

            // Pure deletion (user backspaced or truncated text) -> do not match
            if (prevTail.StartsWith(currTail, StringComparison.Ordinal) ||
                prevTail.EndsWith(currTail, StringComparison.Ordinal))
            {
                return false;
            }

            // Longest overlap: suffix of prevTail == prefix of currTail
            int maxOverlap = Math.Min(prevTail.Length, currTail.Length);
            int overlap = 0;
            for (int k = maxOverlap; k >= 1; k--)
            {
                if (prevTail.EndsWith(currTail.Substring(0, k), StringComparison.Ordinal))
                {
                    overlap = k;
                    break;
                }
            }

            if (overlap >= currTail.Length)
            {
                return false;
            }

            string delta = currTail.Substring(overlap);
            if (string.IsNullOrEmpty(delta))
            {
                return false;
            }

            string prefix = string.Empty;
            if (overlap > 0)
            {
                int pLen = Math.Min(8, prevTail.Length);
                prefix = prevTail.Substring(prevTail.Length - pLen, pLen);
            }

            contextWindow = prefix + delta;
            prefixLen = prefix.Length;
            return true;
        }

        public static MatchResult FilterNewHits(MatchResult fullMatch, int prefixLen)
        {
            MatchResult filtered = new MatchResult();
            if (fullMatch == null || fullMatch.hits == null) return filtered;

            int total = 0;
            for (int i = 0; i < fullMatch.hits.Count; i++)
            {
                MatchHit h = fullMatch.hits[i];
                if (h != null && (h.startIndex + h.length) > prefixLen)
                {
                    filtered.hits.Add(h);
                    total += h.points;
                }
            }
            filtered.totalPassion = total;
            return filtered;
        }

        public MonitorStatusSnapshot GetStatusSnapshot()
        {
            MonitorStatusSnapshot snap = new MonitorStatusSnapshot();
            lock (_statusLock)
            {
                snap.activeFocusApp = _activeFocusApp;
                snap.activeFocusMode = _focusMode.ToString();
                snap.recentSeenApps = new List<string>(_recentSeenApps);
            }
            snap.rawKeyDownCount = Interlocked.Read(ref _rawKeyDownCount);
            snap.uiaReads = Interlocked.Read(ref _uiaReadCount);
            snap.blockedApps = GetPermanentBlocklist();
            return snap;
        }

        public void HandleRawInputMessage(IntPtr hRawInput)
        {
            if (!_running) return;

            TrackerSettings settings = _store.GetSettingsSnapshot();
            if (!settings.monitoringEnabled)
            {
                ClearRawBuffer();
                return;
            }

            uint size = 0;
            uint headerSize = (uint)Marshal.SizeOf(typeof(NativeMethods.RAWINPUTHEADER));
            if (NativeMethods.GetRawInputData(hRawInput, NativeMethods.RID_INPUT, IntPtr.Zero, ref size, headerSize) != 0)
            {
                return;
            }
            if (size == 0 || size > 4096) return;

            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                uint read = NativeMethods.GetRawInputData(hRawInput, NativeMethods.RID_INPUT, buffer, ref size, headerSize);
                if (read != size) return;

                NativeMethods.RAWINPUT raw = (NativeMethods.RAWINPUT)Marshal.PtrToStructure(buffer, typeof(NativeMethods.RAWINPUT));
                if (raw.header.dwType != NativeMethods.RIM_TYPEKEYBOARD) return;

                bool isKeyDown = (raw.keyboard.Flags & NativeMethods.RI_KEY_BREAK) == 0;
                if (!isKeyDown) return;

                Interlocked.Increment(ref _rawKeyDownCount);

                // Ignore shortcuts with Ctrl / Alt / Win held
                if (NativeMethods.IsModifierHeld()) return;

                ushort vkey = raw.keyboard.VKey;
                IntPtr fgHwnd = NativeMethods.GetForegroundWindow();

                // Fast non-UIA process policy check on foreground window
                string fastProcName;
                if (!IsForegroundAllowedFast(fgHwnd, settings, out fastProcName))
                {
                    ClearRawBuffer();
                    return;
                }

                // Navigation keys: refresh baseline silently, never match
                if (IsNavigationKey(vkey))
                {
                    EnqueueSignal(fgHwnd, true, false);
                    return;
                }

                // Immediately establish UIA baseline + non-password proof on first key in a new window
                if (fgHwnd != _lastKeyHwnd)
                {
                    _lastKeyHwnd = fgHwnd;
                    EnqueueSignal(fgHwnd, true, false);
                }

                // Accumulate Raw buffer for allowed non-password foreground windows;
                // actual matching is strictly gated on verified non-password UIA state
                if (_focusMode != FocusMode.BlockedPassword)
                {
                    AppendRawKey(vkey, fgHwnd, fastProcName);
                }

                if ((vkey >= 0x41 && vkey <= 0x5A) || vkey == NativeMethods.VK_BACK)
                {
                    Interlocked.Exchange(ref _lastTypingTicks, Stopwatch.GetTimestamp());
                    _idleUiaCheckPending = true;
                }

                if (IsCommitTriggerKey(vkey))
                {
                    bool isEnter = (vkey == NativeMethods.VK_RETURN);
                    EnqueueSignal(fgHwnd, false, isEnter);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private bool IsForegroundAllowedFast(IntPtr fgHwnd, TrackerSettings settings, out string procName)
        {
            procName = string.Empty;
            if (fgHwnd == IntPtr.Zero) return false;

            uint pid = 0;
            NativeMethods.GetWindowThreadProcessId(fgHwnd, out pid);
            if (pid == 0 || (int)pid == _selfPid) return false;

            procName = GetProcessNameCached((int)pid);
            string title = NativeMethods.SafeGetWindowTitle(fgHwnd);
            ProcessPolicyResult policy = EvaluateProcessPolicy(procName, title, settings.allowedApps, settings.monitorAllApps);
            if (policy == ProcessPolicyResult.Allowed)
            {
                RecordRecentApp(procName);
                return true;
            }
            if (policy == ProcessPolicyResult.NotWhitelisted)
            {
                RecordRecentApp(procName);
            }
            return false;
        }

        private void AppendRawKey(ushort vkey, IntPtr fgHwnd, string procName)
        {
            bool triggerFlush = false;
            lock (_rawLock)
            {
                if (_rawBufferHwnd != fgHwnd)
                {
                    if (_rawBuffer.Length > 0 && ShouldAcceptRawBufferForMode(_focusMode))
                    {
                        _rawFlushRequested = true;
                        triggerFlush = true;
                    }
                    else
                    {
                        _rawBuffer.Length = 0;
                        _rawBufferHwnd = fgHwnd;
                        _rawBufferApp = procName ?? string.Empty;
                        _rawFlushRequested = false;
                    }
                }
                else if (string.IsNullOrEmpty(_rawBufferApp) && !string.IsNullOrEmpty(procName))
                {
                    _rawBufferApp = procName;
                }

                if (!triggerFlush)
                {
                    if (vkey >= 0x41 && vkey <= 0x5A)
                    {
                        _rawBuffer.Append((char)('a' + (vkey - 0x41)));
                        _lastRawKeyTicks = Stopwatch.GetTimestamp();
                    }
                    else if (vkey == NativeMethods.VK_BACK)
                    {
                        _rawBuffer.Append('\b');
                        _lastRawKeyTicks = Stopwatch.GetTimestamp();
                    }
                    else if (vkey == NativeMethods.VK_SPACE || (vkey >= 0x31 && vkey <= 0x39))
                    {
                        _rawBuffer.Append(' ');
                        _lastRawKeyTicks = Stopwatch.GetTimestamp();
                        if (_rawBuffer.Length >= 2 && ShouldAcceptRawBufferForMode(_focusMode))
                        {
                            _rawSoftFlushRequested = true;
                            triggerFlush = true;
                        }
                    }
                    else if (vkey == NativeMethods.VK_RETURN || vkey == NativeMethods.VK_TAB || IsOemPunctuation(vkey))
                    {
                        if (_rawBuffer.Length > 0 && ShouldAcceptRawBufferForMode(_focusMode))
                        {
                            _rawFlushRequested = true;
                            triggerFlush = true;
                        }
                    }

                    if (_rawBuffer.Length >= MaxRawBufferChars)
                    {
                        if (ShouldAcceptRawBufferForMode(_focusMode))
                        {
                            _rawFlushRequested = true;
                            triggerFlush = true;
                        }
                        else
                        {
                            // Keep sliding tail while waiting for UIA
                            _rawBuffer.Remove(0, _rawBuffer.Length - 64);
                        }
                    }
                }
            }

            if (triggerFlush)
            {
                _workerWake.Set();
            }
        }

        private void ClearRawBuffer()
        {
            lock (_rawLock)
            {
                _rawBuffer.Length = 0;
                _rawFlushRequested = false;
                _rawSoftFlushRequested = false;
                _lastRawKeyTicks = 0;
            }
        }

        private void EnqueueSignal(IntPtr fgHwnd, bool refreshOnly, bool isEnter)
        {
            CommitSignal sig = new CommitSignal();
            sig.T0Ticks = Stopwatch.GetTimestamp();
            sig.ForegroundHwnd = fgHwnd;
            sig.RefreshOnly = refreshOnly;
            sig.IsEnter = isEnter;

            lock (_commitLock)
            {
                if (isEnter)
                {
                    sig.Seq = Interlocked.Read(ref _commitSeqCounter);
                    _pendingEnterCommit = sig;
                }
                else
                {
                    sig.Seq = Interlocked.Increment(ref _commitSeqCounter);
                    _latestCommit = sig;
                }
            }
            _workerWake.Set();
        }

        private static bool IsNavigationKey(ushort vkey)
        {
            // PgUp(0x21), PgDn(0x22), End(0x23), Home(0x24), Left(0x25), Up(0x26), Right(0x27), Down(0x28)
            return vkey >= 0x21 && vkey <= 0x28;
        }

        private static bool IsOemPunctuation(ushort vkey)
        {
            return (vkey >= 0xBA && vkey <= 0xC0)
                || (vkey >= 0xDB && vkey <= 0xDF)
                || vkey == 0xE2;
        }

        private static bool IsCommitTriggerKey(ushort vkey)
        {
            if (vkey == NativeMethods.VK_SPACE || vkey == NativeMethods.VK_RETURN) return true;
            if (vkey >= 0x31 && vkey <= 0x39) return true;
            return IsOemPunctuation(vkey);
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
                    else if (_pendingEnterCommit != null)
                    {
                        sig = _pendingEnterCommit;
                        _pendingEnterCommit = null;
                    }
                }

                if (sig != null)
                {
                    ProcessCommitSignal(sig);
                    CheckAndFlushRawBuffer(false, false);
                    continue;
                }

                bool signaled = _workerWake.WaitOne(80);
                if (!_running) break;

                if (signaled)
                {
                    CheckAndFlushRawBuffer(false, false);
                }
                else
                {
                    long nowTicks = Stopwatch.GetTimestamp();
                    bool runIdleDelta = false;
                    if (_idleUiaCheckPending)
                    {
                        long lastTicks = Interlocked.Read(ref _lastTypingTicks);
                        if (lastTicks > 0)
                        {
                            double idleMs = (nowTicks - lastTicks) * 1000.0 / Stopwatch.Frequency;
                            if (idleMs >= IdleUiaCheckMs)
                            {
                                _idleUiaCheckPending = false;
                                runIdleDelta = true;
                            }
                        }
                    }

                    double sincePeriodicMs = _lastPeriodicBaselineTicks == 0
                        ? PeriodicBaselineMs
                        : (nowTicks - _lastPeriodicBaselineTicks) * 1000.0 / Stopwatch.Frequency;
                    if (runIdleDelta || sincePeriodicMs >= PeriodicBaselineMs)
                    {
                        _lastPeriodicBaselineTicks = nowTicks;
                        RefreshBaselineIfNeeded(runIdleDelta);
                    }
                    CheckAndFlushRawBuffer(true, false);
                }
            }
        }

        private bool CheckForegroundPolicy(IntPtr fgHwnd, TrackerSettings settings, out string procName)
        {
            procName = string.Empty;
            if (fgHwnd == IntPtr.Zero)
            {
                UpdateFocusStatus(string.Empty, FocusMode.UnknownUnsafe, IntPtr.Zero);
                return false;
            }

            uint pid = 0;
            NativeMethods.GetWindowThreadProcessId(fgHwnd, out pid);
            if (pid == 0 || (int)pid == _selfPid)
            {
                UpdateFocusStatus(string.Empty, FocusMode.BlockedPermanent, IntPtr.Zero);
                return false;
            }

            procName = GetProcessNameCached((int)pid);
            string title = NativeMethods.SafeGetWindowTitle(fgHwnd);
            ProcessPolicyResult policy = EvaluateProcessPolicy(procName, title, settings.allowedApps, settings.monitorAllApps);

            if (policy == ProcessPolicyResult.BlockedPermanent)
            {
                UpdateFocusStatus(procName, FocusMode.BlockedPermanent, IntPtr.Zero);
                ClearRawBuffer();
                return false;
            }
            if (policy == ProcessPolicyResult.BlockedSelf)
            {
                UpdateFocusStatus(procName, FocusMode.BlockedPermanent, IntPtr.Zero);
                ClearRawBuffer();
                return false;
            }
            if (policy == ProcessPolicyResult.BlockedUnknown)
            {
                UpdateFocusStatus(string.Empty, FocusMode.UnknownUnsafe, IntPtr.Zero);
                ClearRawBuffer();
                return false;
            }

            RecordRecentApp(procName);

            if (policy == ProcessPolicyResult.NotWhitelisted)
            {
                UpdateFocusStatus(procName, FocusMode.BlockedNotWhitelisted, IntPtr.Zero);
                ClearRawBuffer();
                return false;
            }

            return true;
        }

        private void RefreshBaselineIfNeeded(bool evaluateDelta)
        {
            TrackerSettings settings = _store.GetSettingsSnapshot();
            if (!settings.monitoringEnabled)
            {
                ClearRawBuffer();
                return;
            }

            IntPtr fg = NativeMethods.GetForegroundWindow();
            string procName;
            if (!CheckForegroundPolicy(fg, settings, out procName))
            {
                return;
            }

            UiaReadSnapshot snap = ExecuteUiaReadWithTimeout(TapTimeoutMs);
            bool deltaFound;
            ApplyFocusSnapshotToState(fg, procName, snap, evaluateDelta, out deltaFound);
        }

        private void ProcessCommitSignal(CommitSignal sig)
        {
            TrackerSettings settings = _store.GetSettingsSnapshot();
            if (!settings.monitoringEnabled)
            {
                ClearRawBuffer();
                return;
            }

            string procName;
            if (!CheckForegroundPolicy(sig.ForegroundHwnd, settings, out procName))
            {
                return;
            }

            if (sig.RefreshOnly)
            {
                UiaReadSnapshot rSnap = ExecuteUiaReadWithTimeout(TapTimeoutMs);
                bool unused;
                ApplyFocusSnapshotToState(sig.ForegroundHwnd, procName, rSnap, false, out unused);
                return;
            }

            int[] delays = sig.IsEnter ? EnterTapDelaysMs : TapDelaysMs;
            bool anyDeltaFound = false;

            for (int i = 0; i < delays.Length; i++)
            {
                if (!_running) return;
                if (!sig.IsEnter && Interlocked.Read(ref _commitSeqCounter) != sig.Seq)
                {
                    return;
                }

                int targetMs = delays[i];
                if (targetMs > 0)
                {
                    double elapsedSinceT0 = (Stopwatch.GetTimestamp() - sig.T0Ticks) * 1000.0 / Stopwatch.Frequency;
                    int remain = (int)Math.Ceiling(targetMs - elapsedSinceT0);
                    if (remain > 0)
                    {
                        Thread.Sleep(remain);
                    }
                }

                if (!_running || (!sig.IsEnter && Interlocked.Read(ref _commitSeqCounter) != sig.Seq))
                {
                    return;
                }

                UiaReadSnapshot snap = ExecuteUiaReadWithTimeout(TapTimeoutMs);
                bool deltaFound;
                ApplyFocusSnapshotToState(sig.ForegroundHwnd, procName, snap, true, out deltaFound);
                if (deltaFound)
                {
                    anyDeltaFound = true;
                }

                // If UIA confirmed unreadable/blocked, no need to wait for second tap
                if (!snap.Readable)
                {
                    break;
                }
            }

            // If Enter cleared the chat/AI input box before UIA could read it,
            // safely fall back to the verified non-password Raw buffer for this HWND (zero double counting)
            if (ShouldFallbackRawAfterEmptyEnter(_focusMode, sig.IsEnter, anyDeltaFound, IsVerifiedSafeHwnd(sig.ForegroundHwnd)))
            {
                CheckAndFlushRawBuffer(false, true);
            }
        }

        private void ApplyFocusSnapshotToState(
            IntPtr fgHwnd,
            string procName,
            UiaReadSnapshot snap,
            bool evaluateDelta,
            out bool deltaFound)
        {
            deltaFound = false;

            if (snap == null || snap.TimedOut || snap.HasException)
            {
                // Fail-closed: cannot prove non-password -> disable Raw and do not match
                UpdateFocusStatus(procName, FocusMode.UnknownUnsafe, IntPtr.Zero);
                ClearRawBuffer();
                return;
            }

            if (snap.IsPassword)
            {
                UpdateFocusStatus(procName, FocusMode.BlockedPassword, IntPtr.Zero);
                ClearRawBuffer();
                _baseHwnd = fgHwnd;
                _baseRuntimeId = snap.RuntimeIdKey;
                _baseTail = string.Empty;
                return;
            }

            if (!snap.Readable)
            {
                // UIA succeeded, IsPassword == false, Pattern == None -> Safe for Raw fallback
                if (_baseHwnd != fgHwnd)
                {
                    lock (_rawLock)
                    {
                        if (_rawBufferHwnd != fgHwnd)
                        {
                            _rawBufferHwnd = fgHwnd;
                            _rawBufferApp = procName;
                        }
                    }
                }
                UpdateFocusStatus(procName, FocusMode.UiaUnreadableSafe, fgHwnd);
                _baseHwnd = fgHwnd;
                _baseRuntimeId = snap.RuntimeIdKey;
                _baseTail = string.Empty;
                return;
            }

            // UIA readable & non-password verified
            UpdateFocusStatus(procName, FocusMode.UiaReadable, fgHwnd);

            string currTail = snap.TailText ?? string.Empty;
            bool sameControl = (fgHwnd == _baseHwnd)
                && !string.IsNullOrEmpty(snap.RuntimeIdKey)
                && string.Equals(snap.RuntimeIdKey, _baseRuntimeId, StringComparison.Ordinal);

            if (evaluateDelta && sameControl)
            {
                string contextWindow;
                int prefixLen;
                if (ExtractDeltaWithContext(_baseTail, currTail, out contextWindow, out prefixLen))
                {
                    deltaFound = true;
                    // UIA read the new text cleanly -> wipe Raw buffer immediately to guarantee zero double-counting
                    ClearRawBuffer();

                    TrackerSettings settings = _store.GetSettingsSnapshot();
                    List<LexiconEntry> customLex = _store.GetCustomLexiconSnapshot();
                    MatchResult full = SwearMatcher.Match(contextWindow, _store.Rules, settings, customLex, "uia");
                    MatchResult newHits = FilterNewHits(full, prefixLen);
                    if (newHits.hits.Count > 0 && _onMatchCallback != null)
                    {
                        string winKey = procName + "|" + snap.RuntimeIdKey;
                        _onMatchCallback(newHits, contextWindow, procName, winKey, "uia");
                    }
                }
            }

            _baseHwnd = fgHwnd;
            _baseRuntimeId = snap.RuntimeIdKey;
            _baseTail = currTail;
        }

        private void CheckAndFlushRawBuffer(bool idleCheckOnly, bool forceFallbackAfterEmptyEnter)
        {
            string bufToProcess = null;
            string appName = null;
            IntPtr bufHwnd = IntPtr.Zero;
            bool isSoftFlush = false;

            lock (_rawLock)
            {
                if (_rawBuffer.Length == 0)
                {
                    _rawFlushRequested = false;
                    _rawSoftFlushRequested = false;
                    return;
                }

                bool hardFlush = _rawFlushRequested || forceFallbackAfterEmptyEnter;
                if (!hardFlush && idleCheckOnly && _lastRawKeyTicks > 0)
                {
                    double idleMs = (Stopwatch.GetTimestamp() - _lastRawKeyTicks) * 1000.0 / Stopwatch.Frequency;
                    if (idleMs >= RawIdleFlushMs)
                    {
                        hardFlush = true;
                    }
                }

                if (!hardFlush && !_rawSoftFlushRequested) return;

                isSoftFlush = !hardFlush && _rawSoftFlushRequested;
                bufToProcess = _rawBuffer.ToString();
                appName = string.IsNullOrEmpty(_rawBufferApp) ? _activeFocusApp : _rawBufferApp;
                bufHwnd = _rawBufferHwnd;

                if (hardFlush)
                {
                    _rawBuffer.Length = 0;
                    _rawFlushRequested = false;
                    _rawSoftFlushRequested = false;
                    _lastRawKeyTicks = 0;
                }
                else
                {
                    _rawSoftFlushRequested = false;
                }
            }

            // Re-verify safe non-password proof on this exact HWND before matching
            bool modeOk = ShouldAcceptRawBufferForMode(_focusMode) || (forceFallbackAfterEmptyEnter && _focusMode == FocusMode.UiaReadable);
            if (!modeOk || !IsVerifiedSafeHwnd(bufHwnd))
            {
                return;
            }

            TrackerSettings settings = _store.GetSettingsSnapshot();
            if (!settings.monitoringEnabled) return;

            MatchResult res = PinyinMatcher.MatchRawBuffer(bufToProcess, _store.Rules, settings);
            if (res.hits.Count > 0)
            {
                if (isSoftFlush)
                {
                    // Soft flush matched immediately on Space/1-9 -> clear consumed buffer
                    ClearRawBuffer();
                }
                if (_onMatchCallback != null)
                {
                    string src = res.hits[0].source ?? "raw_pinyin";
                    string winKey = (appName ?? "unknown") + "|raw|" + bufHwnd.ToInt64().ToString();
                    _onMatchCallback(res, bufToProcess, appName ?? "unknown", winKey, src);
                }
            }
        }

        private UiaReadSnapshot ExecuteUiaReadWithTimeout(int timeoutMs)
        {
            Interlocked.Increment(ref _uiaReadCount);
            UiaReadSnapshot result = null;
            ManualResetEventSlim done = new ManualResetEventSlim(false);

            ThreadPool.QueueUserWorkItem(delegate
            {
                result = ReadFocusedElementCore();
                try { done.Set(); } catch { }
            });

            bool finished = done.Wait(timeoutMs);
            if (!finished)
            {
                // Intentionally do NOT dispose `done` on timeout so late ThreadPool write never throws ObjectDisposedException
                UiaReadSnapshot to = new UiaReadSnapshot();
                to.TimedOut = true;
                return to;
            }

            done.Dispose();
            return result ?? new UiaReadSnapshot { HasException = true };
        }

        private UiaReadSnapshot ReadFocusedElementCore()
        {
            UiaReadSnapshot snap = new UiaReadSnapshot();
            snap.ProcessName = string.Empty;
            snap.ControlType = "Unknown";
            snap.RuntimeIdKey = string.Empty;

            try
            {
                AutomationElement el = AutomationElement.FocusedElement;
                if (el == null)
                {
                    snap.HasException = true;
                    return snap;
                }

                int pid = el.Current.ProcessId;
                snap.ProcessName = GetProcessNameCached(pid);

                ControlType ct = el.Current.ControlType;
                string ctName = ct != null ? ct.ProgrammaticName : "Unknown";
                if (ctName.StartsWith("ControlType.", StringComparison.Ordinal))
                {
                    ctName = ctName.Substring("ControlType.".Length);
                }
                snap.ControlType = ctName;

                int[] rid = el.GetRuntimeId();
                if (rid != null && rid.Length > 0)
                {
                    snap.RuntimeIdKey = string.Join(".", rid);
                }

                if (el.Current.IsPassword)
                {
                    snap.IsPassword = true;
                    snap.Readable = false;
                    return snap;
                }

                // Heuristic password check BEFORE reading patterns
                string name = el.Current.Name ?? string.Empty;
                string autoId = el.Current.AutomationId ?? string.Empty;
                if (LooksLikePasswordLabel(name) || LooksLikePasswordLabel(autoId))
                {
                    snap.IsPassword = true;
                    snap.Readable = false;
                    return snap;
                }

                // Non-password is now proven. Isolate pattern-read exceptions so Chromium/Electron
                // controls that throw on TextPattern gracefully fall back to UiaUnreadableSafe.

                // 1. Prefer TextPattern: read only last 64 chars before caret (or document tail)
                try
                {
                    object patObj;
                    if (el.TryGetCurrentPattern(TextPattern.Pattern, out patObj))
                    {
                        TextPattern tp = patObj as TextPattern;
                        if (tp != null)
                        {
                            TextPatternRange[] sel = null;
                            try { sel = tp.GetSelection(); } catch { }
                            if (sel != null && sel.Length > 0)
                            {
                                TextPatternRange r = sel[0].Clone();
                                r.MoveEndpointByRange(TextPatternRangeEndpoint.End, sel[0], TextPatternRangeEndpoint.Start);
                                r.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -64);
                                string tail = r.GetText(64);
                                if (tail != null)
                                {
                                    snap.Readable = true;
                                    snap.TailText = tail;
                                    return snap;
                                }
                            }
                            else if (tp.DocumentRange != null)
                            {
                                TextPatternRange docTail = tp.DocumentRange.Clone();
                                docTail.MoveEndpointByRange(TextPatternRangeEndpoint.Start, docTail, TextPatternRangeEndpoint.End);
                                docTail.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -64);
                                string tail = docTail.GetText(64);
                                if (tail != null)
                                {
                                    snap.Readable = true;
                                    snap.TailText = tail;
                                    return snap;
                                }
                            }
                        }
                    }
                }
                catch
                {
                }

                // 2. Fallback ValuePattern (skip Document to avoid pulling giant text)
                try
                {
                    object patObj;
                    if (ct != ControlType.Document && el.TryGetCurrentPattern(ValuePattern.Pattern, out patObj))
                    {
                        ValuePattern vp = patObj as ValuePattern;
                        if (vp != null)
                        {
                            string val = vp.Current.Value;
                            if (val != null)
                            {
                                snap.Readable = true;
                                snap.TailText = val.Length > 64 ? val.Substring(val.Length - 64) : val;
                                return snap;
                            }
                        }
                    }
                }
                catch
                {
                }

                snap.Readable = false;
                return snap;
            }
            catch
            {
                snap.HasException = true;
                return snap;
            }
        }

        private static bool LooksLikePasswordLabel(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            return s.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("passcode", StringComparison.OrdinalIgnoreCase) >= 0
                || s.IndexOf("密码", StringComparison.Ordinal) >= 0;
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
                    name = NormalizeProcName(p.ProcessName);
                }
            }
            catch
            {
                // Fail-closed: elevated/inaccessible process returns empty string
                return string.Empty;
            }
            if (!string.IsNullOrEmpty(name))
            {
                _pidNameCache[pid] = name;
            }
            return name;
        }

        private void UpdateFocusStatus(string appName, FocusMode mode, IntPtr verifiedSafeHwnd)
        {
            lock (_statusLock)
            {
                _activeFocusApp = appName ?? string.Empty;
                _focusMode = mode;
                _verifiedSafeHwnd = verifiedSafeHwnd;
            }
        }

        private bool IsVerifiedSafeHwnd(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            lock (_statusLock)
            {
                return _verifiedSafeHwnd == hwnd;
            }
        }

        private void RecordRecentApp(string procName)
        {
            if (string.IsNullOrEmpty(procName)) return;
            lock (_statusLock)
            {
                for (int i = 0; i < _recentSeenApps.Count; i++)
                {
                    if (string.Equals(_recentSeenApps[i], procName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (i > 0)
                        {
                            _recentSeenApps.RemoveAt(i);
                            _recentSeenApps.Insert(0, procName);
                        }
                        return;
                    }
                }
                _recentSeenApps.Insert(0, procName);
                if (_recentSeenApps.Count > MaxRecentApps)
                {
                    _recentSeenApps.RemoveAt(_recentSeenApps.Count - 1);
                }
            }
        }

        public void Dispose()
        {
            _running = false;
            ClearRawBuffer();
            try { _workerWake.Set(); } catch { }
            try
            {
                if (_mtaWorker != null && _mtaWorker.IsAlive)
                {
                    _mtaWorker.Join(800);
                }
            }
            catch
            {
            }
            try { _workerWake.Dispose(); } catch { }
        }
    }
}
