// Tray icon + the background worker that reads sensors and drives the screen.

using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace ShaferWare.SysDash
{
    internal sealed class TrayContext : ApplicationContext
    {
        private readonly NotifyIcon _icon;
        private readonly Thread _worker;
        private volatile bool _stop, _reloadRequested, _listRequested, _paused, _stopped;
        private readonly ManualResetEvent _wake = new ManualResetEvent(false);
        private EditorForm _editor;

        public TrayContext(bool openEditor)
        {
            var menu = new ContextMenuStrip();
            var editItem = menu.Items.Add("Layout Editor...", null, (s, e) => ShowEditor());
            editItem.Font = new Font(editItem.Font, FontStyle.Bold);
            menu.Items.Add("Screen && limit settings...", null, (s, e) => Program.OpenInNotepad(Settings.FilePath));
            menu.Items.Add("Reload settings", null, (s, e) => RequestReload());
            menu.Items.Add("List sensors", null, (s, e) => { _listRequested = true; _wake.Set(); });
            menu.Items.Add("Open log", null, (s, e) => Program.OpenInNotepad(Path.Combine(Program.Dir, "sysdash.log")));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, (s, e) => Quit());

            _icon = new NotifyIcon { Icon = MakeIcon(), Text = Program.AppName, ContextMenuStrip = menu, Visible = true };
            _icon.DoubleClick += (s, e) => ShowEditor();

            _worker = new Thread(Loop) { IsBackground = true, Name = "SysDash worker" };
            _worker.Start();

            Microsoft.Win32.SystemEvents.SessionEnding += (s, e) => { Log.Write("Windows is shutting down / logging off"); StopWorker(); };
            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
            Application.ApplicationExit += (s, e) => StopWorker();

            if (openEditor) ShowEditor();
        }

        public void RequestReload()
        {
            _reloadRequested = true;
            _wake.Set();
        }

        /// <summary>Called by the editor after "Apply to Screen": redraw right away.</summary>
        public void Kick() { _wake.Set(); }

        private void ShowEditor()
        {
            if (_editor == null || _editor.IsDisposed)
            {
                _editor = new EditorForm(this);
                _editor.Show();
            }
            if (_editor.WindowState == FormWindowState.Minimized) _editor.WindowState = FormWindowState.Normal;
            _editor.Activate();
        }

        private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
            {
                Log.Write("PC going to sleep - blanking screen");
                _paused = true;
                _wake.Set();
                Thread.Sleep(1500);
            }
            else if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            {
                Log.Write("PC resumed");
                _paused = false;
                _wake.Set();
            }
        }

        private void StopWorker()
        {
            if (_stopped) return;
            _stopped = true;
            _stop = true;
            _wake.Set();
            _worker.Join(4000);
        }

        private void Quit()
        {
            if (_editor != null && !_editor.IsDisposed)
            {
                _editor.Close();
                if (!_editor.IsDisposed) return; // user cancelled (unsaved changes)
            }
            StopWorker();
            _icon.Visible = false;
            _icon.Dispose();
            ExitThread();
        }

        private static Icon MakeIcon()
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(11, 14, 19));
                using (var gb = new SolidBrush(Color.FromArgb(52, 199, 89))) g.FillRectangle(gb, 4, 18, 6, 10);
                using (var wb = new SolidBrush(Color.FromArgb(201, 209, 220))) g.FillRectangle(wb, 13, 11, 6, 17);
                using (var ab = new SolidBrush(Color.FromArgb(255, 176, 32))) g.FillRectangle(ab, 22, 4, 6, 24);
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        private static string Short(Exception ex)
        {
            var st = ex.StackTrace ?? "";
            int nl = st.IndexOf('\n');
            return ex.GetType().Name + ": " + ex.Message + (st.Length > 0 ? "  @ " + (nl > 0 ? st.Substring(0, nl) : st).Trim() : "");
        }

        private void Loop()
        {
            Settings cfg = Settings.Load();
            Log.Write("starting " + Program.AppName + " " + Program.Version + " (layout: " + Live.ActivePath + ")");
            SensorReader sensors = null;
            VoCore screen = null;
            string lastSensorErr = null, lastScreenErr = null;
            while (!_stop)
            {
                var t0 = Stopwatch.StartNew();
                if (_paused)
                {
                    if (screen != null) { screen.Blank(); screen.Dispose(); screen = null; }
                    _wake.WaitOne(1000);
                    _wake.Reset();
                    continue;
                }
                if (_wake.WaitOne(0))
                {
                    _wake.Reset();
                    if (_stop) break;
                    if (_reloadRequested)
                    {
                        _reloadRequested = false;
                        cfg = Settings.Load();
                        try { Live.Active = LayoutFile.LoadActiveOrDefault(cfg); } catch (Exception ex) { Log.Write("layout reload failed: " + ex.Message); }
                        try { if (screen != null) screen.SetBrightness(cfg.Brightness); } catch { }
                        Log.Write("settings reloaded (layout: " + Live.ActivePath + ")");
                    }
                }

                SensorSet set;
                try
                {
                    if (sensors == null) sensors = new SensorReader();
                    if (_listRequested)
                    {
                        _listRequested = false;
                        var path = Path.Combine(Program.Dir, "sensors.txt");
                        sensors.WriteList(path);
                        Program.OpenInNotepad(path);
                    }
                    set = sensors.Read();
                    Live.Latest = set;
                    lastSensorErr = null;
                }
                catch (Exception ex)
                {
                    var m = Short(ex);
                    if (m != lastSensorErr) { Log.Write("sensor error: " + m + "  (restarting sensors)"); lastSensorErr = m; }
                    if (sensors != null) { sensors.Dispose(); sensors = null; }
                    set = new SensorSet { Ok = false };
                }

                try
                {
                    if (screen == null)
                    {
                        screen = new VoCore(cfg.Brightness);
                        Log.Write("VoCore screen connected");
                    }
                    using (var bmp = Renderer.Render(set, Live.Active, cfg, DateTime.Now))
                        screen.Show(bmp, cfg.Mirror, cfg.Rotate180);
                    lastScreenErr = null;
                }
                catch (Exception ex)
                {
                    var m = Short(ex);
                    if (m != lastScreenErr) { Log.Write("screen error: " + m + "  (retrying every 5 s)"); lastScreenErr = m; }
                    if (screen != null) { screen.Dispose(); screen = null; }
                    _wake.WaitOne(5000);
                    continue;
                }

                int wait = (int)Math.Max(50, (sensors == null ? 5 : cfg.Refresh) * 1000 - t0.ElapsedMilliseconds);
                _wake.WaitOne(wait);
            }
            if (screen != null) { screen.Blank(); screen.Dispose(); }
            if (sensors != null) sensors.Dispose();
            Log.Write("stopped");
        }
    }
}
