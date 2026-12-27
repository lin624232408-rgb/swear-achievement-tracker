using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SwearTracker.Core;

namespace SwearTracker.Helper
{
    public static class HotkeyParser
    {
        public static bool TryParse(string spec, out uint modifiers, out uint vk, out string normalized)
        {
            modifiers = 0;
            vk = 0;
            normalized = string.Empty;

            if (string.IsNullOrWhiteSpace(spec))
            {
                return true; // disabled
            }

            string[] parts = spec.Split(new char[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                return false; // Require at least 1 modifier + 1 key
            }

            bool hasCtrl = false;
            bool hasAlt = false;
            bool hasShift = false;
            bool hasWin = false;
            string keyToken = null;

            for (int i = 0; i < parts.Length; i++)
            {
                string t = parts[i].Trim();
                if (t.Length == 0) continue;

                if (string.Equals(t, "Ctrl", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(t, "Control", StringComparison.OrdinalIgnoreCase))
                {
                    hasCtrl = true;
                }
                else if (string.Equals(t, "Alt", StringComparison.OrdinalIgnoreCase))
                {
                    hasAlt = true;
                }
                else if (string.Equals(t, "Shift", StringComparison.OrdinalIgnoreCase))
                {
                    hasShift = true;
                }
                else if (string.Equals(t, "Win", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(t, "Windows", StringComparison.OrdinalIgnoreCase))
                {
                    hasWin = true;
                }
                else
                {
                    if (keyToken != null) return false; // multiple non-modifier keys
                    keyToken = t;
                }
            }

            if (keyToken == null) return false;
            if (!hasCtrl && !hasAlt && !hasShift && !hasWin) return false;

            uint parsedVk;
            string normKey;
            if (!TryParseKeyToken(keyToken, out parsedVk, out normKey))
            {
                return false;
            }

            uint mods = NativeMethods.MOD_NOREPEAT;
            List<string> normParts = new List<string>();
            if (hasCtrl) { mods |= NativeMethods.MOD_CONTROL; normParts.Add("Ctrl"); }
            if (hasAlt) { mods |= NativeMethods.MOD_ALT; normParts.Add("Alt"); }
            if (hasShift) { mods |= NativeMethods.MOD_SHIFT; normParts.Add("Shift"); }
            if (hasWin) { mods |= NativeMethods.MOD_WIN; normParts.Add("Win"); }
            normParts.Add(normKey);

            modifiers = mods;
            vk = parsedVk;
            normalized = string.Join("+", normParts.ToArray());
            return true;
        }

        private static bool TryParseKeyToken(string token, out uint vk, out string normKey)
        {
            vk = 0;
            normKey = string.Empty;
            string u = token.ToUpperInvariant();

            if (u.Length == 1)
            {
                char c = u[0];
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                {
                    vk = (uint)c;
                    normKey = u;
                    return true;
                }
            }

            if (u.StartsWith("F", StringComparison.Ordinal) && u.Length >= 2 && u.Length <= 3)
            {
                int fNum;
                if (int.TryParse(u.Substring(1), out fNum) && fNum >= 1 && fNum <= 12)
                {
                    vk = (uint)(0x70 + (fNum - 1));
                    normKey = "F" + fNum.ToString();
                    return true;
                }
            }

            if (u == "SPACE") { vk = 0x20; normKey = "Space"; return true; }
            if (u == "PAUSE") { vk = 0x13; normKey = "Pause"; return true; }
            if (u == "INSERT") { vk = 0x2D; normKey = "Insert"; return true; }
            if (u == "DELETE") { vk = 0x2E; normKey = "Delete"; return true; }
            if (u == "HOME") { vk = 0x24; normKey = "Home"; return true; }
            if (u == "END") { vk = 0x23; normKey = "End"; return true; }
            if (u == "PAGEUP") { vk = 0x21; normKey = "PageUp"; return true; }
            if (u == "PAGEDOWN") { vk = 0x22; normKey = "PageDown"; return true; }

            return false;
        }
    }

    internal sealed class HiddenMessageWindow : Form
    {
        public const int HotkeyIdToggleMonitor = 1;
        public const int HotkeyIdOpenDashboard = 2;
        public const int HotkeyIdTestToast = 3;

        public Action<IntPtr> OnRawInput;
        public Action<int> OnHotkeyPressed;

        private readonly Dictionary<string, string> _hotkeyStatus = new Dictionary<string, string>(StringComparer.Ordinal);
        private bool _rawRegistered;

        public HiddenMessageWindow()
        {
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-32000, -32000);
            Size = new Size(1, 1);
            CreateHandle();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RegisterRawKeyboard();
        }

        private void RegisterRawKeyboard()
        {
            NativeMethods.RAWINPUTDEVICE[] rid = new NativeMethods.RAWINPUTDEVICE[1];
            rid[0].usUsagePage = 0x01;
            rid[0].usUsage = 0x06;
            rid[0].dwFlags = NativeMethods.RIDEV_INPUTSINK;
            rid[0].hwndTarget = Handle;

            _rawRegistered = NativeMethods.RegisterRawInputDevices(
                rid,
                1,
                (uint)Marshal.SizeOf(typeof(NativeMethods.RAWINPUTDEVICE)));
        }

        public bool IsRawRegistered { get { return _rawRegistered; } }

        public Dictionary<string, string> ApplyHotkeys(TrackerSettings settings)
        {
            if (InvokeRequired)
            {
                return (Dictionary<string, string>)Invoke(new Func<TrackerSettings, Dictionary<string, string>>(ApplyHotkeys), settings);
            }

            UnregisterAllHotkeys();
            _hotkeyStatus.Clear();

            RegisterOne(HotkeyIdToggleMonitor, "toggleMonitor", settings != null ? settings.hotkeyToggleMonitor : string.Empty);
            RegisterOne(HotkeyIdOpenDashboard, "openDashboard", settings != null ? settings.hotkeyOpenDashboard : string.Empty);
            RegisterOne(HotkeyIdTestToast, "testToast", settings != null ? settings.hotkeyTestToast : string.Empty);

            return new Dictionary<string, string>(_hotkeyStatus, StringComparer.Ordinal);
        }

        public Dictionary<string, string> GetHotkeyStatusCopy()
        {
            return new Dictionary<string, string>(_hotkeyStatus, StringComparer.Ordinal);
        }

        private void RegisterOne(int id, string name, string spec)
        {
            if (string.IsNullOrWhiteSpace(spec))
            {
                _hotkeyStatus[name] = "disabled";
                return;
            }
            uint mods;
            uint vk;
            string norm;
            if (!HotkeyParser.TryParse(spec, out mods, out vk, out norm))
            {
                _hotkeyStatus[name] = "invalid";
                return;
            }
            bool ok = NativeMethods.RegisterHotKey(Handle, id, mods, vk);
            _hotkeyStatus[name] = ok ? "ok" : "conflict";
        }

        public void UnregisterAllHotkeys()
        {
            if (!IsHandleCreated) return;
            try { NativeMethods.UnregisterHotKey(Handle, HotkeyIdToggleMonitor); } catch { }
            try { NativeMethods.UnregisterHotKey(Handle, HotkeyIdOpenDashboard); } catch { }
            try { NativeMethods.UnregisterHotKey(Handle, HotkeyIdTestToast); } catch { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_INPUT)
            {
                Action<IntPtr> h = OnRawInput;
                if (h != null) h(m.LParam);
                return;
            }
            if (m.Msg == NativeMethods.WM_HOTKEY)
            {
                Action<int> hk = OnHotkeyPressed;
                if (hk != null) hk(m.WParam.ToInt32());
                return;
            }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                UnregisterAllHotkeys();
            }
            base.Dispose(disposing);
        }
    }

