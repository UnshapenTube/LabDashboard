// The Settings window (tray > "Settings...", or right-click the floating window): a list of screens on the left,
// the selected page on the right, Save / Cancel at the bottom. Save changes only the keys you edited in
// settings.ini, then reloads like tray > "Reload settings". Design: docs\Plan-of-Procedure.md, "Step 1.2 design".

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Windows.Forms;
using Sys = ShaferWare.SysDash;
using Common = ShaferWare.Common;

namespace ShaferWare.LabDashboard
{
    internal sealed class SettingsForm : Form
    {
        // ---- look (same dark colours as the Layout Editors)
        // colors come from the current look (light or dark, following Windows); see Theme.cs
        private static Color Bg { get { return Theme.P.Bg; } }
        private static Color ListBg { get { return Theme.P.ListBg; } }
        private static Color Text1 { get { return Theme.P.Text; } }
        private static Color Dim { get { return Theme.P.Dim; } }
        private static Color Accent { get { return Theme.P.Accent; } }
        private static Color Good { get { return Theme.P.Good; } }
        private static Color Bad { get { return Theme.P.Bad; } }
        private const int LogoH = 50;   // the wordmark above the list
        private PictureBox _logo;

        // ---- one edited value (the Pro pages fill in a few of these that the free pages never use)
#pragma warning disable 0649
        internal sealed class Field
        {
            public string Page, Section, Key, Label;
            public Control Control;
            public string Initial;                         // as shown when the window opened
            public Func<string> Read;                      // as shown now
            public Func<string, string> ToFile = v => v;   // shown value -> settings.ini value
            public Func<string, string> Check;             // shown value -> problem, or null
            public Action<string> Apply;                   // instead of a settings.ini key (PC header lives in the layout)
            public Func<bool> IsChanged;                   // default: Read() != Initial
            public Action MarkSaved;                       // secrets: show "Saved" after a value was saved outside Save
            public Action Committed;                       // secrets: after Save wrote this field and the window stays open
            public bool Changed { get { return IsChanged != null ? IsChanged() : Read() != Initial; } }
        }
#pragma warning restore 0649

        private static readonly string[] ScreenKeys = { "pc", "dns", "netdata", "unifi", "web", "safechain" };
        private static readonly Dictionary<string, string> ListName = new Dictionary<string, string>
            { { "pc", "PC stats" }, { "dns", "DNS" }, { "netdata", "Server" }, { "unifi", "Network" }, { "web", "Website" }, { "safechain", "Safe Chain" } };
        internal static readonly Dictionary<string, string> PageTitle = new Dictionary<string, string>
            { { "pc", "PC stats" }, { "dns", "DNS (Technitium)" }, { "netdata", "Server (Netdata)" }, { "unifi", "Network (UniFi)" }, { "web", "Website" }, { "safechain", "Safe Chain" },
              { "display", "Display" }, { "license", "License" } };
        private static readonly Dictionary<string, string> WhatItShows = new Dictionary<string, string>
        {
            { "dns", "Queries, blocked share, top clients and answer time from your Technitium DNS server." },
            { "netdata", "CPU, memory, temperature, disk and network of a server running Netdata." },
            { "unifi", "Internet status, latency, clients and devices from your UniFi gateway." },
            { "web", "Your website's status, read from your own stats Worker." },
            { "safechain", "What Aikido Safe Chain blocked on this PC and, if you add one, a server." }
        };
        private const int SeparatorIndex = 6;

        // the License page is the Pro part's: the free-only build has none
        private readonly List<string> _listKeys = Edition.HasPro
            ? new List<string> { "pc", "dns", "netdata", "unifi", "web", "safechain", "-", "display", "license" }
            : new List<string> { "pc", "dns", "netdata", "unifi", "web", "safechain", "-", "display" };
        private readonly IProSettings _pro;   // the Pro screens' boxes and the License page (null in the free-only build)
        private readonly ListBox _list;
        private readonly Panel _host;
        private readonly Dictionary<string, Panel> _pages = new Dictionary<string, Panel>();
        private readonly List<Field> _fields = new List<Field>();
        private readonly Dictionary<string, CheckBox> _show = new Dictionary<string, CheckBox>();
        private readonly List<string> _order = new List<string>();
        private string _initialPages;
        private ListBox _orderList;
        private readonly Dictionary<string, string> _kv;
        private readonly Action _saved, _openLayoutEditor;
        private readonly Font _lockFont;
        private int _lastIndex;
        private ThemedButton _save;
        private Label _hint, _savedNote;
        private System.Windows.Forms.Timer _watch;

