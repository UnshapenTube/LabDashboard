// ShaferWare SysDash - all-in-one PC stats on a VoCore USB screen.
// Core: entry point, logging, settings.ini, shared live state.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace ShaferWare.SysDash
{
    internal static class Program
    {
        public const string AppName = "ShaferWare SysDash";
        public const string Version = "0.2";
        public static readonly string Dir = AppDomain.CurrentDomain.BaseDirectory;
        public static string LayoutDir { get { return Path.Combine(Dir, "Layouts"); } }

        [STAThread]
        private static int Main(string[] args)
        {
            bool created;
            using (var mutex = new Mutex(true, "ShaferWareSysDash_SingleInstance", out created))
            {
                var argList = args.Select(a => a.ToLowerInvariant()).ToList();
                var cfg = Settings.Load();
                Live.Active = LayoutFile.LoadActiveOrDefault(cfg);

                if (argList.Contains("--preview"))
                {
                    using (var bmp = Renderer.Render(SensorSet.Sample(), Live.Active, cfg, new DateTime(2026, 10, 7, 21, 48, 0)))
                        bmp.Save(Path.Combine(Dir, "preview.png"), ImageFormat.Png);
                    return 0;
                }
                if (argList.Contains("--preview-editor"))
                {
                    // renders the editor window to a PNG (for testing the UI without a screen)
                    Application.EnableVisualStyles();
                    using (var f = new EditorForm(null))
                    {
                        f.Show();
                        Application.DoEvents();
                        using (var bmp = new System.Drawing.Bitmap(f.Width, f.Height))
                        {
                            f.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, f.Width, f.Height));
                            bmp.Save(Path.Combine(Dir, "editor.png"), ImageFormat.Png);
                        }
                    }
                    return 0;
                }
                if (!created)
                {
                    Log.Write("already running, exiting");
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayContext(argList.Contains("--editor")));
                return 0;
            }
        }

        public static void OpenInNotepad(string path)
        {
            try { Process.Start("notepad.exe", "\"" + path + "\""); } catch { }
        }
    }

    /// <summary>State shared between the screen worker thread and the editor window.</summary>
    internal static class Live
    {
        public static volatile SensorSet Latest;   // last sensor read (null until the first read)
        public static volatile DashLayout Active;      // layout currently shown on the VoCore screen
        public static volatile string ActivePath;  // file it came from
    }

    internal static class Log
    {
        private static readonly object Lock = new object();
        public static void Write(string msg)
        {
            try
            {
                lock (Lock)
                    File.AppendAllText(Path.Combine(Program.Dir, "sysdash.log"),
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
            }
            catch { }
        }
    }

    /// <summary>Hardware / screen settings (settings.ini). What is shown lives in the layout file.</summary>
    internal sealed class Settings
    {
        public string LayoutPath = "Layouts\\Default.sdlayout";
        public string ClockMode = "boost";
        public int Brightness = 255;
        public bool Rotate180 = false;
        public bool Mirror = true;
        public int Width = 800, Height = 480;
        public double Refresh = 2.0;
        public double CpuTempCap = 85;
        public double CpuPptLimit = 105;
        public double GpuPowerMax = 175;
        public double RamTotalGb = 0;

        // legacy (v0.1) values - only used to build the first Default layout
        public string LegacyTitle = "MY PC";
        public string[] LegacyFanNames = { "CPU FAN", "PUMP", "CHA 1", "CHA 2", "CHA 3" };
        public int[] LegacyFanIndex = { 2, 6, 1, 3, 4 };
        public bool LegacyShowGpuFan = true;

        public static string FilePath { get { return Path.Combine(Program.Dir, "settings.ini"); } }

        public string LayoutFullPath
        {
            get { return Path.IsPathRooted(LayoutPath) ? LayoutPath : Path.Combine(Program.Dir, LayoutPath); }
        }

        public static Settings Load()
        {
            var s = new Settings();
            var kv = Ini.ReadFlat(FilePath);
            s.LayoutPath = Ini.Str(kv, "layout", s.LayoutPath);
            s.ClockMode = Ini.Str(kv, "clock_mode", s.ClockMode).ToLowerInvariant();
            s.Brightness = (int)Math.Max(0, Math.Min(255, Ini.Num(kv, "brightness", s.Brightness)));
            s.Rotate180 = Ini.Bool(kv, "rotate_180", s.Rotate180);
            s.Mirror = Ini.Bool(kv, "mirror", s.Mirror);
            s.Width = (int)Ini.Num(kv, "screen_width", s.Width);
            s.Height = (int)Ini.Num(kv, "screen_height", s.Height);
            s.Refresh = Math.Max(0.5, Ini.Num(kv, "refresh_seconds", s.Refresh));
            s.CpuTempCap = Ini.Num(kv, "cpu_temp_cap", s.CpuTempCap);
            s.CpuPptLimit = Ini.Num(kv, "cpu_ppt_limit", s.CpuPptLimit);
            s.GpuPowerMax = Ini.Num(kv, "gpu_power_max", s.GpuPowerMax);
            s.RamTotalGb = Ini.Num(kv, "ram_total_gb", s.RamTotalGb);
            s.LegacyTitle = Ini.Str(kv, "title", s.LegacyTitle);
            s.LegacyShowGpuFan = Ini.Bool(kv, "show_gpu_fan", s.LegacyShowGpuFan);
            for (int i = 0; i < 5; i++)
            {
                s.LegacyFanNames[i] = Ini.Str(kv, "fan" + (i + 1) + "_name", s.LegacyFanNames[i]);
                s.LegacyFanIndex[i] = (int)Ini.Num(kv, "fan" + (i + 1) + "_sensor", s.LegacyFanIndex[i]);
            }
            return s;
        }

        /// <summary>Changes one key in settings.ini, keeping comments and everything else.</summary>
        public static void SetValue(string key, string value)
        {
            var lines = File.Exists(FilePath) ? File.ReadAllLines(FilePath).ToList() : new List<string> { "[sysdash]" };
            bool done = false;
            for (int i = 0; i < lines.Count; i++)
            {
                var t = lines[i].TrimStart();
                int eq = t.IndexOf('=');
                if (eq > 0 && string.Equals(t.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = key + " = " + value;
                    done = true;
                    break;
                }
            }
            if (!done)
            {
                int insertAt = lines.FindIndex(l => l.Trim().StartsWith("[")) + 1;
                lines.Insert(Math.Max(insertAt, 0), key + " = " + value);
            }
            File.WriteAllLines(FilePath, lines);
        }
    }

    /// <summary>Tiny INI helpers (sections optional, ; and # comments).</summary>
    internal static class Ini
    {
        public static Dictionary<string, string> ReadFlat(string path)
        {
            var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(path)) return kv;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#") || line.StartsWith("[")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                kv[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
            return kv;
        }

        /// <summary>Reads "[section]" + "key = value" into "section.key" entries.</summary>
        public static Dictionary<string, string> ReadSections(string path)
        {
            var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string section = "";
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2).Trim(); continue; }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                kv[(section.Length > 0 ? section + "." : "") + line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
            return kv;
        }

        public static string Str(Dictionary<string, string> kv, string k, string d)
        {
            string v;
            return kv.TryGetValue(k, out v) && v.Length > 0 ? v : d;
        }

        public static double Num(Dictionary<string, string> kv, string k, double d)
        {
            string v; double r;
            if (kv.TryGetValue(k, out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out r)) return r;
            return d;
        }

        public static bool Bool(Dictionary<string, string> kv, string k, bool d)
        {
            string v;
            if (!kv.TryGetValue(k, out v)) return d;
            v = v.ToLowerInvariant();
            return v == "yes" || v == "true" || v == "1" || v == "on";
        }
    }
}