    public sealed class HelperAppContext : ApplicationContext
    {
        private readonly string _projectRoot;
        private readonly int _port;
        private readonly DateTime _startedUtc;
        private readonly StateStore _store;
        private readonly HiddenMessageWindow _msgWin;
        private readonly ToastManager _toastManager;
        private readonly InputMonitor _monitor;
        private readonly LocalHttpServer _server;
        private readonly NotifyIcon _trayIcon;
        private readonly Icon _programmaticIcon;
        private readonly IntPtr _programmaticHIcon;
        private readonly ToolStripMenuItem _miToggleMonitor;
        private readonly ToolStripMenuItem _miStatsInfo;
        private readonly ToolStripMenuItem _miStartup;
        private bool _exited;

        public LocalHttpServer Server { get { return _server; } }
        public StateStore Store { get { return _store; } }
        public ToastManager Toasts { get { return _toastManager; } }

        public HelperAppContext(string projectRoot, int port, string dataDirOverride, bool enableHotkeys)
        {
            _projectRoot = projectRoot;
            _port = port;
            _startedUtc = DateTime.UtcNow;

            string rulesPath = Path.Combine(_projectRoot, "core", "rules.json");
            RulesConfig rules = RulesLoader.LoadFromFile(rulesPath);

            _store = new StateStore(rules, dataDirOverride);
            _msgWin = new HiddenMessageWindow();
            _toastManager = new ToastManager(_msgWin);

            _monitor = new InputMonitor(_store, OnMonitorHitsDetected);
            _msgWin.OnRawInput = _monitor.HandleRawInputMessage;
            _msgWin.OnHotkeyPressed = OnHotkeyPressed;

            if (enableHotkeys)
            {
                _msgWin.ApplyHotkeys(_store.GetSettingsSnapshot());
            }

            _server = new LocalHttpServer(_port, _projectRoot, _store);
            _server.GetStatusProvider = BuildStatusPayload;
            _server.OnSettingsUpdated = OnSettingsUpdated;
            _server.OnMonitoringChanged = OnMonitoringChanged;
            _server.OnTestToastRequested = TriggerTestToast;
            _server.OnAchievementsUnlocked = OnAchievementsUnlocked;
            _server.Start();

            // Build tray icon & menu
            _programmaticIcon = CreateTrayIcon(out _programmaticHIcon);
            ContextMenuStrip menu = new ContextMenuStrip();

            ToolStripMenuItem miOpen = new ToolStripMenuItem("打开 Web 控制台");
            miOpen.Font = new Font(miOpen.Font, FontStyle.Bold);
            miOpen.Click += delegate { OpenDashboard(); };

            _miToggleMonitor = new ToolStripMenuItem("暂停监听");
            _miToggleMonitor.Click += delegate { ToggleMonitorAction(); };

            ToolStripMenuItem miTestToast = new ToolStripMenuItem("试听 Steam 成就弹窗");
            miTestToast.Click += delegate { TriggerTestToast(); };

            _miStatsInfo = new ToolStripMenuItem("今日: 0 次 · 累计: 0 次 · 成就: 0/19");
            _miStatsInfo.Enabled = false;

            ToolStripMenuItem miOpenData = new ToolStripMenuItem("打开数据目录");
            miOpenData.Click += delegate
            {
                try { Process.Start("explorer.exe", _store.DataDir); } catch { }
            };

            _miStartup = new ToolStripMenuItem("开机自启动");
            _miStartup.CheckOnClick = false;
            _miStartup.Click += delegate { ToggleStartupAction(); };

            ToolStripMenuItem miExit = new ToolStripMenuItem("退出");
            miExit.Click += delegate { ExitApplication(); };

            menu.Items.Add(miOpen);
            menu.Items.Add(_miToggleMonitor);
            menu.Items.Add(miTestToast);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_miStatsInfo);
            menu.Items.Add(miOpenData);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_miStartup);
            menu.Items.Add(miExit);
            menu.Opening += delegate { RefreshTrayMenuState(); };

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = _programmaticIcon;
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate { OpenDashboard(); };
            RefreshTrayMenuState();
        }

