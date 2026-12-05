// LabDashboard - takes turns showing its screens on the VoCore USB screen and in a floating window, with touch:
// swipe for the next / previous screen, double-tap a box to zoom it full screen, double-tap to go back.
//
// PC stats is the free screen (ShaferWare SysDash's code, compiled in from src\Core\SysDash). The Pro screens
// (DNS, Server, Network, Website, Safe Chain) come from the Pro part, through the seam in Edition.cs.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Sys = ShaferWare.SysDash;
using Common = ShaferWare.Common;

namespace ShaferWare.LabDashboard
{
    internal static class Program
    {
        public const string AppName = "LabDashboard";
        /// <summary>Set in AssemblyInfo.cs (AssemblyInformationalVersion) and read from there.</summary>
        public static readonly string Version = ReadVersion();

        private static string ReadVersion()
        {
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            var info = (System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(asm, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
            return info != null && !string.IsNullOrEmpty(info.InformationalVersion) ? info.InformationalVersion : asm.GetName().Version.ToString(3);
        }
        public static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory;

        [STAThread]
        private static int Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Fatal(e.ExceptionObject as Exception);
            Application.ThreadException += (s, e) => Fatal(e.Exception);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            try { return Run(args); }
            catch (Exception ex) { Fatal(ex); return 1; }
        }

        private static void Fatal(Exception ex)
        {
            string msg = ex == null ? "unknown error" : ex.ToString();
            Log.Write("FATAL: " + msg);
            try { MessageBox.Show(msg, AppName + " - error", MessageBoxButtons.OK, MessageBoxIcon.Error); } catch { }
        }

        private static int Run(string[] args)
        {
            var argList = args.Select(a => a.ToLowerInvariant()).ToList();
            Log.Write("launch " + Version + " args: " + string.Join(" ", args));

            if (argList.Contains("--preview")) { Preview(); return 0; }

            if (Edition.Pro != null && Edition.Pro.RunCommand(argList)) return 0;   // the Pro screens' connection tests

            bool created;
            using (var mutex = new Mutex(true, "LabDashboard_SingleInstance", out created))
            {
                if (!created) { Log.Write("already running, exiting"); return 0; }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                CloseOtherScreenApps();
                Log.Write("license: " + Edition.StateText);   // official build: the first run on this PC starts the 15-day Pro trial here
                // a new install sees the welcome wizard once, before anything else starts (so nothing asks the network)
                if (FirstRun.Prepare()) { Theme.Start(); FirstRun.RunWizard(); }
                Application.Run(new TrayContext());
                return 0;
            }
        }

        /// <summary>Sample data -> preview-*.png (no screen or servers needed).</summary>
        private static void Preview()
        {
            var rc = LabDashboardSettings.Load();
            var sysCfg = rc.ApplyTo(Sys.Settings.Load());
            Sys.Live.Active = Sys.LayoutFile.LoadActiveOrDefault(sysCfg);
            var now = new DateTime(2026, 10, 10, 21, 48, 0);
            var pc = new PcPage { Cfg = sysCfg, Set = Sys.SensorSet.Sample() };
            int W = rc.Width, H = rc.Height;
            Action<Bitmap, string> save = (b, n) => { using (b) b.Save(Path.Combine(Dir, n), ImageFormat.Png); };
            using (var a = pc.Render(W, H, now))
            {
                Overlay.Title(a, rc.Titles["pc"], pc.Accent, rc);
                using (var p = (Bitmap)a.Clone()) { Overlay.Progress(p, 0.35, pc.Accent, rc); p.Save(Path.Combine(Dir, "preview-pc.png"), ImageFormat.Png); }
                if (Edition.Pro != null) Edition.Pro.Preview(rc, a, now);   // the Pro screens' pictures
            }
            save(pc.RenderZoom(pc.Regions()[0], W, H, now), "preview-zoom-pc-cpu.png");
            save(Calibration.Render(W, H, 1, 14), "preview-calibration.png");
        }

        /// <summary>SysDash / DNS Monitor hold the VoCore's USB interface. Offer to close them.</summary>
        private static void CloseOtherScreenApps()
        {
            var running = new List<Process>();
            foreach (var name in new[] { "ShaferWareSysDash", "ShaferWareDnsMonitor", "ShaferWareRotator" })
                try { running.AddRange(Process.GetProcessesByName(name)); } catch { }
            if (running.Count == 0) return;

            var list = running.Select(p => p.ProcessName == "ShaferWareSysDash" ? "SysDash" : p.ProcessName == "ShaferWareRotator" ? "ShaferWare Rotator" : "DNS Monitor").Distinct().ToList();
            // "A", "A and B", "A, B and C"
            string names = list.Count == 1 ? list[0] : string.Join(", ", list.Take(list.Count - 1)) + " and " + list[list.Count - 1];
            string verbs = list.Count == 1 ? " is running and is using" : " are running and are using";
            var answer = MessageBox.Show(
                names + verbs + " the VoCore screen.\n\nOnly one app can drive the screen. Close " + names + " now?",
                AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) { Log.Write(names + " left running - screen will retry every 5 s"); return; }
            foreach (var p in running)
            {
                try { p.Kill(); p.WaitForExit(3000); Log.Write("closed " + p.ProcessName); }
                catch (Exception ex) { Log.Write("could not close " + p.ProcessName + ": " + ex.Message); }
            }
            Thread.Sleep(500);
        }

        public static void OpenInNotepad(string path) { try { Process.Start("notepad.exe", "\"" + path + "\""); } catch { } }
#if DEBUG
        internal static Action<string> OpenUrlForTests { get; set; }   // set only by the test helper, so a test opens no browser
#endif
        public static void OpenUrl(string url)
        {
#if DEBUG
            if (OpenUrlForTests != null) { OpenUrlForTests(url); return; }
#endif
            try { if (!string.IsNullOrEmpty(url)) Process.Start(url); } catch { }
        }
    }

    internal static class Log
    {
        private static readonly object Lock = new object();
        public static string FilePath { get { return Path.Combine(Program.Dir, "labdashboard.log"); } }
        public static void Write(string msg)
        {
            try
            {
                lock (Lock)
                {
                    var fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 512 * 1024)
                    {
                        var old = FilePath + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(FilePath, old);
                    }
                    File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
                }
            }
            catch { }
        }
    }

    /// <summary>Changes one key in one [section] of settings.ini, keeping comments and everything else.</summary>
    internal static class IniFile
    {
        public static string FilePath { get { return Path.Combine(Program.Dir, "settings.ini"); } }

        public static void Set(string section, string key, string value)
        {
            var lines = File.Exists(FilePath) ? File.ReadAllLines(FilePath).ToList() : new List<string>();
            string cur = "";
            int sectionEnd = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                var t = lines[i].Trim();
                if (t.StartsWith("[") && t.EndsWith("]"))
                {
                    if (cur.Equals(section, StringComparison.OrdinalIgnoreCase)) break;
                    cur = t.Substring(1, t.Length - 2).Trim();
                    if (cur.Equals(section, StringComparison.OrdinalIgnoreCase)) sectionEnd = i + 1;
                    continue;
                }
                if (!cur.Equals(section, StringComparison.OrdinalIgnoreCase)) continue;
                if (t.Length > 0) sectionEnd = i + 1;
                int eq = t.IndexOf('=');
                if (eq > 0 && !t.StartsWith(";") && string.Equals(t.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = key + " = " + value;
                    File.WriteAllLines(FilePath, lines);
                    return;
                }
            }
            if (sectionEnd < 0) { lines.Add(""); lines.Add("[" + section + "]"); lines.Add(key + " = " + value); }
            else lines.Insert(sectionEnd, key + " = " + value);
            File.WriteAllLines(FilePath, lines);
        }
    }