        public SettingsForm(Icon icon, Action saved, Action openLayoutEditor)
        {
            _saved = saved; _openLayoutEditor = openLayoutEditor;
            _kv = Common.Ini.ReadSections(IniFile.FilePath);
            _pro = Edition.Pro != null ? Edition.Pro.OpenSettings(this) : null;
            try { var lf = new Font("Segoe MDL2 Assets", 9f); _lockFont = lf.Name == "Segoe MDL2 Assets" ? lf : null; } catch { _lockFont = null; }

            Text = Program.AppName + " Settings";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Bg; ForeColor = Text1;
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(780, 620);

            _list = new ListBox
            {
                Location = new Point(12, 12 + LogoH), Size = new Size(170, 556 - LogoH), BackColor = ListBg, ForeColor = Text1,
                BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 30, IntegralHeight = false
            };
            foreach (var k in _listKeys) _list.Items.Add(k);
            _list.DrawItem += DrawListItem;
            _list.SelectedIndexChanged += (s, e) => ShowSelected();
            // the window comes back to the front while it is on the License page: the same quiet check as opening the page
            Activated += (s, e) => { if (_lastIndex >= 0 && _lastIndex < _listKeys.Count && _listKeys[_lastIndex] == "license" && _pro != null) _pro.LicensePageOpened(); };

            _host = new Panel { Location = new Point(194, 12), Size = new Size(574, 556), BackColor = Bg };
            // ShaferWare wordmark at the top of the list: the light one on light, the dark one on dark
            _logo = new PictureBox { Location = new Point(12, 12), Size = new Size(170, LogoH), BackColor = ListBg, SizeMode = PictureBoxSizeMode.CenterImage, Image = Theme.Wordmark(170) };

            // Save: keep the changes and stay here (only lit when something changed).
            // OK: keep the changes and close.  Cancel: close without saving.
            _save = new ThemedButton { Text = "Save", Location = new Point(524, 580), Size = new Size(76, 28), UseVisualStyleBackColor = true, ForeColor = SystemColors.ControlText, Enabled = false };
            var ok = new ThemedButton { Text = "OK", Location = new Point(608, 580), Size = new Size(76, 28), UseVisualStyleBackColor = true, ForeColor = SystemColors.ControlText };
            var cancel = new ThemedButton { Text = "Cancel", Location = new Point(692, 580), Size = new Size(76, 28), UseVisualStyleBackColor = true, ForeColor = SystemColors.ControlText, DialogResult = DialogResult.Cancel };
            _save.Click += (s, e) => SaveChanges(false);
            ok.Click += (s, e) => SaveChanges(true);
            cancel.Click += (s, e) => Close();
            CancelButton = cancel;
            var tips = new ToolTip();
            tips.SetToolTip(_save, "Keep your changes and stay in this window. Lit only when something changed.");
            tips.SetToolTip(ok, "Keep your changes and close this window.");
            tips.SetToolTip(cancel, "Close this window without saving your changes.");
            _hint = new Label
            {
                Text = "Save keeps your changes and stays here.  OK keeps them and closes.\nCancel closes without saving.",
                Location = new Point(12, 576), Size = new Size(430, 34), ForeColor = Dim, Font = new Font("Segoe UI", 8.25f)
            };
            _savedNote = new Label { Text = "", Location = new Point(444, 586), Size = new Size(76, 18), ForeColor = Good, TextAlign = ContentAlignment.MiddleRight };
            Controls.AddRange(new Control[] { _logo, _list, _host, _hint, _savedNote, _save, ok, cancel });
            ok.Primary = true;
            Theme.Track(this, true, () => { _logo.Image = Theme.Wordmark(170); Log.Write("settings window: now " + (Theme.AppLight ? "light" : "dark")); });
            _watch = new System.Windows.Forms.Timer { Interval = 250 };
            _watch.Tick += (s, e) =>
            {
                bool changed = AnyChange();
                if (_save.Enabled != changed) _save.Enabled = changed;
                if (changed && _savedNote.Text.Length > 0) _savedNote.Text = "";
            };
            _watch.Start();

            var rc = LabDashboardSettings.Load();
            _order.AddRange(rc.Pages);
            _order.AddRange(ScreenKeys.Where(k => !_order.Contains(k)));
            _initialPages = string.Join(", ", rc.Pages);

            foreach (var k in ScreenKeys) { _pages[k] = BuildScreenPage(k, rc); _pageLock[k] = LockState(k); }
            _pages["display"] = BuildDisplayPage();
            if (_pro != null) _pages["license"] = _pro.BuildLicensePage();
            foreach (var p in _pages.Values) { p.Visible = false; _host.Controls.Add(p); }

            _list.SelectedIndex = 0;
        }

