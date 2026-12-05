// Floating window: the same picture the VoCore gets, in a movable, resizable, see-through window on the PC.
// Mouse stands in for touch: drag left / right = previous / next screen, double-click a box = zoom,
// mouse wheel or arrow keys = next / previous. Drag the top bar (where the clock and title are) to move it;
// drag a corner to resize (keeps the screen's shape).

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Common = ShaferWare.Common;

namespace ShaferWare.LabDashboard
{
    /// <summary>[display] (which outputs are on) and [window] (the floating window) in settings.ini.</summary>
    internal sealed class DisplaySettings
    {
        public bool VoCore = true;        // [display] vocore
        public bool Window = false;       // [display] window
        public int Opacity = 100;         // [window] opacity, 30-100 %
        public bool OnTop = true;         // [window] on_top
        public bool ClickThrough = false; // [window] click_through
        public int X = int.MinValue, Y = int.MinValue, Width = 480;   // [window] x, y, width (blank = bottom-right corner)

        public static DisplaySettings Load()
        {
            var d = new DisplaySettings();
            var kv = Common.Ini.ReadSections(IniFile.FilePath);
            d.VoCore = Common.Ini.Bool(kv, "display.vocore", d.VoCore);
            d.Window = Common.Ini.Bool(kv, "display.window", d.Window);
            d.Opacity = (int)Math.Max(30, Math.Min(100, Common.Ini.Num(kv, "window.opacity", d.Opacity)));
            d.OnTop = Common.Ini.Bool(kv, "window.on_top", d.OnTop);
            d.ClickThrough = Common.Ini.Bool(kv, "window.click_through", d.ClickThrough);
            string x = Common.Ini.Str(kv, "window.x", ""), y = Common.Ini.Str(kv, "window.y", "");
            if (x.Length > 0 && y.Length > 0) { d.X = (int)Common.Ini.Num(kv, "window.x", 0); d.Y = (int)Common.Ini.Num(kv, "window.y", 0); }
            d.Width = (int)Math.Max(160, Math.Min(3840, Common.Ini.Num(kv, "window.width", d.Width)));
            return d;
        }

        public static void Save(string section, string key, string value)
        {
            try { IniFile.Set(section, key, value); } catch (Exception ex) { Log.Write("could not save " + section + "." + key + ": " + ex.Message); }
        }

        public static string YesNo(bool b) { return b ? "yes" : "no"; }
    }

    internal sealed class FloatWindow : Form
    {
        private const int WM_NCHITTEST = 0x84, WM_SIZING = 0x214, WM_NCLBUTTONDOWN = 0xA1, HTCAPTION = 2;
        private const int HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
        private const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, GWL_EXSTYLE = -20, LWA_ALPHA = 2;

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint key, byte alpha, uint flags);

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

        private readonly object _lock = new object();
        private Bitmap _img;
        private volatile bool _paintPending;
        private int _fw = 800, _fh = 480;           // frame size = the shape the window keeps
        private readonly Action<Gesture> _gesture;
        private readonly Action _boundsChanged, _userClosed;
        private bool _clickThrough, _mouseDown;
        private Point _downAt;

