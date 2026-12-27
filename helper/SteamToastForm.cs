using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using SwearTracker.Core;

namespace SwearTracker.Helper
{
    public sealed class SteamToastForm : Form
    {
        private const int ToastWidth = 384;
        private const int ToastHeight = 104;
        private const int FadeInMs = 200;
        private const int FadeOutMs = 300;

        private readonly string _kicker;
        private readonly string _title;
        private readonly string _subtitle;
        private readonly bool _isAchievement;
        private readonly int _holdMs;
        private readonly Timer _animTimer;
        private int _elapsedMs;
        private bool _closing;

        public event EventHandler ToastFinished;

        public SteamToastForm(string kicker, string title, string subtitle, bool isAchievement, int holdMs)
        {
            _kicker = kicker ?? string.Empty;
            _title = title ?? string.Empty;
            _subtitle = subtitle ?? string.Empty;
            _isAchievement = isAchievement;
            _holdMs = holdMs > 500 ? holdMs : 2200;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            Size = new Size(ToastWidth, ToastHeight);
            BackColor = Color.FromArgb(20, 27, 36);
            Opacity = 0.0;

            Click += delegate { BeginDismiss(); };

            _animTimer = new Timer();
            _animTimer.Interval = 25;
            _animTimer.Tick += OnAnimTick;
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

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(NativeMethods.MA_NOACTIVATE);
                return;
            }
            base.WndProc(ref m);
        }

        public void ShowAt(Point location)
        {
            Location = location;
            if (!IsHandleCreated)
            {
                CreateHandle();
            }
            NativeMethods.ShowWindow(Handle, NativeMethods.SW_SHOWNOACTIVATE);
            NativeMethods.SetWindowPos(
                Handle,
                NativeMethods.HWND_TOPMOST,
                location.X,
                location.Y,
                Width,
                Height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOSIZE);
            _animTimer.Start();
        }

        public void BeginDismiss()
        {
            if (_closing) return;
            _closing = true;
            _elapsedMs = FadeInMs + _holdMs;
        }