        private void OnMonitorHitsDetected(
            MatchResult match,
            string rawSnippet,
            string appName,
            string windowKey,
            string source)
        {
            RecordOutcome outcome = _store.RecordMatchResult(match, rawSnippet, appName, windowKey, source);
            if (outcome == null) return;

            if (outcome.newlyUnlocked.Count > 0)
            {
                OnAchievementsUnlocked(outcome.newlyUnlocked);
            }

            _server.BroadcastEvent("swear_logged", outcome);
            if (outcome.newlyUnlocked.Count > 0)
            {
                _server.BroadcastEvent("achievement_unlocked", outcome.newlyUnlocked);
            }
            RefreshTrayTooltipAsync();
        }

        private void OnAchievementsUnlocked(List<AchievementRecord> unlocked)
        {
            if (unlocked == null || unlocked.Count == 0) return;
            TrackerSettings s = _store.GetSettingsSnapshot();
            if (!s.desktopToastEnabled) return;

            for (int i = 0; i < unlocked.Count; i++)
            {
                _toastManager.ShowAchievement(unlocked[i], s.soundEnabled && i == 0);
            }
        }

        private void OnSettingsUpdated(TrackerSettings updated)
        {
            if (updated == null) return;
            try
            {
                _msgWin.ApplyHotkeys(updated);
            }
            catch
            {
            }
            StartupRegistry.SetEnabled(updated.launchAtStartup, Application.ExecutablePath);
            RefreshTrayTooltipAsync();
        }