    /// <summary>[labdashboard] section of settings.ini: which pages, timing, and the screen itself.</summary>
    internal sealed class LabDashboardSettings
    {
        public List<string> Pages = new List<string> { "pc", "dns", "netdata", "unifi", "web", "safechain" };
        public Dictionary<string, double> Seconds = new Dictionary<string, double> { { "pc", 20 }, { "dns", 10 }, { "netdata", 15 }, { "unifi", 15 }, { "web", 15 }, { "safechain", 15 } };
        public Dictionary<string, string> Hold = new Dictionary<string, string> { { "pc", "off" }, { "dns", "critical" }, { "netdata", "critical" }, { "unifi", "critical" }, { "web", "warning" }, { "safechain", "critical" } };
        public string StartWith = "pc";
        public string Transition = "slide";        // slide | fade | none
        public int TransitionFrames = 8;
        public bool ShowProgress = true;
        public bool ShowTitle = true;
        public Dictionary<string, string> Titles = new Dictionary<string, string> { { "pc", "PC STATS" }, { "dns", "DNS STATS" }, { "netdata", "SERVER STATS" }, { "unifi", "NETWORK" }, { "web", "WEBSITE" }, { "safechain", "SAFE CHAIN" } };
        public int Brightness = 255;
        public bool Mirror = true, Rotate180 = false;
        public int Width = 800, Height = 480;
        public double Refresh = 1.0;

        public static LabDashboardSettings Load()
        {
            var r = new LabDashboardSettings();
            var kv = Common.Ini.ReadSections(IniFile.FilePath);
            Func<string, string> K = k => "labdashboard." + k;
            var list = Common.Ini.Str(kv, K("pages"), "").Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries)
                          .Select(p => p.Trim().ToLowerInvariant()).Where(p => r.Seconds.ContainsKey(p)).Distinct().ToList();
            if (list.Count > 0) r.Pages = list;
            foreach (var p in r.Seconds.Keys.ToList())
                r.Seconds[p] = Math.Max(0, Common.Ini.Num(kv, K(p + "_seconds"), r.Seconds[p]));
            foreach (var p in r.Hold.Keys.ToList())
                r.Hold[p] = Common.Ini.Str(kv, K(p + "_alert_hold"), r.Hold[p]).ToLowerInvariant();
            r.StartWith = Common.Ini.Str(kv, K("start_with"), r.StartWith).ToLowerInvariant();
            if (r.StartWith == "d") r.StartWith = "dns";
            r.Transition = Common.Ini.Str(kv, K("transition"), r.Transition).ToLowerInvariant();
            r.TransitionFrames = (int)Math.Max(2, Math.Min(30, Common.Ini.Num(kv, K("transition_frames"), r.TransitionFrames)));
            r.ShowProgress = Common.Ini.Bool(kv, K("show_progress"), r.ShowProgress);
            r.ShowTitle = Common.Ini.Bool(kv, K("show_title"), r.ShowTitle);
            foreach (var p in r.Titles.Keys.ToList())
                r.Titles[p] = Common.Ini.Str(kv, K(p + "_title"), r.Titles[p]);
            r.Brightness = (int)Math.Max(0, Math.Min(255, Common.Ini.Num(kv, K("brightness"), r.Brightness)));
            r.Mirror = Common.Ini.Bool(kv, K("mirror"), r.Mirror);
            r.Rotate180 = Common.Ini.Bool(kv, K("rotate_180"), r.Rotate180);
            r.Width = (int)Common.Ini.Num(kv, K("screen_width"), r.Width);
            r.Height = (int)Common.Ini.Num(kv, K("screen_height"), r.Height);
            r.Refresh = Math.Max(0.5, Common.Ini.Num(kv, K("refresh_seconds"), r.Refresh));
            return r;
        }

        /// <summary>Does this page's alert level keep it on screen?</summary>
        public bool Holds(Page p)
        {
            string h; if (!Hold.TryGetValue(p.Key, out h)) return false;
            var a = p.Alert;
            if (!a.HasValue || h == "off" || h == "no") return false;
            return h == "warning" || a.Value == Common.AlertLevel.Critical;
        }