        // ------------------------------------------------------------------ left list

        private void DrawListItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            string key = _listKeys[e.Index];
            var g = e.Graphics;
            bool sel = (e.State & DrawItemState.Selected) != 0 && key != "-";
            using (var bg = new SolidBrush(sel ? Theme.P.Sel : ListBg)) g.FillRectangle(bg, e.Bounds);
            if (sel) using (var bar = new SolidBrush(Theme.Orange)) g.FillRectangle(bar, e.Bounds.Left, e.Bounds.Top + 5, 3, e.Bounds.Height - 10);
            if (key == "-")
            {
                using (var pen = new Pen(Theme.P.Line)) g.DrawLine(pen, e.Bounds.Left + 10, e.Bounds.Top + e.Bounds.Height / 2, e.Bounds.Right - 10, e.Bounds.Top + e.Bounds.Height / 2);
                return;
            }
            bool locked = ListName.ContainsKey(key) && !Edition.IsUnlocked(key);
            string name = ListName.ContainsKey(key) ? ListName[key] : PageTitle[key];
            TextRenderer.DrawText(g, name, _list.Font, new Rectangle(e.Bounds.Left + 12, e.Bounds.Top, e.Bounds.Width - 40, e.Bounds.Height),
                sel ? Theme.P.SelText : locked ? Dim : Text1, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            if (!locked && ListName.ContainsKey(key) && !Edition.IsSetUp(key))
            {
                using (var tf = new Font("Segoe UI", 7.5f))
                    TextRenderer.DrawText(g, "Not set up", tf, new Rectangle(e.Bounds.Right - 74, e.Bounds.Top, 70, e.Bounds.Height), sel ? Theme.P.SelText : Dim,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            }
            else if (!locked && ListName.ContainsKey(key) && Edition.IsTrialScreen(key))
            {
                // open because of the Pro trial: a small "Trial" tag where the lock would be
                using (var tf = new Font("Segoe UI", 7.5f, FontStyle.Bold))
                    TextRenderer.DrawText(g, "Trial", tf, new Rectangle(e.Bounds.Right - 44, e.Bounds.Top, 40, e.Bounds.Height), sel ? Theme.P.SelText : Accent,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            }
            if (locked)
            {
                var r = new Rectangle(e.Bounds.Right - 34, e.Bounds.Top, 28, e.Bounds.Height);
                if (_lockFont != null) TextRenderer.DrawText(g, "", _lockFont, r, Dim, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
                else TextRenderer.DrawText(g, "lock", _list.Font, r, Dim, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
            }
        }

        private void ShowSelected()
        {
            int i = _list.SelectedIndex;
            if (i == SeparatorIndex) { _list.SelectedIndex = _lastIndex; return; }
            if (i < 0) return;
            _lastIndex = i;
            string key = _listKeys[i];
            foreach (var kv in _pages) kv.Value.Visible = kv.Key == key;
            if (key == "display") RefreshOrderList();
            if (key == "license" && _pro != null) _pro.LicensePageOpened();
            _list.Invalidate();
        }

        internal void ShowPage(string key) { _list.SelectedIndex = _listKeys.IndexOf(key); }

        /// <summary>From the tray: switch to this page. add = "Add a screen": tick "Show this screen" (and the page's own
        /// on/off box) and put the cursor in the Address box. Nothing is saved until Save or OK; other unsaved changes stay.</summary>
        internal void GoTo(string key, bool add)
        {
            if (!_listKeys.Contains(key)) return;
            ShowPage(key);
            if (!add || !_show.ContainsKey(key)) return;
            if (!Edition.IsUnlocked(key)) { Log.Write("settings window: add a screen: " + key + " is locked, its unlock page is shown"); return; }
            _show[key].Checked = true;
            var on = _fields.FirstOrDefault(f => f.Page == key && f.Key == "enabled");
            if (on != null && on.Control is CheckBox) ((CheckBox)on.Control).Checked = true;
            var addr = _fields.FirstOrDefault(f => f.Page == key && (f.Key == "api_url" || f.Key == "url" || f.Key == "pi_url"));
            if (addr != null && addr.Control != null)
            {
                addr.Control.Select();   // the cursor goes here even when the window is not the front one yet
                var box = addr.Control as TextBox;
                if (box != null) box.Select(box.TextLength, 0);
            }
            Log.Write("settings window: add a screen: " + key + ", \"Show this screen\" ticked" + (addr != null ? ", cursor in " + addr.Label : ""));
        }

        // ------------------------------------------------------------------ page building helpers

        private readonly Dictionary<string, Label> _notSetNote = new Dictionary<string, Label>();

        internal sealed class Builder
        {
            public Panel Panel; public int Y; public bool Locked; public string Page;
            public const int LabelW = 160, CtrlX = 168, CtrlW = 360;
        }

        internal Panel NewPanel() { return new Panel { Location = Point.Empty, Size = _host.Size, AutoScroll = true, BackColor = Bg }; }

        internal Label AddTitle(Builder b, string text)
        {
            var l = new Label { Text = text, Location = new Point(0, b.Y), AutoSize = true, Font = new Font("Segoe UI", 13f, FontStyle.Bold), ForeColor = Text1 };
            b.Panel.Controls.Add(l); b.Y += 38;
            return l;
        }

        internal Label AddNote(Builder b, string text, int height = 20, Color? color = null)
        {
            var l = new Label { Text = text, Location = new Point(0, b.Y), Size = new Size(540, height), ForeColor = color ?? Dim };
            b.Panel.Controls.Add(l); b.Y += height + 6;
            return l;
        }

        internal Label AddRow(Builder b, string label, Control c, string hint = null)
        {
            if (label != null) b.Panel.Controls.Add(new Label { Text = label, Location = new Point(0, b.Y + 4), Size = new Size(Builder.LabelW, 20), ForeColor = b.Locked ? Dim : Text1 });
            c.Location = new Point(label != null ? Builder.CtrlX : 0, b.Y);
            if (c.Width == 100 && !(c is CheckBox)) c.Width = Builder.CtrlW;   // default width
            c.Enabled = !b.Locked;
            b.Panel.Controls.Add(c);
            b.Y += Math.Max(28, c.Height + 6);
            if (hint == null) return null;
            var h = new Label { Text = hint, Location = new Point(Builder.CtrlX, b.Y - 4), Size = new Size(Builder.CtrlW, 18), ForeColor = Dim };
            b.Panel.Controls.Add(h); b.Y += 16;
            return h;
        }

        internal string Raw(string section, string key, string def) { return Common.Ini.Str(_kv, section + "." + key, def); }

        internal Field TextField(Builder b, string section, string key, string label, string def, Func<string, string> check = null, string hint = null)
        {
            var box = new TextBox { Text = Raw(section, key, def) };
            var f = new Field { Page = b.Page, Section = section, Key = key, Label = label, Control = box, Initial = box.Text.Trim(), Read = () => box.Text.Trim(), Check = check };
            AddRow(b, label, box, hint);
            _fields.Add(f);
            return f;
        }

        internal Field Number(Builder b, string section, string key, string label, double def, double min, double max, bool whole, int width = 70, string unit = null)
        {
            string raw = Raw(section, key, def.ToString(CultureInfo.InvariantCulture));
            var box = new TextBox { Text = raw, Width = width };
            var f = new Field { Page = b.Page, Section = section, Key = key, Label = label, Control = box, Initial = raw.Trim(), Read = () => box.Text.Trim() };
            f.Check = v => CheckNumber(PageTitle[f.Page], label, v, min, max, whole);
            AddRow(b, label, box);
            if (unit != null) b.Panel.Controls.Add(new Label { Text = unit, Location = new Point(Builder.CtrlX + width + 6, box.Top + 4), AutoSize = true, ForeColor = Dim });
            _fields.Add(f);
            return f;
        }

        internal Field Bool(Builder b, string section, string key, string label, bool def)
        {
            var cb = new CheckBox { Text = label, Checked = Common.Ini.Bool(_kv, section + "." + key, def), AutoSize = true, ForeColor = Text1 };
            var f = new Field { Page = b.Page, Section = section, Key = key, Label = label, Control = cb, Read = () => cb.Checked ? "yes" : "no" };
            f.Initial = f.Read();
            AddRow(b, null, cb);
            _fields.Add(f);
            return f;
        }

        internal Field Choice(Builder b, string section, string key, string label, string def, string[][] options)
        {
            var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
            var values = options.Select(o => o[0]).ToList();
            foreach (var o in options) combo.Items.Add(o[1]);
            string raw = Raw(section, key, def).ToLowerInvariant();
            int at = values.IndexOf(raw);
            if (at < 0) { values.Add(raw); combo.Items.Add(raw); at = values.Count - 1; }   // keep an unknown value as it is
            combo.SelectedIndex = at;
            var f = new Field { Page = b.Page, Section = section, Key = key, Label = label, Control = combo, Read = () => values[Math.Max(0, combo.SelectedIndex)] };
            f.Initial = f.Read();
            AddRow(b, label, combo);
            _fields.Add(f);
            return f;
        }

        internal void AddTest(Builder b, Func<Func<string>> test, Action<string> after = null)
        {
            var btn = new ThemedButton { Text = "Test", Size = new Size(76, 26), UseVisualStyleBackColor = true, ForeColor = SystemColors.ControlText, Enabled = !b.Locked };
            var result = new Label { Location = new Point(86, b.Y + 5), Size = new Size(460, 20), AutoEllipsis = true, ForeColor = Dim };
            var tip = new ToolTip();
            btn.Location = new Point(0, b.Y);
            btn.Click += (s, e) =>
            {
                Func<string> run;
                try { run = test(); } catch (Exception ex) { result.Text = ex.Message; return; }
                btn.Enabled = false; result.ForeColor = Dim; result.Text = "Testing...";
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    string r;
                    try { r = run(); } catch (Exception ex) { r = "FAILED - " + ex.Message; }
                    try
                    {
                        BeginInvoke(new Action(() =>
                        {
                            btn.Enabled = true; result.Text = r; tip.SetToolTip(result, r);
                            if (after != null) after(r);
                            result.ForeColor = r.StartsWith("Connected") || r.StartsWith("OK") ? Good : r.Contains("FAILED") || r.Contains("can't") || r.Contains("timed out") ? Bad : Text1;
                        }));
                    }
                    catch { }
                });
            };
            b.Panel.Controls.Add(btn); b.Panel.Controls.Add(result);
            b.Y += 34;
        }

        internal void AddGuideLink(Builder b)
        {
            var link = new LinkLabel { Text = "How do I set this up?", Location = new Point(0, b.Y), AutoSize = true, LinkColor = Accent, ActiveLinkColor = Accent, VisitedLinkColor = Accent };
            link.LinkClicked += (s, e) => ShowGuide();
            b.Panel.Controls.Add(link); b.Y += 28;
        }

        internal void ShowGuide() { MessageBox.Show(this, "Guide coming soon.", Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information); }


        /// <summary>A button at the right end of a field's row (the box gets narrower to make room).</summary>
        internal Button RowButton(Builder b, Field f, string text)
        {
            var box = f.Control;
            box.Width = Builder.CtrlW - 92;
            var btn = new ThemedButton { Text = text, Location = new Point(Builder.CtrlX + Builder.CtrlW - 84, box.Top - 1), Size = new Size(84, box.Height + 2),
                                   UseVisualStyleBackColor = true, ForeColor = SystemColors.ControlText, Enabled = !b.Locked };
            b.Panel.Controls.Add(btn);
            return btn;
        }

        // ------------------------------------------------------------------ screen pages

        internal const string LockedNote = "This is a LabDashboard Pro screen. Its settings below are kept and work again when Pro is on.";

        private Panel BuildScreenPage(string key, LabDashboardSettings rc)
        {
            var b = new Builder { Panel = NewPanel(), Locked = !Edition.IsUnlocked(key), Page = key };
            var title = AddTitle(b, PageTitle[key]);
            if (Edition.IsTrialScreen(key))
                b.Panel.Controls.Add(new Label { Text = "Trial", Location = new Point(title.PreferredWidth + 8, title.Top + 9), AutoSize = true, Font = new Font("Segoe UI", 8f, FontStyle.Bold), ForeColor = Accent });

            if (!b.Locked && !Edition.IsSetUp(key)) _notSetNote[key] = AddNote(b, Edition.SetUpNote(key), 20, Text1);

            if (b.Locked)
            {
                var pic = new PictureBox { Location = new Point(0, b.Y), Size = new Size(360, 216), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
                try { pic.Image = SamplePicture.Render(key); } catch (Exception ex) { Log.Write("settings: sample picture for " + key + " failed: " + ex.Message); }
                b.Panel.Controls.Add(pic); b.Y += 224;
                AddNote(b, WhatItShows[key], 20, Text1);
                if (_pro != null)
                {
                    AddNote(b, LockedNote, 20, Text1);
                    var unlock = new ThemedButton { Text = "Unlock with a license key", Location = new Point(0, b.Y), Size = new Size(200, 28), UseVisualStyleBackColor = true, ForeColor = SystemColors.ControlText };
                    unlock.Click += (s, e) => ShowPage("license");
                    b.Panel.Controls.Add(unlock);
                }
                else AddNote(b, Edition.ProOnlyNote, 20, Text1).Font = new Font("Segoe UI", 9f, FontStyle.Bold);   // free-only build
                var buy = new ThemedButton { Text = "Buy Pro", Location = new Point(_pro != null ? 208 : 0, b.Y), Size = new Size(100, 28), UseVisualStyleBackColor = true, ForeColor = SystemColors.ControlText };
                buy.Click += (s, e) => { Log.Write("settings window: Buy Pro (" + key + " page): " + Edition.BuyPage); Program.OpenUrl(Edition.BuyPage); };
                b.Panel.Controls.Add(buy); b.Y += 40;
            }

            var show = new CheckBox { Text = "Show this screen", Checked = rc.Pages.Contains(key), AutoSize = true, ForeColor = Text1 };
            _show[key] = show;
            if (_pro == null && key != Edition.FreeScreen) return b.Panel;   // free-only build: a Pro screen has nothing to set here
            AddRow(b, null, show);
            Number(b, "labdashboard", key + "_seconds", "Seconds on screen", rc.Seconds[key], 0, 3600, true, 70, "s");

            string T = PageTitle[key];
            switch (key)
            {
                case "pc":
                {
                    string header = HeaderOfLayout();
                    var box = new TextBox { Text = header };
                    var f = new Field { Page = key, Label = "Header text", Control = box, Initial = header, Read = () => box.Text.Trim(), Apply = SaveLayoutHeader };
                    AddRow(b, "Header text", box, "Shown at the top of the PC stats screen.");
                    _fields.Add(f);
                    Choice(b, "sysdash", "clock_mode", "Clock mode", "boost", new[] { new[] { "boost", "Boost (average of all cores)" }, new[] { "effective", "Effective (drops low at idle)" } });
                    Number(b, "sysdash", "cpu_temp_cap", "CPU temperature cap", 85, 40, 125, false, 70, "°C");
                    var ed = new ThemedButton { Text = "Open SysDash Layout Editor...", Size = new Size(220, 28), UseVisualStyleBackColor = true, ForeColor = SystemColors.ControlText };
                    ed.Click += (s, e) => { if (_openLayoutEditor != null) _openLayoutEditor(); };
                    AddRow(b, "What the boxes show", ed);
                    break;
                }
                default:
                    if (_pro != null && _pro.BuildFields(b, key)) return b.Panel;   // the Pro part's boxes for this screen
                    break;
            }
            if (key != "pc") AddGuideLink(b);
            return b.Panel;
        }

        // ------------------------------------------------------------------ Display and License

        private Panel BuildDisplayPage()
        {
            var b = new Builder { Panel = NewPanel(), Page = "display" };
            AddTitle(b, "Display");
            AddNote(b, "VoCore screen", 20, Text1);
            Bool(b, "display", "vocore", "Show on the VoCore screen", true);
            Number(b, "labdashboard", "brightness", "Brightness", 255, 0, 255, true, 70, "0-255");
            Bool(b, "labdashboard", "rotate_180", "Rotate 180°", false);
            b.Y += 6;
            AddNote(b, "Floating window", 20, Text1);
            Bool(b, "display", "window", "Show the floating window", false);
            Bool(b, "window", "on_top", "Stay on top", true);
            var opts = new[] { 100, 90, 80, 70, 60, 50, 40, 30 }.Select(p => new[] { p.ToString(CultureInfo.InvariantCulture), p == 100 ? "Solid (100%)" : "See-through " + p + "%" }).ToArray();
            var op = Choice(b, "window", "opacity", "See-through", "100", opts);
            Bool(b, "window", "click_through", "Click-through (clicks go to what's behind)", false);
            b.Y += 6;
            AddNote(b, "Screens", 20, Text1);
            _orderList = new ListBox { Size = new Size(220, 112), BackColor = ListBg, ForeColor = Text1, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false };
            Theme.BrandList(_orderList);
            var up = new ThemedButton { Text = "Move up", Size = new Size(90, 26), UseVisualStyleBackColor = true, ForeColor = SystemColors.ControlText };
            var down = new ThemedButton { Text = "Move down", Size = new Size(90, 26), UseVisualStyleBackColor = true, ForeColor = SystemColors.ControlText };
            up.Click += (s, e) => MoveScreen(-1);
            down.Click += (s, e) => MoveScreen(1);
            b.Panel.Controls.Add(new Label { Text = "Screen order", Location = new Point(0, b.Y + 4), Size = new Size(Builder.LabelW, 20), ForeColor = Text1 });
            _orderList.Location = new Point(Builder.CtrlX, b.Y);
            up.Location = new Point(Builder.CtrlX + 228, b.Y);
            down.Location = new Point(Builder.CtrlX + 228, b.Y + 32);
            b.Panel.Controls.AddRange(new Control[] { _orderList, up, down });
            b.Y += 120;
            Choice(b, "labdashboard", "transition", "Transition", "slide", new[] { new[] { "slide", "Slide" }, new[] { "fade", "Fade" }, new[] { "none", "None" } });
            RefreshOrderList();
            return b.Panel;
        }

        private void RefreshOrderList()
        {
            if (_orderList == null) return;
            var sel = _orderList.SelectedIndex;
            _orderList.Items.Clear();
            foreach (var k in _order)
                _orderList.Items.Add(ListName[k] + (_show[k].Checked ? "" : "  (hidden)") + (Edition.IsUnlocked(k) ? "" : "  (locked)"));
            if (sel >= 0 && sel < _orderList.Items.Count) _orderList.SelectedIndex = sel;
        }

        private void MoveScreen(int dir)
        {
            int i = _orderList.SelectedIndex, j = i + dir;
            if (i < 0 || j < 0 || j >= _order.Count) return;
            var t = _order[i]; _order[i] = _order[j]; _order[j] = t;
            RefreshOrderList();
            _orderList.SelectedIndex = j;
        }

        // ---- locks. The License page (the Pro part's) calls RelockPages after the license changed.
        private readonly Dictionary<string, string> _pageLock = new Dictionary<string, string>();
        private static string LockState(string key) { return !Edition.IsUnlocked(key) ? "locked" : Edition.IsTrialScreen(key) ? "trial" : "open"; }

        /// <summary>For the Pro pages: one more value that Save looks after.</summary>
        internal void AddField(Field f) { _fields.Add(f); }
        /// <summary>For the Pro pages: something was saved outside Save; the running screens reload.</summary>
        internal void RunSaved() { if (_saved != null) _saved(); }

        /// <summary>After the license changed: the screens that became locked or unlocked get their page built again
        /// (a locked page has nothing to lose), and the list's locks and "Trial" tags are redrawn.</summary>
        internal void RelockPages()
        {
            LabDashboardSettings rc = null;
            foreach (var k in ScreenKeys)
            {
                string now = LockState(k), was = _pageLock[k];
                if (now == was) continue;
                _pageLock[k] = now;
                if (rc == null) rc = LabDashboardSettings.Load();
                bool shown = _show[k].Checked;
                var oldPage = _pages[k];
                _fields.RemoveAll(f => f.Page == k);
                _notSetNote.Remove(k);
                var page = BuildScreenPage(k, rc);
                _show[k].Checked = shown;
                page.Visible = oldPage.Visible;
                _host.Controls.Add(page);
                _pages[k] = page;
                _host.Controls.Remove(oldPage);
                oldPage.Dispose();
            }
            RefreshOrderList();
            _list.Invalidate();
        }

        // ------------------------------------------------------------------ PC header (kept in the SysDash layout file)

        private static string LayoutPath()
        {
            if (!string.IsNullOrEmpty(Sys.Live.ActivePath)) return Sys.Live.ActivePath;
            var l = Sys.LayoutFile.LoadActiveOrDefault(Sys.Settings.Load());
            return Sys.Live.ActivePath;
        }

        private static string HeaderOfLayout()
        {
            try { var p = LayoutPath(); return p != null && File.Exists(p) ? Sys.LayoutFile.Load(p).Header : (Sys.Live.Active != null ? Sys.Live.Active.Header : ""); }
            catch { return Sys.Live.Active != null ? Sys.Live.Active.Header : ""; }
        }

        private static void SaveLayoutHeader(string header)
        {
            var p = LayoutPath();
            if (p == null) throw new Exception("no SysDash layout file found");
            var l = File.Exists(p) ? Sys.LayoutFile.Load(p) : (Sys.Live.Active ?? Sys.DashLayout.Default(Sys.Settings.Load())).Clone();
            l.Header = header;
            Sys.LayoutFile.Save(l, p);
        }

        // ------------------------------------------------------------------ checks

        internal static string CheckNumber(string page, string label, string v, double min, double max, bool whole)
        {
            double d;
            if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d) || d < min || d > max || (whole && d != Math.Floor(d)))
                return page + ": " + label + " must be a " + (whole ? "whole " : "") + "number from " + min.ToString(CultureInfo.InvariantCulture) + " to " + max.ToString(CultureInfo.InvariantCulture) + " (it says \"" + v + "\").";
            return null;
        }

        internal static string CheckUrl(string page, string label, string v, bool blankOk, bool schemeOptional, string example, bool httpsOnly = false)
        {
            if (v.Length == 0) return blankOk ? null : page + ": " + label + " is empty. Enter an address like " + example + ".";
            string u = schemeOptional && !v.Contains("://") ? "https://" + v : httpsOnly && !v.Contains("://") ? "https://" + v : v;
            Uri uri;
            bool ok = Uri.TryCreate(u, UriKind.Absolute, out uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && uri.Host.Length > 0 && !v.Contains(" ");
            if (!ok) return page + ": " + label + " isn't a web address. It should look like " + example + ".";
            if (httpsOnly && uri.Scheme != Uri.UriSchemeHttps) return page + ": " + label + " must start with https:// (the token is never sent unencrypted).";
            return null;
        }

        internal static string CheckHost(string page, string label, string v)
        {
            if (v.Length == 0) return null;
            IPAddress ip;
            if (IPAddress.TryParse(v, out ip)) return null;
            if (v.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '.') && !v.StartsWith(".") && !v.StartsWith("-")) return null;
            return page + ": " + label + " must be an IP address or a host name, like 192.168.1.10.";
        }

        // ------------------------------------------------------------------ save

        private string PagesNow() { return string.Join(", ", _order.Where(k => _show[k].Checked)); }

        /// <summary>True when anything in the window differs from what is saved.</summary>
        private bool AnyChange()
        {
            try { return PagesNow() != _initialPages || _fields.Any(f => f.Changed); } catch { return true; }
        }

        private void SaveAndClose() { SaveChanges(true); }

        /// <summary>Save (stay open) and OK (close): check, write only the changed keys, reload.</summary>
        private void SaveChanges(bool close)
        {
            var problems = new List<KeyValuePair<string, string>>();
            foreach (var f in _fields)
                if (f.Changed && f.Check != null)
                {
                    var p = f.Check(f.Read());
                    if (p != null) problems.Add(new KeyValuePair<string, string>(f.Page, p));
                }
            var newPages = _order.Where(k => _show[k].Checked).ToList();
            if (newPages.Count == 0) problems.Add(new KeyValuePair<string, string>("pc", "Turn on \"Show this screen\" for at least one screen."));
            if (problems.Count > 0)
            {
                ShowPage(problems[0].Key);
                MessageBox.Show(this, "Nothing was saved yet. Please fix:\n\n" + string.Join("\n", problems.Select(p => "- " + p.Value)), Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                var ed = IniEditor.Load(IniFile.FilePath);
                string pagesValue = string.Join(", ", newPages);
                if (pagesValue != _initialPages) ed.Set("labdashboard", "pages", pagesValue);
                foreach (var f in _fields)
                    if (f.Changed && f.Section != null) ed.Set(f.Section, f.Key, f.ToFile(f.Read()));
                var applied = new List<string>();
                foreach (var f in _fields)
                    if (f.Changed && f.Apply != null) { f.Apply(f.Read()); applied.Add("layout header"); }
                if (ed.Changed.Count > 0) ed.Save(IniFile.FilePath);
                var all = ed.Changed.Concat(applied).ToList();
                Log.Write("settings window: saved " + (all.Count == 0 ? "nothing (no changes)" : string.Join(", ", all)));
            }
            catch (Exception ex)
            {
                Log.Write("settings window: save failed: " + ex.Message);
                MessageBox.Show(this, "Couldn't save settings.ini:\n\n" + ex.Message, Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (_saved != null) _saved();
            if (close) { Close(); return; }
            // staying open: what is shown is now what is saved
            foreach (var f in _fields)
            {
                if (!f.Changed) continue;
                if (f.Committed != null) f.Committed(); else f.Initial = f.Read();
            }
            _initialPages = PagesNow();
            foreach (var n in _notSetNote) { n.Value.Visible = !Edition.IsSetUp(n.Key); if (n.Value.Visible) n.Value.Text = Edition.SetUpNote(n.Key); }   // a real address was just saved; the note says what is still missing
            _list.Invalidate();
            _save.Enabled = false;
            _savedNote.Text = "Saved.";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _watch != null) _watch.Dispose();
            if (disposing && _lockFont != null) _lockFont.Dispose();
            base.Dispose(disposing);
        }
    }
}