        private void OnAnimTick(object sender, EventArgs e)
        {
            _elapsedMs += _animTimer.Interval;

            if (_elapsedMs < FadeInMs)
            {
                Opacity = Math.Min(0.97, (_elapsedMs / (double)FadeInMs) * 0.97);
            }
            else if (_elapsedMs < FadeInMs + _holdMs)
            {
                Opacity = 0.97;
            }
            else if (_elapsedMs < FadeInMs + _holdMs + FadeOutMs)
            {
                int outElapsed = _elapsedMs - (FadeInMs + _holdMs);
                double frac = 1.0 - (outElapsed / (double)FadeOutMs);
                Opacity = Math.Max(0.0, frac * 0.97);
            }
            else
            {
                _animTimer.Stop();
                Close();
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _animTimer.Stop();
            _animTimer.Dispose();
            base.OnFormClosed(e);
            EventHandler handler = ToastFinished;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Rectangle rect = new Rectangle(0, 0, Width, Height);
            Color bgTop = _isAchievement ? Color.FromArgb(29, 43, 59) : Color.FromArgb(24, 34, 46);
            Color bgBot = Color.FromArgb(18, 22, 29);
            Color accent = _isAchievement ? Color.FromArgb(240, 185, 11) : Color.FromArgb(102, 192, 244);
            Color border = _isAchievement ? Color.FromArgb(110, 96, 52) : Color.FromArgb(62, 102, 134);

            using (LinearGradientBrush bgBrush = new LinearGradientBrush(rect, bgTop, bgBot, LinearGradientMode.Vertical))
            {
                g.FillRectangle(bgBrush, rect);
            }

            // Left glowing accent bar
            using (SolidBrush accentBrush = new SolidBrush(accent))
            {
                g.FillRectangle(accentBrush, 0, 0, 5, Height);
            }

            // Crisp border
            using (Pen borderPen = new Pen(border, 1f))
            {
                g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
            }

            // Badge square on the left
            Rectangle badgeRect = new Rectangle(16, 18, 66, 66);
            using (LinearGradientBrush badgeBg = new LinearGradientBrush(
                badgeRect,
                Color.FromArgb(38, 54, 74),
                Color.FromArgb(20, 28, 38),
                LinearGradientMode.ForwardDiagonal))
            {
                g.FillRectangle(badgeBg, badgeRect);
            }
            using (Pen badgePen = new Pen(accent, 1.5f))
            {
                g.DrawRectangle(badgePen, badgeRect);
            }

            DrawBadgeVector(g, badgeRect, accent, _isAchievement);

            // Text area
            int textX = 96;
            int textW = Width - textX - 14;

            using (Font kickerFont = new Font("Microsoft YaHei UI", 7.8f, FontStyle.Bold))
            using (SolidBrush kickerBrush = new SolidBrush(accent))
            {
                g.DrawString(_kicker, kickerFont, kickerBrush, new RectangleF(textX, 12, textW, 18));
            }

            using (Font titleFont = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold))
            using (SolidBrush titleBrush = new SolidBrush(Color.FromArgb(245, 248, 252)))
            using (StringFormat sfTitle = new StringFormat())
            {
                sfTitle.Trimming = StringTrimming.EllipsisCharacter;
                sfTitle.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(_title, titleFont, titleBrush, new RectangleF(textX, 31, textW, 22), sfTitle);
            }

            using (Font subFont = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular))
            using (SolidBrush subBrush = new SolidBrush(Color.FromArgb(199, 213, 224)))
            using (StringFormat sfSub = new StringFormat())
            {
                sfSub.Trimming = StringTrimming.EllipsisWord;
                g.DrawString(_subtitle, subFont, subBrush, new RectangleF(textX, 55, textW, 40), sfSub);
            }
        }

        private static void DrawBadgeVector(Graphics g, Rectangle r, Color accent, bool isAchievement)
        {
            int cx = r.X + r.Width / 2;
            int cy = r.Y + r.Height / 2;

            if (isAchievement)
            {
                // Vector trophy cup + star
                using (SolidBrush b = new SolidBrush(accent))
                using (Pen p = new Pen(accent, 2.2f))
                {
                    // Cup bowl
                    Point[] cup = new Point[]
                    {
                        new Point(cx - 14, cy - 15),
                        new Point(cx + 14, cy - 15),
                        new Point(cx + 10, cy + 2),
                        new Point(cx - 10, cy + 2)
                    };
                    g.FillPolygon(b, cup);

                    // Handles
                    g.DrawArc(p, cx - 21, cy - 13, 10, 12, 90, 180);
                    g.DrawArc(p, cx + 11, cy - 13, 10, 12, 270, 180);

                    // Stem & base
                    g.FillRectangle(b, cx - 3, cy + 2, 6, 10);
                    g.FillRectangle(b, cx - 11, cy + 12, 22, 4);
                }
            }
            else
            {
                // Vector status ring + check/pulse dot
                using (Pen p = new Pen(accent, 2.5f))
                using (SolidBrush b = new SolidBrush(accent))
                {
                    g.DrawEllipse(p, cx - 15, cy - 15, 30, 30);
                    g.FillEllipse(b, cx - 6, cy - 6, 12, 12);
                }
            }
        }
    }

    public sealed class ToastManager : IDisposable
    {
        private const int MaxVisible = 3;
        private const int MarginRight = 18;
        private const int MarginBottom = 18;
        private const int GapY = 10;

        private sealed class PendingToast
        {
            public string Kicker;
            public string Title;
            public string Subtitle;
            public bool IsAchievement;
            public int HoldMs;
            public bool PlaySound;
        }

        private readonly Control _uiInvoker;
        private readonly List<SteamToastForm> _active = new List<SteamToastForm>();
        private readonly Queue<PendingToast> _queue = new Queue<PendingToast>();
        private bool _disposed;

        public ToastManager(Control uiInvoker)
        {
            _uiInvoker = uiInvoker;
        }

        public void ShowAchievement(AchievementRecord ach, bool playSound)
        {
            if (ach == null || _disposed) return;
            PendingToast item = new PendingToast();
            item.Kicker = "成就已解锁 · ACHIEVEMENT UNLOCKED";
            item.Title = ach.name ?? "新成就";
            item.Subtitle = string.IsNullOrEmpty(ach.roast_quote) ? (ach.desc ?? string.Empty) : ach.roast_quote;
            item.IsAchievement = true;
            item.HoldMs = 4500;
            item.PlaySound = playSound;
            EnqueueOnUi(item);
        }

        public void ShowStatus(string title, string subtitle)
        {
            if (_disposed) return;
            PendingToast item = new PendingToast();
            item.Kicker = "激情工作 · 状态提示";
            item.Title = title ?? string.Empty;
            item.Subtitle = subtitle ?? string.Empty;
            item.IsAchievement = false;
            item.HoldMs = 2200;
            item.PlaySound = false;
            EnqueueOnUi(item);
        }

        private void EnqueueOnUi(PendingToast item)
        {
            if (_disposed || _uiInvoker == null || _uiInvoker.IsDisposed) return;
            if (_uiInvoker.InvokeRequired)
            {
                try
                {
                    _uiInvoker.BeginInvoke(new Action<PendingToast>(EnqueueOnUi), item);
                }
                catch
                {
                }
                return;
            }

            _queue.Enqueue(item);
            DrainQueue();
        }

        private void DrainQueue()
        {
            while (_active.Count < MaxVisible && _queue.Count > 0 && !_disposed)
            {
                PendingToast next = _queue.Dequeue();
                SteamToastForm form = new SteamToastForm(
                    next.Kicker,
                    next.Title,
                    next.Subtitle,
                    next.IsAchievement,
                    next.HoldMs);
                form.ToastFinished += OnToastFinished;
                _active.Add(form);

                Point pos = ComputeSlotLocation(_active.Count - 1, form.Size);
                form.ShowAt(pos);

                if (next.PlaySound)
                {
                    SoundSynthesizer.PlayUnlockChimeAsync();
                }
            }
        }

        private void OnToastFinished(object sender, EventArgs e)
        {
            SteamToastForm f = sender as SteamToastForm;
            if (f != null)
            {
                _active.Remove(f);
            }
            RepositionActive();
            DrainQueue();
        }

        private void RepositionActive()
        {
            for (int i = 0; i < _active.Count; i++)
            {
                SteamToastForm f = _active[i];
                if (f != null && !f.IsDisposed)
                {
                    Point p = ComputeSlotLocation(i, f.Size);
                    f.Location = p;
                }
            }
        }

        private static Point ComputeSlotLocation(int slotIndex, Size size)
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int x = wa.Right - size.Width - MarginRight;
            int y = wa.Bottom - MarginBottom - (slotIndex + 1) * size.Height - slotIndex * GapY;
            if (y < wa.Top + 12) y = wa.Top + 12;
            return new Point(x, y);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _queue.Clear();
            SteamToastForm[] copy = _active.ToArray();
            _active.Clear();
            for (int i = 0; i < copy.Length; i++)
            {
                try
                {
                    if (!copy[i].IsDisposed)
                    {
                        copy[i].Close();
                    }
                }
                catch
                {
                }
            }
        }
    }
}