        private void OnMonitoringChanged(bool enabled)
        {
            RefreshTrayTooltipAsync();
        }

        private void OnHotkeyPressed(int id)
        {
            if (id == HiddenMessageWindow.HotkeyIdToggleMonitor)
            {
                ToggleMonitorAction();
            }
            else if (id == HiddenMessageWindow.HotkeyIdOpenDashboard)
            {
                OpenDashboard();
            }
            else if (id == HiddenMessageWindow.HotkeyIdTestToast)
            {
                TriggerTestToast();
            }
        }

        private void ToggleMonitorAction()
        {
            bool nowEnabled = _store.ToggleMonitoring(null);
            _server.BroadcastEvent("status_changed", new Dictionary<string, object> { { "monitoringEnabled", nowEnabled } });
            RefreshTrayTooltipAsync();
            _toastManager.ShowStatus(
                nowEnabled ? "全局监听已恢复" : "全局监听已暂停",
                nowEnabled ? "继续记录您的情绪火力与成就进度" : "已停止捕获输入，可随时按热键或托盘恢复");
        }

        private void ToggleStartupAction()
        {
            TrackerSettings s = _store.GetSettingsSnapshot();
            bool next = !s.launchAtStartup;
            Dictionary<string, object> patch = new Dictionary<string, object>();
            patch["launchAtStartup"] = next;
            TrackerSettings updated = _store.UpdateSettings(patch);
            StartupRegistry.SetEnabled(updated.launchAtStartup, Application.ExecutablePath);
            RefreshTrayTooltipAsync();
        }

        public void TriggerTestToast()
        {
            TrackerSettings s = _store.GetSettingsSnapshot();
            AchievementRecord demo = new AchievementRecord();
            demo.id = "test_toast";
            demo.name = "情绪稳定（测试弹窗）";
            demo.roast_quote = string.Equals(s.quoteStyle, "gentle", StringComparison.OrdinalIgnoreCase)
                ? "Steam 风格不抢焦点浮窗就绪，愿您今天也能温柔以待每一行代码。"
                : "Steam 风格不抢焦点浮窗就绪！键盘已预热，随时准备为您颁发育儿级勋章。";
            _toastManager.ShowAchievement(demo, s.soundEnabled);
        }

        public void OpenDashboard()
        {
            try
            {
                Process.Start("http://127.0.0.1:" + _port.ToString() + "/");
            }
            catch
            {
            }
        }

