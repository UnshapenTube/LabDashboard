using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ShaferWare.LabDashboard
{
    /// <summary>The colors of one look (light or dark) for the Settings, About, Find and Sign in windows.</summary>
    internal sealed class Palette
    {
        public bool Light;
        public Color Bg, ListBg, Text, Dim, Accent, Good, Bad;            // window, side list, text, quiet text, links, ok, problem
        public Color Sel, SelText, Line;                                  // selected row in the side list, divider line
        public Color Btn, BtnText, BtnBorder, BtnHot;                     // ordinary button
        public Color Primary, PrimaryText, PrimaryHot;                    // the window's main button
        public Color BtnOff, BtnOffText, BtnOffBorder;                    // a button that can't be clicked
    }

    /// <summary>
    /// Light and dark looks, the ShaferWare icons and the wordmark. Window colors and the wordmark follow the Windows
    /// "app" theme; the tray, title-bar and taskbar-button icons follow the "system" theme (the taskbar's). Both
    /// switch live. The stats screens don't use this.
    /// </summary>
    internal static class Theme
    {
        public static readonly Color Navy = Color.FromArgb(0x0B, 0x19, 0x2C), Sky = Color.FromArgb(0x38, 0xBD, 0xF8), Orange = Color.FromArgb(0xF5, 0x9E, 0x0B);

        public static readonly Palette DarkLook = new Palette
        {
            Light = false,
            Bg = Color.FromArgb(30, 33, 38), ListBg = Color.FromArgb(22, 25, 30), Text = Color.FromArgb(230, 232, 235), Dim = Color.FromArgb(140, 148, 160),
            Accent = Sky, Good = Color.FromArgb(52, 199, 89), Bad = Color.FromArgb(255, 99, 90),
            Sel = Color.FromArgb(18, 58, 92), SelText = Color.White, Line = Color.FromArgb(60, 66, 76),
            Btn = Color.FromArgb(48, 54, 64), BtnText = Color.FromArgb(230, 232, 235), BtnBorder = Color.FromArgb(84, 92, 104), BtnHot = Color.FromArgb(58, 66, 78),
            Primary = Sky, PrimaryText = Navy, PrimaryHot = Color.FromArgb(0x7D, 0xD3, 0xFC),
            BtnOff = Color.FromArgb(38, 42, 48), BtnOffText = Color.FromArgb(112, 118, 128), BtnOffBorder = Color.FromArgb(56, 62, 70)
        };

        public static readonly Palette LightLook = new Palette
        {
            Light = true,
            Bg = Color.FromArgb(246, 248, 251), ListBg = Color.FromArgb(232, 237, 243), Text = Navy, Dim = Color.FromArgb(84, 96, 112),
            Accent = Color.FromArgb(0x02, 0x84, 0xC7), Good = Color.FromArgb(21, 128, 61), Bad = Color.FromArgb(198, 40, 40),   // the wordmark's darker blue, for contrast on white
            Sel = Navy, SelText = Color.White, Line = Color.FromArgb(196, 205, 216),
            Btn = Color.White, BtnText = Navy, BtnBorder = Color.FromArgb(176, 187, 200), BtnHot = Color.FromArgb(224, 242, 254),
            Primary = Navy, PrimaryText = Color.White, PrimaryHot = Color.FromArgb(24, 48, 82),
            BtnOff = Color.FromArgb(236, 240, 244), BtnOffText = Color.FromArgb(150, 160, 172), BtnOffBorder = Color.FromArgb(212, 219, 227)
        };

        public static bool AppLight { get; private set; }
        public static bool SystemLight { get; private set; }
        /// <summary>The look the windows use right now.</summary>
        public static Palette P { get { return AppLight ? LightLook : DarkLook; } }

        /// <summary>Raised on the UI thread when Windows switches light/dark (old window look, new window look).</summary>
        public static event Action<Palette, Palette> Changed;

#if DEBUG
        private static bool? _forceApp, _forceSystem;   // test hook: stand in for the Windows setting
#endif
        private static Control _ui;
        private static readonly Dictionary<string, Icon> _icons = new Dictionary<string, Icon>();
        private static readonly Dictionary<string, Image> _marks = new Dictionary<string, Image>();

        static Theme() { Read(); }

        private static bool ReadFlag(string name)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue(name);
                    return !(v is int) || (int)v != 0;   // missing (older Windows) = light
                }
            }
            catch { return true; }
        }

        private static void Read()
        {
#if DEBUG
            AppLight = _forceApp ?? ReadFlag("AppsUseLightTheme");
            SystemLight = _forceSystem ?? ReadFlag("SystemUsesLightTheme");
#else
            AppLight = ReadFlag("AppsUseLightTheme");
            SystemLight = ReadFlag("SystemUsesLightTheme");
#endif
        }

        private static string Describe() { return "theme: windows " + (AppLight ? "light" : "dark") + ", taskbar " + (SystemLight ? "light" : "dark"); }

        /// <summary>Call once on the UI thread: starts watching the Windows light/dark setting.</summary>
        public static void Start()
        {
            if (_ui != null) return;
            _ui = new Control();
            var h = _ui.Handle;   // so BeginInvoke works
            Log.Write(Describe());
            SystemEvents.UserPreferenceChanged += (s, e) => { try { if (_ui != null && _ui.IsHandleCreated) _ui.BeginInvoke((Action)Refresh); } catch { } };
        }

        /// <summary>Reads the Windows setting again and tells every window if it changed.</summary>
        public static void Refresh()
        {
            bool app = AppLight, sys = SystemLight;
            var old = P;
            Read();
            if (app == AppLight && sys == SystemLight) return;
            Log.Write(Describe());
            var c = Changed;
            if (c != null) c(old, P);
        }

        /// <summary>Test hook (the helper uses it): act as if Windows were set this way. null = follow Windows again.</summary>