        public Sys.Settings ApplyTo(Sys.Settings c)
        {
            c.Width = Width; c.Height = Height; c.Brightness = Brightness; c.Mirror = Mirror; c.Rotate180 = Rotate180;
            return c;
        }
    }

    /// <summary>Thin "time until next screen" line along the bottom edge.</summary>
    internal static class Overlay
    {
        /// <summary>Screen name centred in the header bar. Finds where the page's own header items
        /// (clock on the left, status pill / name on the right) end, and fits the title in the gap.</summary>
        public static void Title(Bitmap bmp, string text, Color color, LabDashboardSettings rc)
        {
            if (!rc.ShowTitle || string.IsNullOrEmpty(text)) return;
            float sc = Math.Min(bmp.Width / 800f, bmp.Height / 480f);
            float ox = (bmp.Width - 800 * sc) / 2f, oy = (bmp.Height - 480 * sc) / 2f;
            int y0 = (int)(oy + 6 * sc), y1 = (int)(oy + 36 * sc), mid = bmp.Width / 2;
            var bg = Common.Palette.BG;
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            var px = new byte[data.Stride * bmp.Height];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, px, 0, px.Length);
            int stride = data.Stride;
            bmp.UnlockBits(data);
            Func<int, bool> used = x =>
            {
                for (int y = y0; y < y1; y++)
                {
                    int p = y * stride + x * 3;
                    if (Math.Abs(px[p] - bg.B) + Math.Abs(px[p + 1] - bg.G) + Math.Abs(px[p + 2] - bg.R) > 24) return true;
                }
                return false;
            };
            int left = (int)(ox + 250 * sc), right = (int)(ox + 784 * sc);    // the clock + date never reach past ~250
            for (int x = mid; x < right; x++) if (used(x)) { right = x; break; }
            for (int x = mid; x > left; x--) if (used(x)) { left = x; break; }
            float gap = 14 * sc;
            float avail = Math.Min(mid - left, right - mid) * 2 - 2 * gap;   // stay centred on the screen
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                float size = 17 * sc;
                while (size > 11 * sc && Gfx.Measure(g, text, size, true) + 16 * sc > avail) size -= 1;
                float tw = Gfx.Measure(g, text, size, true);
                if (tw + 16 * sc > avail) return;   // no room (e.g. a long alert) - skip rather than overlap
                float cx = mid, ty = oy + 4 * sc, th = 32 * sc;
                using (var dot = new SolidBrush(color))
                    g.FillEllipse(dot, cx - tw / 2 - 12 * sc, ty + th / 2 - 4 * sc, 8 * sc, 8 * sc);
                Gfx.Text(g, cx - tw / 2 + 2 * sc, ty, tw + 4 * sc, th, text, size, Common.Palette.WHITE, StringAlignment.Near, true);
            }
        }

        public static void Progress(Bitmap bmp, double frac, Color color, LabDashboardSettings rc)
        {
            if (!rc.ShowProgress) return;
            frac = Math.Max(0, Math.Min(1, frac));
            int h = Math.Max(2, bmp.Height / 160);   // 3 px on 480
            using (var g = Graphics.FromImage(bmp))
            using (var track = new SolidBrush(Color.FromArgb(38, 45, 56)))
            using (var fill = new SolidBrush(color))
            {
                g.FillRectangle(track, 0, bmp.Height - h, bmp.Width, h);
                g.FillRectangle(fill, 0, bmp.Height - h, (float)(bmp.Width * frac), h);
            }
        }
    }

    internal static class Transition
    {
        private static double Ease(double t) { t = Math.Max(0, Math.Min(1, t)); return t * t * (3 - 2 * t); }

        /// <summary>Page change. dir = +1: new page comes in from the right; -1: from the left.</summary>
        public static Bitmap Slide(Bitmap a, Bitmap b, double t, int dir, string kind)
        {
            double e = Ease(t);
            int w = b.Width, h = b.Height;
            var r = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(r))
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.CompositingQuality = CompositingQuality.HighSpeed;
                if (kind == "fade")
                {
                    g.DrawImageUnscaled(a, 0, 0);
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetColorMatrix(new ColorMatrix { Matrix33 = (float)e });
                        g.DrawImage(b, new Rectangle(0, 0, w, h), 0, 0, w, h, GraphicsUnit.Pixel, ia);
                    }
                }
                else
                {
                    int dx = (int)Math.Round(w * e) * (dir < 0 ? -1 : 1);
                    g.DrawImageUnscaled(a, -dx, 0);
                    g.DrawImageUnscaled(b, (dir < 0 ? -w : w) - dx, 0);
                }
            }
            return r;
        }

        /// <summary>Zoom animation: the box grows from its place on the full page (t 0 -> 1).</summary>
        public static Bitmap Zoom(Bitmap full, RectangleF region, double t, int width, int height)
        {
            double e = Ease(t);
            float sc = Math.Min(full.Width / 800f, full.Height / 480f);
            float ox = (full.Width - 800 * sc) / 2f, oy = (full.Height - 480 * sc) / 2f;
            var box = new RectangleF(ox + region.X * sc, oy + region.Y * sc, region.Width * sc, region.Height * sc);
            // grow the box to the screen's shape so the zoom doesn't stretch
            float aspect = (float)width / height;
            float bw = Math.Max(box.Width, box.Height * aspect), bh = bw / aspect;
            var target = new RectangleF(box.X + box.Width / 2 - bw / 2, box.Y + box.Height / 2 - bh / 2, bw, bh);
            var src = new RectangleF(
                (float)(target.X * e), (float)(target.Y * e),
                (float)(full.Width + (target.Width - full.Width) * e), (float)(full.Height + (target.Height - full.Height) * e));
            var r = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(r))
            {
                g.Clear(Common.Palette.BG);
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.DrawImage(full, new RectangleF(0, 0, width, height), src, GraphicsUnit.Pixel);
            }
            return r;
        }
    }

    /// <summary>The 3-target touch calibration screen.</summary>
    internal static class Calibration
    {
        public static readonly PointF[] Targets = { new PointF(70, 70), new PointF(730, 70), new PointF(70, 410) };

        public static Bitmap Render(int width, int height, int step, int secondsLeft)
        {
            var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Common.Palette.BG);
                float sc = Math.Min(width / 800f, height / 480f);
                g.TranslateTransform((width - 800 * sc) / 2f, (height - 480 * sc) / 2f);
                g.ScaleTransform(sc, sc);
                Gfx.Text(g, 0, 170, 800, 40, "TOUCH CALIBRATION", 26, Common.Palette.WHITE, StringAlignment.Center, true);
                Gfx.Text(g, 0, 214, 800, 30, "Tap the center of the target  (" + (step + 1) + " of 3)", 18, Common.Palette.LABEL, StringAlignment.Center);
                Gfx.Text(g, 0, 250, 800, 24, "cancels in " + secondsLeft + " s", 13, Common.Palette.DIM, StringAlignment.Center, true);
                var p = Targets[Math.Max(0, Math.Min(2, step))];
                using (var pen = new Pen(Common.Palette.BLUE, 3))
                {
                    g.DrawEllipse(pen, p.X - 26, p.Y - 26, 52, 52);
                    g.DrawLine(pen, p.X - 40, p.Y, p.X + 40, p.Y);
                    g.DrawLine(pen, p.X, p.Y - 40, p.X, p.Y + 40);
                }
                g.FillEllipse(Gfx.Brush(Common.Palette.AMBER), p.X - 6, p.Y - 6, 12, 12);
            }
            return bmp;
        }

        public static Bitmap Message(int width, int height, string title, string sub, Color color)
        {
            var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Common.Palette.BG);
                float sc = Math.Min(width / 800f, height / 480f);
                g.TranslateTransform((width - 800 * sc) / 2f, (height - 480 * sc) / 2f);
                g.ScaleTransform(sc, sc);
                Gfx.Text(g, 0, 190, 800, 44, title, 28, color, StringAlignment.Center, true);
                Gfx.Text(g, 0, 238, 800, 30, sub, 16, Common.Palette.LABEL, StringAlignment.Center);
            }
            return bmp;
        }
    }

    internal sealed class TrayContext : ApplicationContext, ITrayHost
    {
        private readonly NotifyIcon _icon;
        private readonly Thread _worker;
        private volatile bool _stop, _reloadRequested, _listRequested, _skipRequested, _paused, _stopped, _calRequested;
        private volatile string _pinned;                      // null = rotate; else the page key to stay on
        private readonly ManualResetEvent _wake = new ManualResetEvent(false);
        private readonly ToolStripMenuItem _miRotate, _miStartup, _miAdd;
        private volatile HashSet<string> _rotation;           // the screens in the rotation now (set by the worker)
        internal static readonly string[] ScreenOrder = { "pc", "dns", "netdata", "unifi", "web", "safechain" };
        internal static readonly Dictionary<string, string> ScreenName = new Dictionary<string, string>
            { { "pc", "PC stats" }, { "dns", "DNS" }, { "netdata", "Server" }, { "unifi", "Network" }, { "web", "Website" }, { "safechain", "Safe Chain" } };
        private readonly Dictionary<string, ToolStripMenuItem> _miOnly = new Dictionary<string, ToolStripMenuItem>();
        private readonly IProTray _proTray;                   // the Pro part's menu items and license look (null in the free-only build)
        private Sys.EditorForm _editor;
        private SettingsForm _settings;
        private string _lastTip = "";
        private volatile bool _vocoreOn = true, _windowOn;
        private DisplaySettings _disp;
        private readonly FloatWindow _win;
        private volatile GestureRecognizer _gestures;
        private readonly ToolStripMenuItem _miVoCore, _miWindow, _miOnTop, _miClickThrough;
        private readonly Dictionary<int, ToolStripMenuItem> _miOpacity = new Dictionary<int, ToolStripMenuItem>();

        public TrayContext()
        {
            // The tray menu (also the floating window's right-click menu). Step 1.5: "Add a screen" opens the Settings
            // window on that screen's page; settings.ini itself is under Advanced.
            _proTray = Edition.Pro != null ? Edition.Pro.AttachTray(this) : null;
            var menu = new ContextMenuStrip { Renderer = new MenuRenderer() };   // light / dark with the taskbar, like the tray icon
            MenuRenderer.Apply(menu);
            Theme.Changed += (from, to) => { try { MenuRenderer.Apply(menu); } catch { } };
            var next = (ToolStripMenuItem)menu.Items.Add("Next screen", null, (s, e) => { _skipRequested = true; _wake.Set(); });
            next.Font = new Font(next.Font, FontStyle.Bold);
            menu.Items.Add(new ToolStripSeparator());
            _miAdd = new ToolStripMenuItem("Add a screen");
            menu.Items.Add(_miAdd);
            var miOnly = new ToolStripMenuItem("Show only");
            _miRotate = (ToolStripMenuItem)miOnly.DropDownItems.Add("Rotate screens", null, (s, e) => SetPinned(null));
            miOnly.DropDownItems.Add(new ToolStripSeparator());
            foreach (string k in ScreenOrder)
            {
                string key = k;
                _miOnly[key] = (ToolStripMenuItem)miOnly.DropDownItems.Add(ScreenName[key], null, (s, e) => SetPinned(key));
            }
            menu.Items.Add(miOnly);
            menu.Items.Add("Settings...", null, (s, e) => ShowSettings());
            menu.Items.Add(new ToolStripSeparator());
            _miWindow = (ToolStripMenuItem)menu.Items.Add("Show floating window", null, (s, e) => SetWindow(!_windowOn));
            var miWinMenu = new ToolStripMenuItem("Floating window");
            _miOnTop = (ToolStripMenuItem)miWinMenu.DropDownItems.Add("Stay on top", null, (s, e) => SetOnTop(!_disp.OnTop));
            _miClickThrough = (ToolStripMenuItem)miWinMenu.DropDownItems.Add("Click-through (clicks go to what's behind)", null, (s, e) => SetClickThrough(!_disp.ClickThrough));
            miWinMenu.DropDownItems.Add(new ToolStripSeparator());
            foreach (int pct in new[] { 100, 90, 80, 70, 60, 50, 40, 30 })
            {
                int v = pct;
                _miOpacity[v] = (ToolStripMenuItem)miWinMenu.DropDownItems.Add(v == 100 ? "Solid (100%)" : "See-through " + v + "%", null, (s, e) => SetOpacity(v));
            }
            miWinMenu.DropDownItems.Add(new ToolStripSeparator());
            miWinMenu.DropDownItems.Add("Reset position and size", null, (s, e) => ResetWindowBounds());
            menu.Items.Add(miWinMenu);
            _miVoCore = (ToolStripMenuItem)menu.Items.Add("Show on VoCore screen", null, (s, e) => SetVoCore(!_vocoreOn));
            menu.Items.Add(new ToolStripSeparator());
            var miTools = new ToolStripMenuItem("Tools");
            if (_proTray != null) _proTray.AddTools(miTools);        // connection tests and console links
            miTools.DropDownItems.Add("SysDash Layout Editor...", null, (s, e) => ShowEditor());
            if (_proTray != null) _proTray.AddLayoutTools(miTools);
            miTools.DropDownItems.Add("List sensors", null, (s, e) => { _listRequested = true; _wake.Set(); });
            miTools.DropDownItems.Add("Calibrate touch...", null, (s, e) => { _calRequested = true; _wake.Set(); });
            menu.Items.Add(miTools);
            var miAdv = new ToolStripMenuItem("Advanced");
            miAdv.DropDownItems.Add("Open settings.ini", null, (s, e) => Program.OpenInNotepad(IniFile.FilePath));
            miAdv.DropDownItems.Add("Reload settings", null, (s, e) => { ReloadDisplay(); _reloadRequested = true; _wake.Set(); });
            miAdv.DropDownItems.Add("Open log folder", null, (s, e) => OpenLogFolder());
            if (_proTray != null) _proTray.AddAdvanced(miAdv);
            miAdv.DropDownItems.Add(new ToolStripSeparator());
            _miStartup = (ToolStripMenuItem)miAdv.DropDownItems.Add("Start with Windows", null, (s, e) => ToggleStartup());
            miAdv.DropDownItems.Add("Show welcome again", null, (s, e) => ShowWelcome());
            menu.Items.Add(miAdv);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("About " + Program.AppName + " " + BuildInfo.ShownVersion, null, (s, e) => ShowAbout());
            menu.Items.Add("Quit", null, (s, e) => Quit());
            menu.Opening += (s, e) => RefreshMenu();
            RefreshMenu();
            UpdateChecks();

            _disp = DisplaySettings.Load();
            _vocoreOn = _disp.VoCore; _windowOn = _disp.Window;
            _win = new FloatWindow(g => { var gr = _gestures; if (gr != null) gr.Inject(g); }, SaveWindowBounds, () => SetWindow(false));
            _win.ContextMenuStrip = menu;
            var hwnd = _win.Handle;   // create it now so the worker can send frames before it's shown
            _win.ApplySettings(_disp);
            if (_windowOn) _win.Show();
            UpdateDisplayChecks();
            Log.Write("display: VoCore " + (_vocoreOn ? "on" : "off") + ", floating window " + (_windowOn ? "on" : "off"));

            Theme.Start();
            _icon = new NotifyIcon { Icon = Theme.TrayIcon, Text = Program.AppName, ContextMenuStrip = menu, Visible = true };
            Theme.Changed += (from, to) => { try { _icon.Icon = Theme.TrayIcon; } catch { } };   // the tray follows the taskbar's theme
            _icon.DoubleClick += (s, e) => { _skipRequested = true; _wake.Set(); };

            _worker = new Thread(Loop) { IsBackground = true, Name = "LabDashboard worker" };
            _worker.Start();

            if (FirstRun.ShowBalloon)
            {
                // just after the first-run wizard: point at the tray icon, once it has had a moment to appear
                var once = new System.Windows.Forms.Timer { Interval = 1500 };
                once.Tick += (s, e) =>
                {
                    once.Stop(); once.Dispose();
                    try { _icon.ShowBalloonTip(10000, Program.AppName, FirstRun.BalloonText, ToolTipIcon.None); Log.Write("first run: tray balloon shown"); } catch { }
                };
                once.Start();
            }

            // official build: the Pro trial's balloons, and locking the Pro screens the moment the license changes
            if (_proTray != null) _proTray.Start();

            Microsoft.Win32.SystemEvents.SessionEnding += (s, e) => { Log.Write("Windows is shutting down / logging off"); StopWorker(); };
            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
            Application.ApplicationExit += (s, e) => StopWorker();
        }

        private void SetPinned(string key)
        {
            _pinned = key;
            UpdateChecks();
            Log.Write("mode: " + (key ?? "rotate"));
            _wake.Set();
        }

        private void UpdateChecks()
        {
            if (_icon != null && _icon.ContextMenuStrip != null && _icon.ContextMenuStrip.InvokeRequired)
            {
                try { _icon.ContextMenuStrip.BeginInvoke(new Action(UpdateChecks)); } catch { }
                return;
            }
            string p = _pinned;
            _miRotate.Checked = p == null;
            foreach (var kv in _miOnly) kv.Value.Checked = kv.Key == p;
        }

        // ---- outputs: VoCore screen and floating window (each can be on or off)

        private void SetVoCore(bool on)
        {
            _vocoreOn = on; _disp.VoCore = on;
            DisplaySettings.Save("display", "vocore", DisplaySettings.YesNo(on));
            Log.Write("VoCore screen: " + (on ? "on" : "off"));
            UpdateDisplayChecks(); _wake.Set();
        }

        private void SetWindow(bool on)
        {
            _windowOn = on; _disp.Window = on;
            DisplaySettings.Save("display", "window", DisplaySettings.YesNo(on));
            Log.Write("floating window: " + (on ? "on" : "off"));
            if (on) { _win.ApplySettings(_disp); _win.Show(); } else _win.Hide();
            UpdateDisplayChecks(); _wake.Set();
        }

        private void SetOnTop(bool on)
        {
            _disp.OnTop = on; _win.TopMost = on;
            DisplaySettings.Save("window", "on_top", DisplaySettings.YesNo(on));
            UpdateDisplayChecks();
        }

        private void SetClickThrough(bool on)
        {
            _disp.ClickThrough = on; _win.SetClickThrough(on);
            DisplaySettings.Save("window", "click_through", DisplaySettings.YesNo(on));
            UpdateDisplayChecks();
        }

        private void SetOpacity(int pct)
        {
            _disp.Opacity = pct; _win.SetOpacityPct(pct);
            DisplaySettings.Save("window", "opacity", pct.ToString(CultureInfo.InvariantCulture));
            UpdateDisplayChecks();
        }

        private void SaveWindowBounds()
        {
            var b = _win.Bounds;
            _disp.X = b.X; _disp.Y = b.Y; _disp.Width = b.Width;
            DisplaySettings.Save("window", "x", b.X.ToString(CultureInfo.InvariantCulture));
            DisplaySettings.Save("window", "y", b.Y.ToString(CultureInfo.InvariantCulture));
            DisplaySettings.Save("window", "width", b.Width.ToString(CultureInfo.InvariantCulture));
        }

        private void ResetWindowBounds()
        {
            _disp.X = _disp.Y = int.MinValue; _disp.Width = 480;
            _win.ApplySettings(_disp);
            SaveWindowBounds();
        }

        private void ReloadDisplay()
        {
            _disp = DisplaySettings.Load();
            _vocoreOn = _disp.VoCore;
            _win.ApplySettings(_disp);
            if (_disp.Window != _windowOn) { _windowOn = _disp.Window; if (_windowOn) _win.Show(); else _win.Hide(); }
            UpdateDisplayChecks();
        }

        private void UpdateDisplayChecks()
        {
            _miVoCore.Checked = _vocoreOn;
            _miWindow.Checked = _windowOn;
            _miOnTop.Checked = _disp.OnTop;
            _miClickThrough.Checked = _disp.ClickThrough;
            foreach (var kv in _miOpacity) kv.Value.Checked = kv.Key == _disp.Opacity;
        }

        private void ToggleStartup()
        {
            string err;
            if (Startup.IsEnabled())
            {
                if (Startup.Disable(out err)) Log.Write("start with Windows: off");
                else MessageBox.Show("Couldn't turn off Start with Windows:\n\n" + err, Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!Startup.Enable(out err))
            {
                Log.Write("start with Windows failed: " + err);
                MessageBox.Show("Couldn't turn on Start with Windows:\n\n" + err, Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Log.Write("start with Windows: on");
            var others = Startup.OthersAtLogon();
            if (others.Count > 0)
            {
                string names = string.Join(" and ", others);
                var a = MessageBox.Show(names + (others.Count > 1 ? " are" : " is") + " also set to start with Windows. Only one app can drive the screen.\n\n" +
                    "Stop " + names + " from starting with Windows? (You can still run " + (others.Count > 1 ? "them" : "it") + " by hand.)",
                    Program.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (a == DialogResult.Yes) { Startup.RemoveOthers(); Log.Write("removed " + names + " from logon"); }
            }
        }

        private void ShowEditor()
        {
            if (_editor == null || _editor.IsDisposed) { _editor = new Sys.EditorForm(null); _editor.Show(); }
            if (_editor.WindowState == FormWindowState.Minimized) _editor.WindowState = FormWindowState.Normal;
            _editor.Activate();
        }

        private void ShowSettings() { ShowSettings(null); }

        /// <summary>Opens the Settings window (only ever one), on this page when one is named. An open window keeps its unsaved changes.</summary>
        private void ShowSettings(string page, bool add = false)
        {
            if (_settings == null || _settings.IsDisposed)
            {
                _settings = new SettingsForm(_icon.Icon, () => { ReloadDisplay(); _reloadRequested = true; _wake.Set(); }, ShowEditor);
                _settings.Show();
            }
            if (_settings.WindowState == FormWindowState.Minimized) _settings.WindowState = FormWindowState.Normal;
            _settings.Activate();
            if (page != null) _settings.GoTo(page, add);
        }

        /// <summary>The screens that aren't in the rotation now, in menu order.</summary>
        internal List<string> ScreensToAdd()
        {
            var rot = _rotation;
            if (rot == null)
            {
                // the worker hasn't built the rotation yet: the same answer from what is saved
                var rc = LabDashboardSettings.Load();
                rot = new HashSet<string>(rc.Pages.Where(k => Edition.IsUnlocked(k) && Edition.IsSetUp(k)));
            }
            return ScreenOrder.Where(k => !rot.Contains(k)).ToList();
        }

        /// <summary>Just before the menu opens: the ticks, what can be shown or tested, and the "Add a screen" list.</summary>
        internal void RefreshMenu()
        {
            try { _miStartup.Checked = Startup.IsEnabled(); } catch { }
            var notSet = _notSetUp;
            foreach (var kv in _miOnly) kv.Value.Enabled = Edition.IsUnlocked(kv.Key) && !notSet.Contains(kv.Key);   // a locked or not-set-up screen is never shown
            if (_proTray != null) _proTray.RefreshMenu();   // ... and its test, console link and layout editor are greyed

            var add = ScreensToAdd();
            _miAdd.DropDownItems.Clear();
            _miAdd.Enabled = add.Count > 0;
            _miAdd.ShortcutKeyDisplayString = add.Count > 0 ? null : "All screens are showing";
            foreach (string k in add)
            {
                string key = k;
                var it = new ToolStripMenuItem(ScreenName[key], null, (s, e) => { Log.Write("tray: add a screen: " + key); ShowSettings(key, true); });
                it.ShortcutKeyDisplayString = !Edition.IsUnlocked(key) ? "Pro" : !Edition.IsSetUp(key) ? "(not set up)" : null;
                _miAdd.DropDownItems.Add(it);
            }
        }

        private void OpenLogFolder()
        {
            try { Process.Start("explorer.exe", "\"" + Path.GetDirectoryName(Log.FilePath) + "\""); }
            catch (Exception ex) { Log.Write("open log folder failed: " + ex.Message); }
        }

        private WelcomeForm _welcome;

        private volatile HashSet<string> _notSetUp = new HashSet<string>();   // Pro screens with no real address yet

        // ---- what the Pro part may ask of the tray (ITrayHost)
        void ITrayHost.RequestReload() { _reloadRequested = true; _wake.Set(); }
        void ITrayHost.ShowSettingsPage(string page) { ShowSettings(page); }
        void ITrayHost.Balloon(string text) { _icon.ShowBalloonTip(10000, Program.AppName, text, ToolTipIcon.None); }
        HashSet<string> ITrayHost.NotSetUp { get { return _notSetUp; } }

        /// <summary>Official build: look at the license now (the Pro part also does this once a minute).</summary>
        internal void ProTick() { if (_proTray != null) _proTray.Tick(); }

        /// <summary>Tray menu "Show welcome again": the same wizard. Finish applies its three choices and nothing else.</summary>
        private void ShowWelcome()
        {
            if (_welcome == null || _welcome.IsDisposed)
            {
                bool plugged = VoCoreScreen.IsPluggedIn(), startup = false;
                try { startup = Startup.IsEnabled(); } catch { }
                var w = new WelcomeForm(false, _windowOn, _vocoreOn, plugged, startup);
                w.FormClosed += (s, e) =>
                {
                    if (!w.Finished) { Log.Write("welcome again: closed, nothing changed"); return; }
                    Log.Write("welcome again: finished (" + w.EndedWith + ")");
                    if (w.ChoseWindow != _windowOn) SetWindow(w.ChoseWindow);
                    if (plugged && w.ChoseVoCore != _vocoreOn) SetVoCore(w.ChoseVoCore);
                    if (w.ChoseStartup != startup) ToggleStartup();
                };
                _welcome = w;
                Log.Write("welcome again: wizard shown");
                w.Show();
            }
            _welcome.Activate();
        }

        private AboutDialog _about;

        private void ShowAbout()
        {
            if (_about == null || _about.IsDisposed) { _about = new AboutDialog(_icon.Icon); _about.Show(); }
            _about.Activate();
        }

        private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
            {
                Log.Write("PC going to sleep - blanking screen");
                _paused = true; _wake.Set(); Thread.Sleep(1500);
            }
            else if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            {
                Log.Write("PC resumed");
                _paused = false; _wake.Set();
            }
        }

        private void StopWorker()
        {
            if (_stopped) return;
            _stopped = true; _stop = true; _wake.Set();
            _worker.Join(4000);
        }

        private void Quit()
        {
            if (_editor != null && !_editor.IsDisposed)
            {
                _editor.Close();
                if (!_editor.IsDisposed) return;
            }
            if (_settings != null && !_settings.IsDisposed) _settings.Close();
            StopWorker();
            try { _win.Dispose(); } catch { }
            _icon.Visible = false;
            _icon.Dispose();
            ExitThread();
        }

        private void SetTip(string tip)
        {
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            if (tip == _lastTip) return;
            _lastTip = tip;
            try { _icon.Text = tip; } catch { }
        }

        private static string Short(Exception ex)
        {
            var st = ex.StackTrace ?? "";
            int nl = st.IndexOf('\n');
            return ex.GetType().Name + ": " + ex.Message + (st.Length > 0 ? "  @ " + (nl > 0 ? st.Substring(0, nl) : st).Trim() : "");
        }

        // ------------------------------------------------------------------ worker

        private enum Anim { None, SlideNext, SlidePrev, ZoomIn, ZoomOut }

        private void Loop()
        {
            var rc = LabDashboardSettings.Load();
            var sysCfg = rc.ApplyTo(Sys.Settings.Load());
            // official build: the Pro screens' settings, pages and pollers. Locked screens, and screens that are not
            // set up, make no network requests.
            var pro = Edition.Pro != null ? Edition.Pro.StartRuntime(rc) : null;
            if (pro != null) _notSetUp = pro.NotSetUp;
            var touchCfg = TouchSettings.Load();
            try { Sys.Live.Active = Sys.LayoutFile.LoadActiveOrDefault(sysCfg); } catch (Exception ex) { Log.Write("layout load failed: " + ex.Message); }

            var pc = new PcPage { Cfg = sysCfg };
            var all = new Dictionary<string, Page> { { "pc", pc } };
            if (pro != null) foreach (var kv in pro.Pages) all[kv.Key] = kv.Value;
            var gestures = new GestureRecognizer(new TouchMap(touchCfg, rc), touchCfg);
            gestures.GestureReady += () => _wake.Set();
            _gestures = gestures;

            // ads (free version only, step 1.7)
            var adTriggers = new AdTriggers();
            var adLoader = new AdLoader(adTriggers);
            var adSched = new AdSchedule();
            var adPage = new AdPage();

            Func<List<Page>> build = () =>
            {
                var list = new List<Page>();
                foreach (var key in rc.Pages)
                {
                    if (!Edition.IsUnlocked(key)) continue;   // locked: never on the VoCore or the floating window
                    if (_notSetUp.Contains(key)) continue;    // not set up: left out of the rotation
                    if (pro != null && !pro.IsOn(key)) continue;   // off = hidden, and no requests
                    Page p;
                    if (!all.TryGetValue(key, out p)) continue;
                    p.Seconds = rc.Seconds[key];
                    if (p.Seconds > 0) list.Add(p);
                }
                if (list.Count == 0) { pc.Seconds = 20; list.Add(pc); }
                _rotation = new HashSet<string>(list.Select(p => p.Key));
                return list;
            };
            var pages = build();
            Func<string> lockedNote = () => { var l = ScreenOrder.Where(k => !Edition.IsUnlocked(k)).ToList(); return l.Count == 0 ? "none" : string.Join(", ", l); };
            Log.Write("license: locked screens: " + lockedNote());
            if (pro != null) Log.Write("pollers: " + pro.Pollers);
            Log.Write("starting " + Program.AppName + " " + BuildInfo.VersionText + " (" + string.Join(", ", pages.Select(p => p.Key + " " + p.Seconds + " s")) +
                      (pro != null ? pro.StartText : "") + "; touch: " + (touchCfg.Enabled ? (touchCfg.Matrix != null ? "calibrated" : "on") : "off") + ")");

            int idx = Math.Max(0, pages.FindIndex(p => p.Key == rc.StartWith));
            Sys.SensorReader sensors = null;
            VoCoreScreen screen = null;
            DateTime now = DateTime.Now, pageStart = now;
            DateTime manualUntil = DateTime.MinValue, zoomAt = DateTime.MinValue;
            string lastHold = null, lastPage = null;
            RectangleF? zoom = null;
            Bitmap lastFrame = null;
            string lastSensorErr = null, lastScreenErr = null;
            DateTime nextScreenTry = DateTime.MinValue;
            string lastConnectErr = null;

            // calibration state
            int calStep = -1; DateTime calDeadline = DateTime.MinValue, calMsgUntil = DateTime.MinValue;
            string calMsg = null, calSub = null; Color calColor = Color.White;
            var calRx = new float[3]; var calRy = new float[3];

            while (!_stop)
            {
                var t0 = Stopwatch.StartNew();
                if (_paused)
                {
                    if (screen != null) { screen.Blank(); screen.Dispose(); screen = null; }
                    _wake.WaitOne(1000); _wake.Reset();
                    if (pro != null) pro.ResetTimers();
                    pageStart = DateTime.Now;
                    continue;
                }
                if (_wake.WaitOne(0))
                {
                    _wake.Reset();
                    if (_stop) break;
                    if (_reloadRequested)
                    {
                        _reloadRequested = false;
                        string curKey = pages[idx].Key;
                        rc = LabDashboardSettings.Load();
                        sysCfg = rc.ApplyTo(Sys.Settings.Load()); pc.Cfg = sysCfg;
                        if (pro != null) { pro.Reload(rc); _notSetUp = pro.NotSetUp; }   // before any poller sees the new settings
                        touchCfg = TouchSettings.Load(); gestures.Update(new TouchMap(touchCfg, rc), touchCfg);
                        if (pro != null) Log.Write("pollers: " + pro.Pollers);
                        pages = build();
                        idx = Math.Max(0, pages.FindIndex(p => p.Key == curKey));
                        try { Sys.Live.Active = Sys.LayoutFile.LoadActiveOrDefault(sysCfg); } catch (Exception ex) { Log.Write("layout reload failed: " + ex.Message); }
                        try { if (screen != null) screen.SetBrightness(rc.Brightness); } catch { }
                        Log.Write("license: locked screens: " + lockedNote());
                        Log.Write("settings reloaded (" + string.Join(", ", pages.Select(p => p.Key + " " + p.Seconds + " s")) + ")");
                    }
                    if (_calRequested)
                    {
                        _calRequested = false;
                        calStep = 0; calDeadline = DateTime.Now.AddSeconds(20); zoom = null;
                        Gesture junk; while (gestures.Queue.TryDequeue(out junk)) { }
                        Log.Write("touch calibration started");
                    }
                }
                now = DateTime.Now;

                // ---- PC sensors (always read, so the page is current the moment it appears)
                try
                {
                    if (sensors == null) sensors = new Sys.SensorReader();
                    if (_listRequested)
                    {
                        _listRequested = false;
                        var path = Path.Combine(Program.Dir, "sensors.txt");
                        sensors.WriteList(path);
                        Program.OpenInNotepad(path);
                    }
                    pc.Set = sensors.Read();
                    Sys.Live.Latest = pc.Set;
                    lastSensorErr = null;
                }
                catch (Exception ex)
                {
                    var m = Short(ex);
                    if (m != lastSensorErr) { Log.Write("sensor error: " + m + "  (restarting sensors)"); lastSensorErr = m; }
                    if (sensors != null) { sensors.Dispose(); sensors = null; }
                    pc.Set = new Sys.SensorSet { Ok = false };
                }

                // ---- ads: free version only. The triggers use what is already read (CPU temperature, drives).
                bool adFree = Edition.IsFree;
                if (adFree)
                {
                    adTriggers.Cpu(pc.Set != null ? pc.Set.Get("cpu.temp") : null, sysCfg.CpuTempCap, now);
                    adTriggers.Disks(now);
                }

                // ---- official build: the Pro screens fetch what is due and get their newest numbers
                if (pro != null) pro.Tick(now);

                // ---- touch gestures and the tray's "next screen"
                Anim anim = Anim.None;
                RectangleF animRegion = RectangleF.Empty;
                Gesture ge;
                while (gestures.Queue.TryDequeue(out ge))
                {
                    if (calStep >= 0)
                    {
                        if (ge.Kind != GestureKind.Tap || ge.Mouse) continue;
                        calRx[calStep] = ge.RawX; calRy[calStep] = ge.RawY;
                        Log.Write("calibration target " + (calStep + 1) + ": raw " + ge.RawX + "," + ge.RawY);
                        calStep++; calDeadline = now.AddSeconds(20);
                        if (calStep == 3)
                        {
                            calStep = -1;
                            var sx = Calibration.Targets.Select(p => p.X * Math.Min(rc.Width / 800f, rc.Height / 480f) + (rc.Width - 800 * Math.Min(rc.Width / 800f, rc.Height / 480f)) / 2).ToArray();
                            var sy = Calibration.Targets.Select(p => p.Y * Math.Min(rc.Width / 800f, rc.Height / 480f) + (rc.Height - 480 * Math.Min(rc.Width / 800f, rc.Height / 480f)) / 2).ToArray();
                            var m = TouchMap.Solve(calRx, calRy, sx, sy);
                            if (m == null)
                            {
                                calMsg = "CALIBRATION FAILED"; calSub = "The three taps were in a line - try again from the tray menu."; calColor = Common.Palette.RED;
                            }
                            else
                            {
                                string val = TouchSettings.FormatMatrix(m);
                                try { IniFile.Set("touch", "calibration", val); } catch (Exception ex) { Log.Write("could not save calibration: " + ex.Message); }
                                touchCfg.Matrix = m;
                                gestures.Update(new TouchMap(touchCfg, rc), touchCfg);
                                Log.Write("touch calibrated: " + val);
                                calMsg = "TOUCH CALIBRATED"; calSub = "Swipe to change screens · double-tap a box to zoom"; calColor = Common.Palette.GREEN;
                            }
                            calMsgUntil = now.AddSeconds(2.5);
                        }
                        continue;
                    }

                    if (adSched.Showing != null)
                    {
                        // an ad is up: a tap or click opens its link (or the Pro page from the bottom line); nothing else
                        if (ge.Kind != GestureKind.Tap) continue;
                        bool removeLine = AdPage.OnRemoveLine(ge.X, ge.Y, rc.Width, rc.Height);
                        string to = removeLine ? Ads.ProPage : Ads.ClickUrl(adSched.Showing);
                        Log.Write("ad: click " + (removeLine ? "remove-ads line" : adSched.Showing.Id) + " -> " + to);
                        Program.OpenUrl(to);
                        continue;
                    }

                    if (ge.Kind == GestureKind.SwipeLeft || ge.Kind == GestureKind.SwipeRight)
                    {
                        bool fwd = ge.Kind == GestureKind.SwipeLeft;
                        zoom = null;
                        idx = (idx + (fwd ? 1 : pages.Count - 1)) % pages.Count;
                        pageStart = now;
                        manualUntil = now.AddSeconds(touchCfg.ManualHoldSeconds);
                        if (_pinned != null) { _pinned = pages[idx].Key; UpdateChecks(); }
                        anim = pages.Count > 1 ? (fwd ? Anim.SlideNext : Anim.SlidePrev) : Anim.None;
                        if (touchCfg.Log) Log.Write("swipe -> " + pages[idx].Key);
                    }
                    else if (ge.Kind == GestureKind.DoubleTap)
                    {
                        if (zoom.HasValue) { anim = Anim.ZoomOut; animRegion = zoom.Value; zoom = null; pageStart = now; }
                        else
                        {
                            var hit = pages[idx].Hit(ge.X, ge.Y, rc.Width, rc.Height);
                            if (hit.HasValue) { zoom = hit; zoomAt = now; anim = Anim.ZoomIn; animRegion = hit.Value; if (touchCfg.Log) Log.Write("zoom in: " + pages[idx].Key + " " + hit.Value); }
                        }
                    }
                }
                if (_skipRequested)
                {
                    _skipRequested = false; zoom = null;
                    idx = (idx + 1) % pages.Count; pageStart = now; manualUntil = now.AddSeconds(touchCfg.ManualHoldSeconds);
                    if (_pinned != null) { _pinned = pages[idx].Key; UpdateChecks(); }
                    anim = Anim.SlideNext;
                }
                if (zoom.HasValue && touchCfg.ZoomTimeoutSeconds > 0 && (now - zoomAt).TotalSeconds > touchCfg.ZoomTimeoutSeconds)
                {
                    anim = Anim.ZoomOut; animRegion = zoom.Value; zoom = null; pageStart = now;
                }

                // ---- which page? (pinned, alert hold, or the rotation timer)
                bool held = false;
                string pinned = _pinned;
                if (pinned != null && (!Edition.IsUnlocked(pinned) || _notSetUp.Contains(pinned) || !all.ContainsKey(pinned))) { _pinned = pinned = null; UpdateChecks(); }
                if (adSched.Showing != null) pageStart = now;   // the screen under an ad gets its full time afterwards
                else if (anim == Anim.None && !zoom.HasValue && calStep < 0)
                {
                    if (pinned != null)
                    {
                        int pi = pages.FindIndex(p => p.Key == pinned);
                        if (pi < 0) { var pp = all[pinned]; if (pp.Seconds <= 0) pp.Seconds = 20; pages.Add(pp); pi = pages.Count - 1; }
                        if (pi != idx) { idx = pi; pageStart = now; anim = Anim.SlideNext; }
                    }
                    else
                    {
                        // Alerts can keep a page up - but not for a while after you've swiped.
                        var holding = now >= manualUntil ? pages.Where(p => rc.Holds(p)).OrderByDescending(p => p.Alert).ToList() : new List<Page>();
                        if (holding.Count > 0)
                        {
                            held = true;
                            if (!holding.Contains(pages[idx]))
                            {
                                idx = pages.IndexOf(holding[0]); pageStart = now; anim = Anim.SlideNext;
                            }
                        }
                        else if (pages.Count > 1 && (now - pageStart).TotalSeconds >= pages[idx].Seconds)
                        {
                            idx = (idx + 1) % pages.Count; pageStart = now; anim = Anim.SlideNext;
                        }
                    }
                }

                // ---- ad slot: stats and ad alternate at the lengths of today's step of the ad ladder (AdLadder),
                //      never while an alert, a zoom or the touch calibration has the screen
                {
                    bool blocked = held || zoom.HasValue || calStep >= 0 || now < calMsgUntil || pages.Any(p => rc.Holds(p));
                    var adNow = now;
                    var ch = adSched.Tick(now, adFree, blocked, adFree ? AdLadder.Step(now) : 1, () => Ads.Pick(adNow, adTriggers));
                    if (ch == AdSchedule.Change.Started)
                    {
                        adPage.Current = adSched.Showing; anim = Anim.SlideNext;
                        Log.Write("ad: shown " + adSched.Showing.Id + (adSched.Showing.Trigger.Length > 0 ? " (trigger " + adSched.Showing.Trigger + ")" : "")
                                  + " (step " + adSched.ShownStep + ": " + AdLadder.AdSeconds(adSched.ShownStep) + " s, after " + AdLadder.StatsSeconds(adSched.ShownStep) + " s of stats)");
                    }
                    else if (ch == AdSchedule.Change.Ended) { anim = Anim.SlideNext; pageStart = now; }
                }
                bool adUp = adSched.Showing != null;
                string holdNow = held ? pages[idx].Key : null;
                if (calStep < 0 && !zoom.HasValue && (anim == Anim.None || held) && holdNow != lastHold)
                {
                    Log.Write(holdNow != null ? "alert hold: staying on " + holdNow + " - " + pages[idx].Status : "alert hold over - rotating again");
                    lastHold = holdNow;
                }
                if (idx >= pages.Count) idx = 0;
                var page = pages[idx];
                if (page.Key != lastPage) { Log.Write("page: " + page.Key); lastPage = page.Key; }
                bool rotating = pinned == null && !held && !zoom.HasValue && pages.Count > 1 && calStep < 0 && !adUp;
                double frac = rotating ? (now - pageStart).TotalSeconds / page.Seconds : 0;

                string status = string.Join(" · ", pages.Select(p => p.Status).Where(s => s.Length > 0));
                SetTip(page.Title + (zoom.HasValue ? " (zoomed)" : held ? " (alert hold)" : pinned != null ? " (pinned)" : "") + (status.Length > 0 ? " · " + status : ""));

                // ---- outputs: VoCore screen and / or floating window
                bool voOn = _vocoreOn, winOn = _windowOn;
                if (!voOn && screen != null) { screen.Blank(); screen.Dispose(); screen = null; lastConnectErr = null; Log.Write("VoCore screen released"); }
                if (voOn && screen == null && now >= nextScreenTry)
                {
                    try
                    {
                        screen = new VoCoreScreen(rc.Brightness);
                        Log.Write("VoCore screen connected");
                        if (touchCfg.Enabled) screen.StartTouch(gestures.OnReport, gestures.OnIdle);
                        anim = Anim.None; lastConnectErr = null;
                    }
                    catch (Exception ex)
                    {
                        if (screen != null) { screen.Dispose(); screen = null; }
                        var m = Short(ex);
                        if (m != lastConnectErr) { Log.Write("screen error: " + m + "  (retrying every 5 s)"); lastConnectErr = m; }
                        nextScreenTry = now.AddSeconds(5);
                    }
                }
                if (screen == null && !winOn) { _wake.WaitOne(voOn ? 5000 : 1000); continue; }
                Action<Bitmap> show = b =>
                {
                    if (winOn) _win.Push(b);
                    if (screen != null) screen.Show(b, rc.Mirror, rc.Rotate180);
                };

                // ---- draw
                try
                {
                    int W = rc.Width, H = rc.Height;
                    Bitmap frame;
                    if (calStep >= 0)
                    {
                        if (now > calDeadline)
                        {
                            calStep = -1; calMsg = "CALIBRATION CANCELLED"; calSub = "No tap seen - is this a touch screen? (labdashboard.log has details)";
                            calColor = Common.Palette.AMBER; calMsgUntil = now.AddSeconds(3);
                            Log.Write("touch calibration timed out");
                        }
                        frame = calStep >= 0
                            ? Calibration.Render(W, H, calStep, (int)Math.Ceiling((calDeadline - now).TotalSeconds))
                            : Calibration.Message(W, H, calMsg, calSub, calColor);
                        anim = Anim.None;
                    }
                    else if (now < calMsgUntil)
                    {
                        frame = Calibration.Message(W, H, calMsg, calSub, calColor);
                        anim = Anim.None;
                        pageStart = now;
                    }
                    else if (adUp)
                    {
                        frame = adPage.Render(W, H, DateTime.Now);   // full screen: no title, no progress bar
                    }
                    else
                    {
                        frame = zoom.HasValue ? page.RenderZoom(zoom.Value, W, H, DateTime.Now) : page.Render(W, H, DateTime.Now);
                        if (!zoom.HasValue) Overlay.Title(frame, rc.Titles[page.Key], page.Accent, rc);
                        if (rotating) Overlay.Progress(frame, frac, page.Accent, rc);
                    }

                    if (anim != Anim.None && lastFrame != null && lastFrame.Width == frame.Width && lastFrame.Height == frame.Height
                        && rc.Transition != "none" && rc.Transition != "off")
                    {
                        int n = rc.TransitionFrames;
                        if (anim == Anim.ZoomIn || anim == Anim.ZoomOut)
                        {
                            // grow from (or shrink back to) the box, using the full page as the picture
                            using (var full = page.Render(W, H, DateTime.Now))
                            {
                                Overlay.Title(full, rc.Titles[page.Key], page.Accent, rc);
                                for (int i = 1; i < n && !_stop; i++)
                                {
                                    double t = (double)i / n;
                                    using (var tf = Transition.Zoom(full, animRegion, anim == Anim.ZoomIn ? t : 1 - t, W, H))
                                        show(tf);
                                }
                            }
                        }
                        else
                        {
                            int dir = anim == Anim.SlidePrev ? -1 : 1;
                            for (int i = 1; i < n && !_stop; i++)
                                using (var tf = Transition.Slide(lastFrame, frame, (double)i / n, dir, rc.Transition))
                                    show(tf);
                        }
                    }
                    show(frame);
                    if (lastFrame != null) lastFrame.Dispose();
                    lastFrame = frame;
                    lastScreenErr = null;
                }
                catch (Exception ex)
                {
                    var m = Short(ex);
                    if (m != lastScreenErr) { Log.Write("screen error: " + m + "  (retrying every 5 s)"); lastScreenErr = m; }
                    if (screen != null) { screen.Dispose(); screen = null; }
                    nextScreenTry = DateTime.Now.AddSeconds(5);
                    _wake.WaitOne(winOn ? 1000 : 5000);
                    continue;
                }

                // Sleep until the next refresh, the next switch, or a touch - whichever comes first.
                double waitMs = (calStep >= 0 ? 250 : rc.Refresh * 1000) - t0.ElapsedMilliseconds;
                if (rotating)
                {
                    double left = (pageStart.AddSeconds(page.Seconds) - DateTime.Now).TotalMilliseconds;
                    if (left > 0 && left < waitMs) waitMs = left;
                }
                if (adUp)
                {
                    double left = (adSched.Until - DateTime.Now).TotalMilliseconds;
                    if (left > 0 && left < waitMs) waitMs = left;
                }
                if (!gestures.Queue.IsEmpty) waitMs = 0;
                _wake.WaitOne((int)Math.Max(15, waitMs));
            }
            if (pro != null) pro.Stop();
            adLoader.Stop();
            if (lastFrame != null) lastFrame.Dispose();
            if (screen != null) { screen.Blank(); screen.Dispose(); }
            if (sensors != null) sensors.Dispose();
            Log.Write("stopped");
        }
    }
}
