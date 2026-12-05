// Layout Editor window: File / Box A / Box B / Box C / Tools / Help, with a live preview.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ShaferWare.SysDash
{
    internal sealed class EditorForm : Form
    {
        private readonly TrayContext _tray;
        private Settings _cfg;
        private DashLayout _layout;
        private string _path;          // null = never saved
        private bool _dirty;
        private readonly PictureBox _pic;
        private readonly ToolStripStatusLabel _statusEdit, _statusScreen;
        private readonly Timer _timer;

        public EditorForm(TrayContext tray)
        {
            _tray = tray;
            _cfg = Settings.Load();
            _layout = (Live.Active ?? DashLayout.Default(_cfg)).Clone();
            _path = Live.ActivePath;

            Text = "SysDash Layout Editor";
            ShaferWare.LabDashboard.Theme.Track(this, false);   // ShaferWare icon, follows the Windows theme
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Color.FromArgb(30, 33, 38);
            AutoScaleMode = AutoScaleMode.None;

            var menu = new MenuStrip();
            menu.Items.Add(BuildFileMenu());
            menu.Items.Add(BuildPanelMenu("Box &A", () => _layout.A, b => _layout.A = b, Keys.Control | Keys.D1));
            menu.Items.Add(BuildPanelMenu("Box &B", () => _layout.B, b => _layout.B = b, Keys.Control | Keys.D2));
            menu.Items.Add(BuildStripMenu());
            menu.Items.Add(BuildToolsMenu());
            menu.Items.Add(BuildHelpMenu());
            MainMenuStrip = menu;

            _pic = new PictureBox
            {
                Location = new Point(16, menu.PreferredSize.Height + 16),
                Size = new Size(800, 480),
                BackColor = Color.Black,
                Cursor = Cursors.Hand
            };
            _pic.MouseClick += OnPreviewClick;
            var tip = new ToolTip();
            tip.SetToolTip(_pic, "Click a box to change what it shows");

            var status = new StatusStrip { SizingGrip = false };
            _statusEdit = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            _statusScreen = new ToolStripStatusLabel { TextAlign = ContentAlignment.MiddleRight };
            status.Items.Add(_statusEdit);
            status.Items.Add(_statusScreen);

            Controls.Add(_pic);
            Controls.Add(menu);
            Controls.Add(status);
            ClientSize = new Size(832, menu.PreferredSize.Height + 16 + 480 + 24 + status.PreferredSize.Height);

            _timer = new Timer { Interval = 1000 };
            _timer.Tick += (s, e) => RefreshPreview();
            _timer.Start();
            RefreshAll();

            // test hook: SYSDASH_TEST_DIALOG=A|B|C opens that box dialog once the window is up
            var test = Environment.GetEnvironmentVariable("SYSDASH_TEST_DIALOG");
            if (!string.IsNullOrEmpty(test))
                Shown += (s, e) => BeginInvoke(new Action(() =>
                {
                    if (test == "C") EditStrip();
                    else EditPanel("Box " + test, () => test == "B" ? _layout.B : _layout.A, b => { if (test == "B") _layout.B = b; else _layout.A = b; });
                }));
        }

        // ------------------------------------------------------------ menus
        private ToolStripMenuItem BuildFileMenu()
        {
            var m = new ToolStripMenuItem("&File");
            m.DropDownItems.Add(Item("&New", Keys.Control | Keys.N, (s, e) => FileNew()));
            m.DropDownItems.Add(Item("&Open...", Keys.Control | Keys.O, (s, e) => FileOpen()));
            m.DropDownItems.Add(Item("&Save", Keys.Control | Keys.S, (s, e) => FileSave()));
            m.DropDownItems.Add(Item("Save &As...", Keys.Control | Keys.Shift | Keys.S, (s, e) => FileSaveAs()));
            m.DropDownItems.Add(new ToolStripSeparator());
            m.DropDownItems.Add(Item("Apply to &Screen", Keys.F5, (s, e) => ApplyToScreen()));
            m.DropDownItems.Add(Item("&Revert to Screen Layout", Keys.None, (s, e) => Revert()));
            m.DropDownItems.Add(new ToolStripSeparator());
            m.DropDownItems.Add(Item("&Close Editor", Keys.None, (s, e) => Close()));
            return m;
        }

        private ToolStripMenuItem BuildPanelMenu(string name, Func<PanelBox> get, Action<PanelBox> set, Keys key)
        {
            string plain = name.Replace("&", "");
            var m = new ToolStripMenuItem(name);
            m.DropDownItems.Add(Item("&Edit " + plain + "...", key, (s, e) => EditPanel(plain, get, set)));
            m.DropDownItems.Add(new ToolStripSeparator());
            m.DropDownItems.Add(Item("Use &CPU preset", Keys.None, (s, e) => { set(PanelBox.PresetCpu()); Changed(); }));
            m.DropDownItems.Add(Item("Use &GPU preset", Keys.None, (s, e) => { set(PanelBox.PresetGpu()); Changed(); }));
            m.DropDownItems.Add(Item("Use &Memory preset", Keys.None, (s, e) => { set(PanelBox.PresetMemory()); Changed(); }));
            m.DropDownItems.Add(Item("Use C&locks preset", Keys.None, (s, e) => { set(PanelBox.PresetClocks()); Changed(); }));
            m.DropDownItems.Add(new ToolStripSeparator());
            m.DropDownItems.Add(Item("Clea&r " + plain, Keys.None, (s, e) => { set(new PanelBox()); Changed(); }));
            return m;
        }

        private ToolStripMenuItem BuildStripMenu()
        {
            var m = new ToolStripMenuItem("Box &C");
            m.DropDownItems.Add(Item("&Edit Box C...", Keys.Control | Keys.D3, (s, e) => EditStrip()));
            m.DropDownItems.Add(new ToolStripSeparator());
            m.DropDownItems.Add(Item("Use &Cooling preset (fans + RAM)", Keys.None, (s, e) => { _layout.C = StripBox.PresetCooling(_cfg); Changed(); }));
            m.DropDownItems.Add(Item("Use &System preset (loads + power)", Keys.None, (s, e) => { _layout.C = StripBox.PresetSystem(); Changed(); }));
            m.DropDownItems.Add(new ToolStripSeparator());
            m.DropDownItems.Add(Item("Clea&r Box C", Keys.None, (s, e) => { _layout.C = new StripBox { Title = "" }; Changed(); }));
            return m;
        }

        private ToolStripMenuItem BuildToolsMenu()
        {
            var m = new ToolStripMenuItem("&Tools");
            m.DropDownItems.Add(Item("&Header Text...", Keys.Control | Keys.H, (s, e) => EditHeader()));
            m.DropDownItems.Add(new ToolStripSeparator());
            m.DropDownItems.Add(Item("Screen && &Limit Settings (settings.ini)...", Keys.None, (s, e) => Program.OpenInNotepad(Settings.FilePath)));
            m.DropDownItems.Add(Item("Reload Settings", Keys.None, (s, e) => { _cfg = Settings.Load(); if (_tray != null) _tray.RequestReload(); RefreshPreview(); }));
            m.DropDownItems.Add(Item("Open &Layouts Folder", Keys.None, (s, e) =>
            {
                Directory.CreateDirectory(Program.LayoutDir);
                try { Process.Start("explorer.exe", "\"" + Program.LayoutDir + "\""); } catch { }
            }));
            return m;
        }

        private ToolStripMenuItem BuildHelpMenu()
        {
            var m = new ToolStripMenuItem("&Help");
            m.DropDownItems.Add(Item("&How to use", Keys.F1, (s, e) => MessageBox.Show(this,
                "Box A and Box B are the two large panels; Box C is the bottom strip.\n\n" +
                "Click a box in the preview (or use the Box menus) to choose what it shows. " +
                "Any sensor LibreHardwareMonitor can see is available, not just the built-ins.\n\n" +
                "File > Save keeps the layout in a .sdlayout file. File > Apply to Screen (F5) " +
                "puts it on the VoCore screen and makes it the layout used at startup.\n\n" +
                "The preview uses live sensor values once the screen app is running.",
                "How to use", MessageBoxButtons.OK, MessageBoxIcon.Information)));
            m.DropDownItems.Add(Item("&About", Keys.None, (s, e) => MessageBox.Show(this,
                Program.AppName + " " + Program.Version + "\n\nPC stats on a VoCore USB screen.\nSensors: LibreHardwareMonitorLib (MPL 2.0)\nUSB: libusb (LGPL 2.1)",
                "About", MessageBoxButtons.OK, MessageBoxIcon.Information)));
            return m;
        }

        private static ToolStripMenuItem Item(string text, Keys keys, EventHandler click)
        {
            var i = new ToolStripMenuItem(text, null, click);
            if (keys != Keys.None) i.ShortcutKeys = keys;
            return i;
        }

        // ------------------------------------------------------------ file commands
        private bool ConfirmDiscard()
        {
            if (!_dirty) return true;
            var r = MessageBox.Show(this, "Save changes to " + DisplayName + "?", "SysDash Layout Editor",
                                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return false;
            if (r == DialogResult.Yes) return FileSave();
            return true;
        }

        private void FileNew()
        {
            if (!ConfirmDiscard()) return;
            _layout = DashLayout.Default(_cfg);
            _path = null;
            _dirty = true;
            RefreshAll();
        }

        private void FileOpen()
        {
            if (!ConfirmDiscard()) return;
            Directory.CreateDirectory(Program.LayoutDir);
            using (var dlg = new OpenFileDialog { Filter = LayoutFile.Filter, InitialDirectory = Program.LayoutDir })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    _layout = LayoutFile.Load(dlg.FileName);
                    _path = dlg.FileName;
                    _dirty = false;
                    RefreshAll();
                }
                catch (Exception ex) { MessageBox.Show(this, "Could not open layout:\n" + ex.Message, "Open", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
        }

        private bool FileSave()
        {
            if (_path == null) return FileSaveAs();
            try
            {
                LayoutFile.Save(_layout, _path);
                _dirty = false;
                // saving the layout that is on the screen updates the screen too
                if (SamePath(_path, Live.ActivePath)) { Live.Active = _layout.Clone(); if (_tray != null) _tray.Kick(); }
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not save layout:\n" + ex.Message, "Save", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private bool FileSaveAs()
        {
            Directory.CreateDirectory(Program.LayoutDir);
            using (var dlg = new SaveFileDialog
            {
                Filter = LayoutFile.Filter, InitialDirectory = Program.LayoutDir, DefaultExt = "sdlayout", AddExtension = true,
                FileName = _path != null ? Path.GetFileName(_path) : "My Layout" + LayoutFile.Ext
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return false;
                _path = dlg.FileName;
                return FileSave();
            }
        }

        private void ApplyToScreen()
        {
            if ((_dirty || _path == null) && !FileSave()) return;
            Live.Active = _layout.Clone();
            Live.ActivePath = _path;
            try { Settings.SetValue("layout", RelativeToApp(_path)); }
            catch (Exception ex) { Log.Write("could not update settings.ini: " + ex.Message); }
            if (_tray != null) _tray.Kick();
            Log.Write("layout applied: " + _path);
            RefreshAll();
        }

        private void Revert()
        {
            if (!ConfirmDiscard()) return;
            _layout = (Live.Active ?? DashLayout.Default(_cfg)).Clone();
            _path = Live.ActivePath;
            _dirty = false;
            RefreshAll();
        }

        private static string RelativeToApp(string path)
        {
            var full = Path.GetFullPath(path);
            var dir = Path.GetFullPath(Program.Dir);
            return full.StartsWith(dir, StringComparison.OrdinalIgnoreCase) ? full.Substring(dir.Length).TrimStart('\\') : full;
        }

        private static bool SamePath(string a, string b)
        {
            if (a == null || b == null) return false;
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        // ------------------------------------------------------------ box commands
        private void EditPanel(string name, Func<PanelBox> get, Action<PanelBox> set)
        {
            var result = BoxDialog.EditPanel(this, name, get(), Metrics.Choices(Live.Latest));
            if (result != null) { set(result); Changed(); }
        }

        private void EditStrip()
        {
            var result = BoxDialog.EditStrip(this, _layout.C, Metrics.Choices(Live.Latest));
            if (result != null) { _layout.C = result; Changed(); }
        }

        private void EditHeader()
        {
            var v = Prompt.Ask(this, "Header Text", "Text shown at the top right of the screen (your name, company or PC name):", _layout.Header);
            if (v != null) { _layout.Header = v; Changed(); }
        }

        private void OnPreviewClick(object sender, MouseEventArgs e)
        {
            if (e.Y < 44) EditHeader();
            else if (e.Y < 356) { if (e.X < 400) EditPanel("Box A", () => _layout.A, b => _layout.A = b); else EditPanel("Box B", () => _layout.B, b => _layout.B = b); }
            else EditStrip();
        }

        // ------------------------------------------------------------ display
        private void Changed()
        {
            _dirty = true;
            RefreshAll();
        }

        private string DisplayName { get { return _path == null ? "Untitled" : Path.GetFileNameWithoutExtension(_path); } }

        private void RefreshAll()
        {
            Text = "SysDash Layout Editor - " + DisplayName + (_dirty ? " *" : "");
            bool onScreen = !_dirty && SamePath(_path, Live.ActivePath);
            _statusEdit.Text = "Editing: " + (_path != null ? Path.GetFileName(_path) : "(not saved yet)") + (onScreen ? "   (this is on the screen)" : "");
            _statusScreen.Text = "On screen: " + (Live.ActivePath != null ? Path.GetFileNameWithoutExtension(Live.ActivePath) : "-");
            RefreshPreview();
        }

        private string _lastPreviewErr;

        private void RefreshPreview()
        {
            try
            {
                var cfg = Settings.Load();
                cfg.Width = 800; cfg.Height = 480;
                var set = Live.Latest;
                if (set == null || !set.Ok) set = SensorSet.Sample();
                Bitmap bmp;
                using (var frame = Renderer.Render(set, _layout, cfg, DateTime.Now))
                    bmp = new Bitmap(frame);   // 32-bit copy for on-screen display
                var old = _pic.Image;
                _pic.Image = bmp;
                if (old != null) old.Dispose();
                _lastPreviewErr = null;
            }
            catch (Exception ex)
            {
                if (ex.Message != _lastPreviewErr) { Log.Write("preview error: " + ex); _lastPreviewErr = ex.Message; }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!ConfirmDiscard()) { e.Cancel = true; return; }
            _timer.Stop();
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Dispose();
            if (_pic.Image != null) _pic.Image.Dispose();
            base.OnFormClosed(e);
        }
    }

    // ================================================================ box settings dialog
    internal sealed class BoxDialog : Form
    {
        private sealed class Choice
        {
            public string Key, Text, DefaultLabel;
            public override string ToString() { return Text; }
        }

        private sealed class Row
        {
            public TextBox Label;
            public ComboBox Metric;
            public string LastDefault = "";
        }

        private readonly TableLayoutPanel _grid;
        private readonly List<Choice> _choices;
        private TextBox _title;
        private int _row;

        private BoxDialog(string caption, List<MetricDef> defs)
        {
            Text = caption;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Segoe UI", 9f);

            _choices = new List<Choice> { new Choice { Key = Metrics.None, Text = "(empty)", DefaultLabel = "" } };
            foreach (var d in defs) _choices.Add(new Choice { Key = d.Key, Text = d.Display, DefaultLabel = d.Label });

            _grid = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, Location = new Point(12, 12) };
            _grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 420));
            AddCells(new Label { Text = "", AutoSize = true },
                     new Label { Text = "Label (blank = default)", AutoSize = true, ForeColor = SystemColors.GrayText },
                     new Label { Text = "Shows", AutoSize = true, ForeColor = SystemColors.GrayText });
        }

        private void AddCells(Control a, Control b, Control c)
        {
            _grid.RowCount = _row + 1;
            _grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if (a != null) { a.Anchor = AnchorStyles.Left; _grid.Controls.Add(a, 0, _row); }
            if (b != null) _grid.Controls.Add(b, 1, _row);
            if (c != null) _grid.Controls.Add(c, 2, _row);
            _row++;
        }

        private void AddTitle(string text, string hint)
        {
            _title = new TextBox { Text = text, Width = 160, Margin = new Padding(3, 3, 3, 8) };
            AddCells(new Label { Text = "Box title", AutoSize = true },
                     _title,
                     new Label { Text = hint, AutoSize = true, ForeColor = SystemColors.GrayText, Anchor = AnchorStyles.Left });
        }

        private Row AddSlot(string caption, Slot slot, bool withLabel = true)
        {
            var r = new Row
            {
                Label = new TextBox { Text = slot.Label, Width = 160, Enabled = withLabel },
                Metric = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 410, DropDownWidth = 560, MaxDropDownItems = 25 }
            };
            r.Metric.Items.AddRange(_choices.Cast<object>().ToArray());
            var sel = _choices.FirstOrDefault(c => string.Equals(c.Key, slot.Metric, StringComparison.OrdinalIgnoreCase));
            if (sel == null)
            {
                sel = new Choice { Key = slot.Metric, Text = "Sensor · " + slot.Metric + " (not detected right now)", DefaultLabel = "" };
                r.Metric.Items.Add(sel);
            }
            r.Metric.SelectedItem = sel;
            r.LastDefault = sel.DefaultLabel;
            if (withLabel && string.IsNullOrEmpty(slot.Label) && sel.Key != Metrics.None) r.Label.Text = sel.DefaultLabel;
            r.Metric.SelectedIndexChanged += (s, e) =>
            {
                var c = (Choice)r.Metric.SelectedItem;
                // follow the new metric's label unless the user typed their own
                if (withLabel && (r.Label.Text.Length == 0 || r.Label.Text == r.LastDefault)) r.Label.Text = c.DefaultLabel;
                r.LastDefault = c.DefaultLabel;
            };
            AddCells(new Label { Text = caption, AutoSize = true }, r.Label, r.Metric);
            return r;
        }

        private static Slot ToSlot(Row r)
        {
            var c = (Choice)r.Metric.SelectedItem;
            string label = r.Label.Enabled ? r.Label.Text.Trim() : "";
            if (label == c.DefaultLabel) label = "";        // keep files tidy: default label stored as blank
            return new Slot(c.Key, label);
        }

        private bool Finish(IWin32Window owner)
        {
            Controls.Add(_grid);
            var size = _grid.GetPreferredSize(Size.Empty);
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Size = new Size(90, 28) };
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Size = new Size(90, 28) };
            int w = Math.Max(size.Width + 24, 420);
            int by = 12 + size.Height + 12;
            cancel.Location = new Point(w - 12 - 90, by);
            ok.Location = new Point(w - 12 - 90 - 8 - 90, by);
            Controls.Add(ok);
            Controls.Add(cancel);
            AcceptButton = ok; CancelButton = cancel;
            ClientSize = new Size(w, by + 28 + 12);
            return ShowDialog(owner) == DialogResult.OK;
        }

        public static PanelBox EditPanel(IWin32Window owner, string name, PanelBox box, List<MetricDef> defs)
        {
            using (var d = new BoxDialog("Edit " + name, defs))
            {
                d.AddTitle(box.Title, "\"auto\" = CPU / GPU name from the main value");
                var big = d.AddSlot("Main value (large)", box.Big, false);
                var side = d.AddSlot("Side value", box.Side);
                var rows = new Row[3];
                for (int i = 0; i < 3; i++) rows[i] = d.AddSlot("Bar row " + (i + 1), box.Rows[i]);
                if (!d.Finish(owner)) return null;
                return new PanelBox
                {
                    Title = d._title.Text.Trim().Length == 0 ? "auto" : d._title.Text.Trim(),
                    Big = ToSlot(big), Side = ToSlot(side),
                    Rows = new[] { ToSlot(rows[0]), ToSlot(rows[1]), ToSlot(rows[2]) }
                };
            }
        }

        public static StripBox EditStrip(IWin32Window owner, StripBox box, List<MetricDef> defs)
        {
            using (var d = new BoxDialog("Edit Box C (bottom strip)", defs))
            {
                d.AddTitle(box.Title, "Small heading above the tiles (may be blank)");
                var tiles = new Row[StripBox.MaxTiles];
                for (int i = 0; i < StripBox.MaxTiles; i++) tiles[i] = d.AddSlot("Tile " + (i + 1), box.Tiles[i]);
                if (!d.Finish(owner)) return null;
                var result = new StripBox { Title = d._title.Text.Trim() };
                for (int i = 0; i < StripBox.MaxTiles; i++) result.Tiles[i] = ToSlot(tiles[i]);
                return result;
            }
        }
    }

    // ================================================================ one-line text prompt
    internal static class Prompt
    {
        public static string Ask(IWin32Window owner, string title, string text, string value)
        {
            using (var f = new Form
            {
                Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(420, 120),
                Font = new Font("Segoe UI", 9f)
            })
            {
                var lbl = new Label { Text = text, Location = new Point(12, 10), Size = new Size(396, 34) };
                var box = new TextBox { Text = value, Location = new Point(12, 48), Width = 396 };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(236, 82), Width = 82 };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(326, 82), Width = 82 };
                f.Controls.AddRange(new Control[] { lbl, box, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                return f.ShowDialog(owner) == DialogResult.OK ? box.Text.Trim() : null;
            }
        }
    }
}