#if DEBUG
        internal static void Force(bool? appLight, bool? systemLight) { _forceApp = appLight; _forceSystem = systemLight; Refresh(); }
#endif

        // ------------------------------------------------------------------ icons and wordmark (built into the exe)

        private static Stream Res(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream("brand." + name); }

        private static Icon LoadIcon(bool light, Size size)
        {
            string key = (light ? "L" : "D") + size.Width;
            Icon ic;
            if (_icons.TryGetValue(key, out ic)) return ic;
            try
            {
                using (var s = Res(light ? "mark.ico" : "mark-dark.ico"))
                    ic = size.IsEmpty ? new Icon(s) : new Icon(s, size);
            }
            catch { ic = SystemIcons.Application; }
            _icons[key] = ic;
            return ic;
        }

        /// <summary>
        /// Title-bar and taskbar-button icon (Windows gives a window one icon for both places): the S alone only when
        /// BOTH the app theme and the system theme are dark, so it never sits on a light title bar or a light taskbar.
        /// In every other case, the S on its navy square.
        /// </summary>
        public static Icon WindowIcon { get { return LoadIcon(AppLight || SystemLight, Size.Empty); } }

        /// <summary>Tray icon: the same pair, chosen by the taskbar's theme (system theme).</summary>
        public static Icon TrayIcon { get { return LoadIcon(SystemLight, SystemInformation.SmallIconSize); } }

        /// <summary>The ShaferWare wordmark for the current window look, scaled to this width.</summary>
        public static Image Wordmark(int width)
        {
            string key = (AppLight ? "L" : "D") + width;
            Image img;
            if (_marks.TryGetValue(key, out img)) return img;
            try
            {
                using (var s = Res(AppLight ? "wordmark-light.png" : "wordmark-dark.png"))
                using (var src = Image.FromStream(s))
                {
                    int h = Math.Max(1, (int)Math.Round(width * (double)src.Height / src.Width));
                    var bmp = new Bitmap(width, h);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(src, new Rectangle(0, 0, width, h));
                    }
                    img = bmp;
                }
            }
            catch { img = new Bitmap(1, 1); }
            _marks[key] = img;
            return img;
        }

        // ------------------------------------------------------------------ windows

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        /// <summary>Dark title bar when the window's look is dark (app theme).</summary>
        private static void TitleBar(Form f)
        {
            if (!f.IsHandleCreated) return;
            try
            {
                int on = AppLight ? 0 : 1;
                if (DwmSetWindowAttribute(f.Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref on, 4);   // 19 on older Windows 10
                SetWindowPos(f.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);              // redraw the frame
            }
            catch { }
        }

        /// <summary>
        /// Gives a window the right icon and title bar, and keeps them right when Windows switches light/dark.
        /// With recolor, its colors switch too. after runs once the switch is done (to swap a wordmark, say).
        /// </summary>
        public static void Track(Form f, bool recolor, Action after = null)
        {
            f.Icon = WindowIcon;
            f.HandleCreated += (s, e) => TitleBar(f);
            TitleBar(f);
            Action<Palette, Palette> onChange = (from, to) =>
            {
                if (f.IsDisposed) return;
                f.Icon = WindowIcon;
                TitleBar(f);
                if (recolor && from != to) Recolor(f, from, to);
                if (after != null) after();
                f.Invalidate(true);
            };
            Changed += onChange;
            f.Disposed += (s, e) => Changed -= onChange;
        }

        /// <summary>A plain list whose selected row uses the brand color instead of the Windows highlight.</summary>
        public static void BrandList(ListBox list)
        {
            list.DrawMode = DrawMode.OwnerDrawFixed;
            list.ItemHeight = Math.Max(list.ItemHeight, list.Font.Height + 2);
            list.DrawItem += (s, e) =>
            {
                if (e.Index < 0) return;
                bool sel = (e.State & DrawItemState.Selected) != 0;
                using (var bg = new SolidBrush(sel ? P.Sel : list.BackColor)) e.Graphics.FillRectangle(bg, e.Bounds);
                TextRenderer.DrawText(e.Graphics, list.GetItemText(list.Items[e.Index]), list.Font, new Rectangle(e.Bounds.Left + 2, e.Bounds.Top, e.Bounds.Width - 4, e.Bounds.Height),
                    sel ? P.SelText : list.ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
        }

        private static Color Swap(Color c, Palette from, Palette to)
        {
            int v = c.ToArgb();
            if (v == from.Bg.ToArgb()) return to.Bg;
            if (v == from.ListBg.ToArgb()) return to.ListBg;
            if (v == from.Text.ToArgb()) return to.Text;
            if (v == from.Dim.ToArgb()) return to.Dim;
            if (v == from.Accent.ToArgb()) return to.Accent;
            if (v == from.Good.ToArgb()) return to.Good;
            if (v == from.Bad.ToArgb()) return to.Bad;
            return c;   // not one of ours (a text box, a preview picture): leave it
        }

        /// <summary>Moves every control that uses one of the old look's colors to the same color of the new look.</summary>
        public static void Recolor(Control root, Palette from, Palette to)
        {
            Color b = Swap(root.BackColor, from, to), fc = Swap(root.ForeColor, from, to);
            if (b != root.BackColor) root.BackColor = b;
            if (fc != root.ForeColor) root.ForeColor = fc;
            var link = root as LinkLabel;
            if (link != null)
            {
                link.LinkColor = Swap(link.LinkColor, from, to);
                link.ActiveLinkColor = Swap(link.ActiveLinkColor, from, to);
                link.VisitedLinkColor = Swap(link.VisitedLinkColor, from, to);
            }
            foreach (Control c in root.Controls) Recolor(c, from, to);
        }
    }

    /// <summary>
    /// Draws the tray menu (also the floating window's right-click menu) in the brand's light or dark look. It follows
    /// the Windows "system" theme (the taskbar's), like the tray icon, and reads the look each time it draws, so a
    /// switch shows the next time the menu is painted. Highlight: navy (light) / deep blue (dark) with a small
    /// orange bar; ticks and arrows in the accent blue.
    /// </summary>
    internal sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        public MenuRenderer() { RoundedEdges = false; }

        private static Palette P { get { return Theme.SystemLight ? Theme.LightLook : Theme.DarkLook; } }
        private static Color Back { get { return P.Light ? Color.White : P.ListBg; } }

        /// <summary>Sets the menu's own colors for the look now (the parts the renderer doesn't paint).</summary>
        public static void Apply(ToolStrip menu) { menu.BackColor = Back; menu.ForeColor = P.Text; menu.Invalidate(); }

        private static bool Hot(ToolStripItem it) { var mi = it as ToolStripMenuItem; return it.Enabled && (it.Selected || (mi != null && mi.DropDown.Visible)); }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { using (var b = new SolidBrush(Back)) e.Graphics.FillRectangle(b, e.AffectedBounds); }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (var p = new Pen(P.Line)) e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var r = new Rectangle(2, 0, e.Item.Width - 4, e.Item.Height);
            using (var b = new SolidBrush(Hot(e.Item) ? P.Sel : Back)) e.Graphics.FillRectangle(b, r);
            if (Hot(e.Item)) using (var o = new SolidBrush(Theme.Orange)) e.Graphics.FillRectangle(o, r.Left, r.Top, 3, r.Height);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            bool side = e.Text != e.Item.Text;   // the text on the right: "(not set up)", "Pro", "All screens are showing"
            Color c = !e.Item.Enabled ? P.BtnOffText : Hot(e.Item) ? P.SelText : side ? P.Dim : P.Text;
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, c, e.TextFormat);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var p = new Pen(P.Line)) e.Graphics.DrawLine(p, 8, y, e.Item.Width - 8, y);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = !e.Item.Enabled ? P.BtnOffText : Hot(e.Item) ? P.SelText : P.Accent;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            var g = e.Graphics; var old = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
            Color c = !e.Item.Enabled ? P.BtnOffText : Hot(e.Item) ? P.SelText : P.Accent;
            float cx = r.Left + r.Width / 2f, cy = r.Top + r.Height / 2f;
            using (var p = new Pen(c, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(p, new[] { new PointF(cx - 4.5f, cy), new PointF(cx - 1.5f, cy + 3.2f), new PointF(cx + 4.5f, cy - 3.5f) });
            g.SmoothingMode = old;
        }
    }

    /// <summary>A button drawn in the current look. Primary = the window's main button (brand color).</summary>
    internal sealed class ThemedButton : Button
    {
        public bool Primary;
        private bool _hot, _down;

        public ThemedButton() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }

        protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.P;
            var g = e.Graphics;
            Color back, text, border;
            if (!Enabled) { back = p.BtnOff; text = p.BtnOffText; border = p.BtnOffBorder; }
            else if (Primary) { back = _hot || _down ? p.PrimaryHot : p.Primary; text = p.PrimaryText; border = back; }
            else { back = _hot || _down ? p.BtnHot : p.Btn; text = p.BtnText; border = _hot ? Theme.Sky : p.BtnBorder; }

            g.Clear(Parent != null ? Parent.BackColor : p.Bg);
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = new GraphicsPath())
            {
                int d = 8;
                path.AddArc(r.X, r.Y, d, d, 180, 90); path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); path.AddArc(r.X, r.Bottom - d, d, d, 90, 90); path.CloseFigure();
                using (var bb = new SolidBrush(back)) g.FillPath(bb, path);
                using (var pen = new Pen(Focused && Enabled && ShowFocusCues ? Theme.Orange : border)) g.DrawPath(pen, path);
            }
            g.SmoothingMode = SmoothingMode.Default;
            TextRenderer.DrawText(g, Text, Font, new Rectangle(0, _down ? 1 : 0, Width, Height), text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }
}