        private Dictionary<string, object> BuildStatusPayload()
        {
            TrackerSettings s = _store.GetSettingsSnapshot();
            MonitorStatusSnapshot m = _monitor.GetStatusSnapshot();
            Dictionary<string, object> status = new Dictionary<string, object>(StringComparer.Ordinal);
            status["monitoringEnabled"] = s.monitoringEnabled;
            status["rawRegistered"] = _msgWin.IsRawRegistered;
            status["activeFocusApp"] = m.activeFocusApp;
            status["activeFocusMode"] = m.activeFocusMode;
            status["rawKeyDownCount"] = m.rawKeyDownCount;
            status["uiaReads"] = m.uiaReads;
            status["recentSeenApps"] = m.recentSeenApps;
            status["blockedApps"] = m.blockedApps;
            status["hotkeyStatus"] = _msgWin.GetHotkeyStatusCopy();
            status["dataDir"] = _store.DataDir;
            status["port"] = _port;
            status["sseClients"] = _server.SseClientCount;
            status["uptimeSec"] = (long)(DateTime.UtcNow - _startedUtc).TotalSeconds;
            return status;
        }

        private void RefreshTrayTooltipAsync()
        {
            if (_msgWin.IsDisposed) return;
            if (_msgWin.InvokeRequired)
            {
                try { _msgWin.BeginInvoke(new Action(RefreshTrayMenuState)); } catch { }
            }
            else
            {
                RefreshTrayMenuState();
            }
        }

        private void RefreshTrayMenuState()
        {
            if (_exited) return;
            TrackerSettings s = _store.GetSettingsSnapshot();
            StatsDto st = _store.GetStatsSnapshot();

            string hkSuffix = string.IsNullOrWhiteSpace(s.hotkeyToggleMonitor)
                ? string.Empty
                : (" (" + s.hotkeyToggleMonitor + ")");
            _miToggleMonitor.Text = (s.monitoringEnabled ? "暂停监听" : "恢复监听") + hkSuffix;
            _miStatsInfo.Text = string.Format(
                "今日: {0} 次 · 累计: {1} 次 · 成就: {2}/{3}",
                st.todayHits,
                st.totalHits,
                st.unlockedAchievements,
                st.totalAchievements);
            _miStartup.Checked = s.launchAtStartup;

            string tip = string.Format(
                "脏话成就系统 · {0} (今日 {1} 次)",
                s.monitoringEnabled ? "监听中" : "已暂停",
                st.todayHits);
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            _trayIcon.Text = tip;
        }

        private static Icon CreateTrayIcon(out IntPtr rawHandle)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (SolidBrush bg = new SolidBrush(Color.FromArgb(23, 32, 46)))
                {
                    g.FillEllipse(bg, 1, 1, 30, 30);
                }
                using (Pen ring = new Pen(Color.FromArgb(102, 192, 244), 2.2f))
                {
                    g.DrawEllipse(ring, 2, 2, 28, 28);
                }
                using (SolidBrush gold = new SolidBrush(Color.FromArgb(240, 185, 11)))
                {
                    Point[] trophy = new Point[]
                    {
                        new Point(10, 9),
                        new Point(22, 9),
                        new Point(19, 18),
                        new Point(13, 18)
                    };
                    g.FillPolygon(gold, trophy);
                    g.FillRectangle(gold, 14, 18, 4, 4);
                    g.FillRectangle(gold, 11, 22, 10, 3);
                }

                rawHandle = bmp.GetHicon();
                return Icon.FromHandle(rawHandle);
            }
        }

        public void ExitApplication()
        {
            if (_exited) return;
            _exited = true;

            try { _trayIcon.Visible = false; } catch { }
            try { _monitor.Dispose(); } catch { }
            try { _server.Dispose(); } catch { }
            try { _store.Flush(); } catch { }
            try { _toastManager.Dispose(); } catch { }
            try { _msgWin.Dispose(); } catch { }
            try { _trayIcon.Dispose(); } catch { }
            try { _programmaticIcon.Dispose(); } catch { }
            if (_programmaticHIcon != IntPtr.Zero)
            {
                try { NativeMethods.DestroyIcon(_programmaticHIcon); } catch { }
            }

            ExitThread();
        }
    }
}
