// Helpers for the Settings window: an editor that changes single keys in settings.ini and keeps everything
// else as it was, and the sample pictures of the screens.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Sys = ShaferWare.SysDash;
using Common = ShaferWare.Common;

namespace ShaferWare.LabDashboard
{
    /// <summary>settings.ini held in memory. Set() changes one key's value and nothing else: comments, blank
    /// lines, unknown keys, key order, line endings and the file's encoding all stay as they were.</summary>
    internal sealed class IniEditor
    {
        private readonly List<string> _lines;
        private readonly string _nl;
        private readonly bool _trailingNewline, _bom;
        public readonly List<string> Changed = new List<string>();   // "section.key", for the log (never values)

        private IniEditor(List<string> lines, string nl, bool trailing, bool bom)
        {
            _lines = lines; _nl = nl; _trailingNewline = trailing; _bom = bom;
        }

        public static IniEditor Load(string path)
        {
            if (!File.Exists(path)) return new IniEditor(new List<string>(), Environment.NewLine, true, false);
            var bytes = File.ReadAllBytes(path);
            bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            string text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            string nl = text.Contains("\r\n") ? "\r\n" : text.Contains("\n") ? "\n" : Environment.NewLine;
            bool trailing = text.EndsWith("\n");
            var lines = text.Split('\n').Select(l => l.EndsWith("\r") ? l.Substring(0, l.Length - 1) : l).ToList();
            if (trailing) lines.RemoveAt(lines.Count - 1);
            return new IniEditor(lines, nl, trailing, bom);
        }

        private static bool IsSection(string t) { return t.StartsWith("[") && t.EndsWith("]"); }

        /// <summary>Sets [section] key = value. Leaves the line alone if the value is already the same.</summary>
        public void Set(string section, string key, string value)
        {
            value = value ?? "";
            string cur = "";
            int sectionEnd = -1;
            for (int i = 0; i < _lines.Count; i++)
            {
                var t = _lines[i].Trim();
                if (IsSection(t))
                {
                    if (cur.Equals(section, StringComparison.OrdinalIgnoreCase)) break;
                    cur = t.Substring(1, t.Length - 2).Trim();
                    if (cur.Equals(section, StringComparison.OrdinalIgnoreCase)) sectionEnd = i + 1;
                    continue;
                }
                if (!cur.Equals(section, StringComparison.OrdinalIgnoreCase)) continue;
                if (t.Length > 0) sectionEnd = i + 1;
                if (t.StartsWith(";") || t.StartsWith("#")) continue;
                int eq = t.IndexOf('=');
                if (eq <= 0 || !string.Equals(t.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase)) continue;
                if (t.Substring(eq + 1).Trim() == value) return;
                // keep the key's own spelling and indent; only the value after "=" changes
                int lineEq = _lines[i].IndexOf('=');
                _lines[i] = _lines[i].Substring(0, lineEq).TrimEnd() + " =" + (value.Length > 0 ? " " + value : "");
                Changed.Add(section + "." + key);
                return;
            }
            string line = key + " =" + (value.Length > 0 ? " " + value : "");
            if (sectionEnd < 0)
            {
                if (_lines.Count > 0 && _lines[_lines.Count - 1].Trim().Length > 0) _lines.Add("");
                _lines.Add("[" + section + "]");
                _lines.Add(line);
            }
            else _lines.Insert(sectionEnd, line);
            Changed.Add(section + "." + key);
        }

        public void Save(string path)
        {
            var text = string.Join(_nl, _lines) + (_trailingNewline ? _nl : "");
            var body = new UTF8Encoding(false).GetBytes(text);
            var bytes = _bom ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray() : body;
            File.WriteAllBytes(path, bytes);
        }
    }

    /// <summary>One screen drawn from its sample data, exactly as --preview draws it (title and countdown line included).</summary>
    internal static class SamplePicture
    {
        public static Bitmap Render(string key)
        {
            var rc = LabDashboardSettings.Load();
            var now = new DateTime(2026, 10, 10, 21, 48, 0);
            int W = rc.Width, H = rc.Height;
            Page p = null; double progress = 0.35;
            if (key != "pc" && Edition.Pro != null) p = Edition.Pro.SamplePage(key, rc, out progress);
            if (p == null && key != "pc" && TrayContext.ScreenName.ContainsKey(key)) return Placeholder(key, W, H);   // free-only build: no Pro screens to draw
            if (p == null)
            {
                var sysCfg = rc.ApplyTo(Sys.Settings.Load());
                if (Sys.Live.Active == null) Sys.Live.Active = Sys.LayoutFile.LoadActiveOrDefault(sysCfg);
                p = new PcPage { Cfg = sysCfg, Set = Sys.SensorSet.Sample() }; progress = 0.35; key = "pc";
            }
            var bmp = p.Render(W, H, now);
            Overlay.Title(bmp, rc.Titles[key], p.Accent, rc);
            Overlay.Progress(bmp, progress, p.Accent, rc);
            return bmp;
        }

        /// <summary>Free-only build: a plain card with the screen's name where the official build draws the screen.</summary>
        private static Bitmap Placeholder(string key, int W, int H)
        {
            var bmp = new Bitmap(W, H);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Common.Palette.BG);
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                float sc = Math.Min(W / 800f, H / 480f);
                g.TranslateTransform((W - 800 * sc) / 2f, (H - 480 * sc) / 2f);
                g.ScaleTransform(sc, sc);
                using (var panel = new SolidBrush(Common.Palette.PANEL)) g.FillRectangle(panel, 24, 24, 752, 432);
                Gfx.Text(g, 0, 150, 800, 70, TrayContext.ScreenName[key].ToUpperInvariant(), 54, Common.Palette.WHITE, StringAlignment.Center, true);
                Gfx.Text(g, 0, 250, 800, 44, "LabDashboard Pro", 30, Common.Palette.LABEL, StringAlignment.Center);
            }
            return bmp;
        }
    }
}
