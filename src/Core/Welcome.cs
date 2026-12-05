// First-run setup: decides whether this is a new install, and the 3-page welcome wizard.
// A new install (no settings.ini) gets the file made from the template and sees the wizard once.
// An existing settings.ini with no first_run_done key (an upgrade) skips the wizard and gets the key added.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using Common = ShaferWare.Common;

namespace ShaferWare.LabDashboard
{
    internal static class FirstRun
    {
        public const string Section = "labdashboard", Key = "first_run_done";
        public const string BalloonText = "LabDashboard is running here. Right-click for Settings.";

        /// <summary>True when the welcome wizard just ran for the first time: the tray then shows its balloon.</summary>
        public static bool ShowBalloon { get; private set; }

        private static string TemplateText()
        {
            string path = Path.Combine(Program.Dir, "settings.template.ini");
            if (File.Exists(path)) return File.ReadAllText(path);
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("settings.template.ini"))   // the copy built into the exe
            using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
        }

        private static void SetKeys(params string[] sectionKeyValue)
        {
            var ini = IniEditor.Load(IniFile.FilePath);
            for (int i = 0; i + 2 < sectionKeyValue.Length; i += 3) ini.Set(sectionKeyValue[i], sectionKeyValue[i + 1], sectionKeyValue[i + 2]);
            ini.Save(IniFile.FilePath);
        }

        /// <summary>Call once at start, before the tray. Returns true when the welcome wizard should show now.</summary>
        public static bool Prepare()
        {
            try
            {
                if (!File.Exists(IniFile.FilePath))
                {
                    File.WriteAllText(IniFile.FilePath, TemplateText(), new UTF8Encoding(false));
                    // "no" until the wizard is finished or closed, so a crash half-way shows it again
                    bool vocore = VoCoreScreen.IsPluggedIn();
                    SetKeys(Section, Key, "no", "display", "window", "yes", "display", "vocore", DisplaySettings.YesNo(vocore));
                    Log.Write("first run: new install, settings.ini created from the template (floating window on, VoCore " + (vocore ? "on" : "off, not plugged in") + ")");
                    return true;
                }
                var kv = Common.Ini.ReadSections(IniFile.FilePath);
                string v = Common.Ini.Str(kv, Section + "." + Key, null);
                if (v == null)
                {
                    SetKeys(Section, Key, "yes");
                    Log.Write("first run: existing settings.ini (an upgrade), wizard skipped, " + Key + " added");
                    return false;
                }
                return !Common.Ini.Bool(kv, Section + "." + Key, true);
            }
            catch (Exception ex) { Log.Write("first run check failed: " + ex.Message); return false; }
        }

        /// <summary>The first-run wizard, before the tray starts. Finish or closing it both end with the done flag written.</summary>
        public static void RunWizard()
        {
            bool plugged = VoCoreScreen.IsPluggedIn();
            using (var w = new WelcomeForm(true, true, plugged, plugged, false))
            {
                Log.Write("first run: welcome wizard shown");
                w.ShowDialog();
                Finish(w, true);
            }
            ShowBalloon = true;
        }

        /// <summary>Writes what the wizard ended with. First run closed early = the defaults: floating window on, VoCore only if plugged in.</summary>
        private static void Finish(WelcomeForm w, bool firstRun)
        {
            try
            {
                bool window = w.Finished ? w.ChoseWindow : true;
                bool vocore = w.Finished ? w.ChoseVoCore : w.VoCorePlugged;
                SetKeys("display", "window", DisplaySettings.YesNo(window), "display", "vocore", DisplaySettings.YesNo(vocore), Section, Key, "yes");
                Log.Write("first run: wizard " + (w.Finished ? "finished (" + w.EndedWith + ")" : "closed early, defaults kept") + ": floating window " + (window ? "on" : "off") +
                          ", VoCore " + (vocore ? "on" : "off") + "; " + Key + " = yes");
                if (w.Finished && w.ChoseStartup) EnableStartup();
            }
            catch (Exception ex) { Log.Write("first run: could not save the wizard's choices: " + ex.Message); }
        }