        public FloatWindow(Action<Gesture> gesture, Action boundsChanged, Action userClosed)
        {
            _gesture = gesture; _boundsChanged = boundsChanged; _userClosed = userClosed;
            Text = Program.AppName;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            MaximizeBox = false; MinimizeBox = false;
            BackColor = Color.Black;
            DoubleBuffered = true;
            AllowTransparency = true;     // always a layered window, so opacity and click-through can change at any time
            KeyPreview = true;
            MinimumSize = new Size(160, 96);
            Size = new Size(480, 288);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW;              // not in Alt+Tab
                if (_clickThrough) cp.ExStyle |= WS_EX_TRANSPARENT | WS_EX_LAYERED;
                return cp;
            }
        }

        // ---------------------------------------------------------------- settings

        public void ApplySettings(DisplaySettings d)
        {
            TopMost = d.OnTop;
            _clickThrough = d.ClickThrough;
            SetOpacityPct(d.Opacity);
            int w = d.Width, h = w * _fh / _fw;
            var r = new Rectangle(d.X, d.Y, w, h);
            if (d.X == int.MinValue || !Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(r)))
            {
                var wa = Screen.PrimaryScreen.WorkingArea;
                r = new Rectangle(wa.Right - w - 16, wa.Bottom - h - 16, w, h);
            }
            Bounds = r;
        }

        public void SetOpacityPct(int pct)
        {
            Opacity = pct / 100.0;
            SetClickThrough(_clickThrough);   // WinForms drops the layered style at 100%; click-through needs it
        }

        /// <summary>Clicks pass through only on a layered window, so click-through always keeps it layered.</summary>
        public void SetClickThrough(bool on)
        {
            _clickThrough = on;
            if (!IsHandleCreated) return;
            long ex = GetWindowLongPtr(Handle, GWL_EXSTYLE).ToInt64();
            if (on)
            {
                bool wasLayered = (ex & WS_EX_LAYERED) != 0;
                SetWindowLongPtr(Handle, GWL_EXSTYLE, new IntPtr(ex | WS_EX_TRANSPARENT | WS_EX_LAYERED));
                if (!wasLayered) SetLayeredWindowAttributes(Handle, 0, (byte)Math.Round(Opacity * 255), LWA_ALPHA);
            }
            else SetWindowLongPtr(Handle, GWL_EXSTYLE, new IntPtr(ex & ~WS_EX_TRANSPARENT));
        }

        // ---------------------------------------------------------------- frames (called from the worker thread)

        public void Push(Bitmap frame)
        {
            Bitmap copy;
            try { copy = new Bitmap(frame); } catch { return; }
            Bitmap old;
            lock (_lock) { old = _img; _img = copy; }
            if (old != null) old.Dispose();
            if (_paintPending || !IsHandleCreated) return;
            _paintPending = true;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    _paintPending = false;
                    int w, h;
                    lock (_lock) { w = _img != null ? _img.Width : _fw; h = _img != null ? _img.Height : _fh; }
                    if (w != _fw || h != _fh) { _fw = w; _fh = h; Height = Width * _fh / _fw; }
                    Invalidate();
                }));
            }
            catch { _paintPending = false; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            lock (_lock)
            {
                if (_img == null)
                {
                    g.Clear(Color.Black);
                    using (var f = new Font("Segoe UI", 10f))
                        TextRenderer.DrawText(g, "Starting...", f, ClientRectangle, Color.Gray, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    return;
                }
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(_img, ClientRectangle);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        // ---------------------------------------------------------------- move / resize

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                base.WndProc(ref m);
                if (_clickThrough) return;
                long lp = m.LParam.ToInt64();
                var p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                int grip = Math.Max(10, ClientSize.Width / 40), W = ClientSize.Width, H = ClientSize.Height;
                if (p.X >= W - grip && p.Y >= H - grip) m.Result = (IntPtr)HTBOTTOMRIGHT;
                else if (p.X < grip && p.Y >= H - grip) m.Result = (IntPtr)HTBOTTOMLEFT;
                else if (p.X < grip && p.Y < grip) m.Result = (IntPtr)HTTOPLEFT;
                else if (p.X >= W - grip && p.Y < grip) m.Result = (IntPtr)HTTOPRIGHT;
                return;
            }
            if (m.Msg == WM_SIZING)
            {
                // keep the screen's shape: width leads, height follows
                var r = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
                int edge = m.WParam.ToInt32();
                int w = Math.Max(MinimumSize.Width, r.Right - r.Left);
                int h = w * _fh / _fw;
                if (edge == 1 || edge == 4 || edge == 7) r.Left = r.Right - w; else r.Right = r.Left + w;
                if (edge == 3 || edge == 4 || edge == 5) r.Top = r.Bottom - h; else r.Bottom = r.Top + h;
                Marshal.StructureToPtr(r, m.LParam, false);
                m.Result = (IntPtr)1;
                return;
            }
            base.WndProc(ref m);
        }

        /// <summary>The page header (clock + title) is the window's title bar.</summary>
        private int HeaderPx { get { return Math.Max(14, ClientSize.Height * 44 / 480); } }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            _boundsChanged();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; _userClosed(); return; }   // Alt+F4 = hide
            base.OnFormClosing(e);
        }

        // ---------------------------------------------------------------- mouse = touch

        private PointF ToFrame(Point p)
        {
            return new PointF(p.X * (float)_fw / Math.Max(1, ClientSize.Width), p.Y * (float)_fh / Math.Max(1, ClientSize.Height));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (e.Y < HeaderPx && e.Clicks == 1)
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);   // drag the window
                return;
            }
            _mouseDown = true; _downAt = e.Location;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_mouseDown || e.Button != MouseButtons.Left) return;
            _mouseDown = false;
            var a = ToFrame(_downAt); var b = ToFrame(e.Location);
            float dx = b.X - a.X, dy = b.Y - a.Y;
            if (Math.Abs(dx) >= 90 && Math.Abs(dx) > 1.4f * Math.Abs(dy))
                _gesture(new Gesture { Kind = dx < 0 ? GestureKind.SwipeLeft : GestureKind.SwipeRight, X = a.X, Y = a.Y });
            else if (Math.Abs(dx) < 12 && Math.Abs(dy) < 12)
                _gesture(new Gesture { Kind = GestureKind.Tap, X = b.X, Y = b.Y, Mouse = true });   // a plain click (an ad uses it)
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left || e.Y < HeaderPx) return;
            var p = ToFrame(e.Location);
            _gesture(new Gesture { Kind = GestureKind.DoubleTap, X = p.X, Y = p.Y });
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e.Delta == 0) return;
            _gesture(new Gesture { Kind = e.Delta < 0 ? GestureKind.SwipeLeft : GestureKind.SwipeRight });
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Right) _gesture(new Gesture { Kind = GestureKind.SwipeLeft });
            else if (e.KeyCode == Keys.Left) _gesture(new Gesture { Kind = GestureKind.SwipeRight });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) lock (_lock) { if (_img != null) { _img.Dispose(); _img = null; } }
            base.Dispose(disposing);
        }
    }
}