        /// <summary>Start with Windows, through the same logon task the tray menu uses.</summary>
        public static void EnableStartup()
        {
            string err;
            if (Startup.IsEnabled()) return;
            if (Startup.Enable(out err)) { Log.Write("start with Windows: on"); return; }
            Log.Write("start with Windows failed: " + err);
            MessageBox.Show("Couldn't turn on Start with Windows:\n\n" + err, Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>
    /// The welcome wizard: Welcome, Where to show it, More screens. Same light/dark look and icons as Settings.
    /// It only reads sample data and makes no network requests. The caller applies what the customer chose.
    /// </summary>
    internal sealed class WelcomeForm : DarkDialog
    {
        private const int W = 600, H = 500, LogoW = 190;
        private static readonly string[] PaidKeys = { "dns", "netdata", "unifi", "web", "safechain" };
        private static readonly string[] PaidNames = { "DNS", "Server", "Network", "Website", "Safe Chain" };

        private readonly bool _firstRun;
        private readonly PictureBox _logo;
        private readonly Panel[] _pages = new Panel[3];
        private readonly ThemedButton _back, _next;
        private readonly CheckBox _window, _vocore, _startup;
        private readonly List<Image> _pictures = new List<Image>();
        private int _page;

        public readonly bool VoCorePlugged;
        /// <summary>True once the customer clicked Finish on the last page.</summary>
        public bool Finished { get; private set; }
        public string EndedWith { get; private set; }
        public bool ChoseWindow { get { return _window.Checked; } }
        public bool ChoseVoCore { get { return _vocore.Enabled && _vocore.Checked; } }
        public bool ChoseStartup { get { return _startup.Checked; } }
        public int Page { get { return _page; } }

        public WelcomeForm(bool firstRun, bool window, bool vocore, bool vocorePlugged, bool startup)
            : base("Welcome to " + Program.AppName, null, new Size(W, H))
        {
            _firstRun = firstRun; VoCorePlugged = vocorePlugged;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;

            _logo = new PictureBox { Location = new Point(14, 8), Size = new Size(LogoW, 58), SizeMode = PictureBoxSizeMode.CenterImage, Image = Theme.Wordmark(LogoW) };
            Controls.Add(_logo);
            for (int i = 0; i < 3; i++)
            {
                _pages[i] = new Panel { Location = new Point(0, 70), Size = new Size(W, H - 70 - 52), BackColor = Bg, Visible = false };
                Controls.Add(_pages[i]);
            }

            // ---- 1. Welcome
            var p = _pages[0];
            Title(p, "Welcome");
            Note(p, "LabDashboard shows your PC stats in a small window you can move anywhere.", 24, 46, W - 48, 22, Text1);
            p.Controls.Add(Picture("pc", new Rectangle((W - 440) / 2, 82, 440, 264), false, false));

            // ---- 2. Where to show it
            p = _pages[1];
            Title(p, "Where to show it");
            _window = Check(p, "Floating window", 56, window);
            Note(p, "A small window on your desktop. Drag it anywhere.", 44, 80, W - 68, 20, Dim);
            _vocore = Check(p, "VoCore screen", 122, vocorePlugged && vocore);
            _vocore.Enabled = vocorePlugged;
            if (!vocorePlugged)
            {
                // Windows draws a greyed tick box's own text badly on a dark window, so the name goes in a quiet label
                _vocore.Text = "";
                var name = Note(p, "VoCore screen", 44, 123, 300, 22, Dim);
                name.Font = _vocore.Font;
            }
            Note(p, vocorePlugged ? "The small USB screen plugged into this PC." : "No VoCore screen found.", 44, 146, W - 68, 20, Dim);
            _startup = Check(p, "Start with Windows", 188, startup);
            Note(p, "Starts LabDashboard when you sign in, with the rights it needs to read temperatures, without a prompt.", 44, 212, W - 68, 36, Dim);

            // ---- 3. More screens
            p = _pages[2];
            Title(p, "More screens");
            bool free = Edition.IsFree;                 // during the Pro trial the pictures show no lock, and a small "Trial" tag
            string trialDays = Edition.TrialDaysText;   // "12 days" while the trial runs
            int pw = 176, ph = 106, gap = 12, left = (W - (3 * pw + 2 * gap)) / 2;
            for (int i = 0; i < PaidKeys.Length; i++)
            {
                int row = i / 3, col = i % 3;
                int x = row == 0 ? left + col * (pw + gap) : (W - (2 * pw + gap)) / 2 + col * (pw + gap);
                int y = 46 + row * (ph + 26);
                p.Controls.Add(Picture(PaidKeys[i], new Rectangle(x, y, pw, ph), free, trialDays != null));
                var cap = Note(p, PaidNames[i], x, y + ph + 3, pw, 18, Dim);
                cap.TextAlign = ContentAlignment.TopCenter;
            }
            string proText = trialDays != null
                ? "You have " + trialDays + " of LabDashboard Pro free: every screen, no ads. After that, PC stats stays free."
                : "Unlock them all with LabDashboard Pro.";
            var pro = Note(p, proText, 24, 46 + 2 * (ph + 26) + 2, W - 48, trialDays != null ? 38 : 22, Text1);
            pro.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            var link = new LinkLabel { Text = "See what's in LabDashboard Pro", Location = new Point(24, pro.Bottom + 4), AutoSize = true, LinkColor = Accent, ActiveLinkColor = Accent, VisitedLinkColor = Accent };
            link.LinkClicked += (s, e) => Program.OpenUrl("https://shaferware.com");
            p.Controls.Add(link);

            // ---- buttons
            _back = NewButton("Back", W - 14 - 96 - 8 - 96, H - 42, 96);
            _next = NewButton("Next", W - 14 - 96, H - 42, 96);
            _next.Primary = true;
            _back.Click += (s, e) => ShowPage(_page - 1);
            _next.Click += (s, e) => { if (_page < 2) ShowPage(_page + 1); else End("Finish"); };
            AcceptButton = _next;
            ShowPage(0);
        }

        private void End(string how) { Finished = true; EndedWith = how; DialogResult = DialogResult.OK; Close(); }

        /// <summary>0 = Welcome, 1 = Where to show it, 2 = More screens.</summary>
        internal void ShowPage(int i)
        {
            _page = Math.Max(0, Math.Min(2, i));
            for (int k = 0; k < 3; k++) _pages[k].Visible = k == _page;
            _back.Visible = _page >= 1;
            _next.Text = _page == 2 ? "Finish" : "Next";
            _next.Focus();
        }

        protected override void OnLookChanged() { _logo.Image = Theme.Wordmark(LogoW); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) foreach (var img in _pictures) img.Dispose();
            base.Dispose(disposing);
        }

        private void Title(Panel p, string text)
        {
            p.Controls.Add(new Label { Text = text, Location = new Point(22, 6), AutoSize = true, Font = new Font("Segoe UI", 14f, FontStyle.Bold), ForeColor = Text1 });
        }

        private Label Note(Panel p, string text, int x, int y, int w, int h, Color color)
        {
            var l = new Label { Text = text, Location = new Point(x, y), Size = new Size(w, h), ForeColor = color };
            p.Controls.Add(l);
            return l;
        }

        private CheckBox Check(Panel p, string text, int y, bool on)
        {
            var c = new CheckBox { Text = text, Location = new Point(26, y), AutoSize = true, Checked = on, ForeColor = Text1, Font = new Font("Segoe UI", 10f) };
            p.Controls.Add(c);
            return c;
        }

        /// <summary>A stats screen drawn from sample data (no servers asked), scaled down; locked ones get a lock.</summary>
        private PictureBox Picture(string key, Rectangle r, bool locked, bool trial)
        {
            var bmp = new Bitmap(r.Width, r.Height);
            try
            {
                using (var src = SamplePicture.Render(key))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(src, new Rectangle(0, 0, r.Width, r.Height));
                    if (locked)
                    {
                        using (var shade = new SolidBrush(Color.FromArgb(110, 0, 0, 0))) g.FillRectangle(shade, 0, 0, r.Width, r.Height);
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        var c = new Rectangle(r.Width / 2 - 17, r.Height / 2 - 17, 34, 34);
                        using (var disc = new SolidBrush(Theme.Navy)) g.FillEllipse(disc, c);
                        using (var ring = new Pen(Theme.Sky, 1.5f)) g.DrawEllipse(ring, c);
                        DrawLock(g, c);
                    }
                    if (trial)
                    {
                        // a small "Trial" tag in the top right corner
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        using (var f = new Font("Segoe UI", 7.5f, FontStyle.Bold))
                        {
                            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                            var sz = Size.Ceiling(g.MeasureString("Trial", f));
                            var tag = new Rectangle(r.Width - sz.Width - 12, 5, sz.Width + 7, sz.Height + 2);
                            using (var path = Gfx.Rounded(tag.X, tag.Y, tag.Width, tag.Height, 4)) using (var fill = new SolidBrush(Theme.Sky)) g.FillPath(fill, path);
                            using (var ink = new SolidBrush(Theme.Navy))
                            using (var mid = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                                g.DrawString("Trial", f, ink, tag, mid);
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Write("welcome: sample picture " + key + " failed: " + ex.Message); }
            _pictures.Add(bmp);
            return new PictureBox { Bounds = r, Image = bmp, BackColor = Color.Black };
        }

        private static void DrawLock(Graphics g, Rectangle c)
        {
            // a small padlock, drawn (no icon font needed)
            float cx = c.X + c.Width / 2f, cy = c.Y + c.Height / 2f;
            using (var pen = new Pen(Color.White, 2f)) g.DrawArc(pen, cx - 4.5f, cy - 9f, 9f, 10f, 180, 180);
            using (var body = new SolidBrush(Color.White)) g.FillRectangle(body, cx - 6.5f, cy - 3f, 13f, 10f);
            using (var hole = new SolidBrush(Theme.Navy)) g.FillEllipse(hole, cx - 1.5f, cy, 3f, 3f);
        }
    }
}
