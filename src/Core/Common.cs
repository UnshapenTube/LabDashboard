// Small pieces every screen uses: the settings.ini reader, the screen colours and the alert levels.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;

namespace ShaferWare.Common
{
    internal static class Ini
    {
        /// <summary>Reads "[section]" + "key = value" into "section.key" entries.</summary>
        public static Dictionary<string, string> ReadSections(string path)
        {
            var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!File.Exists(path)) return kv;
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

    /// <summary>The colours of the stats screens: dark panels, grey labels, white values, green / amber / red status.</summary>
    internal static class Palette
    {
        public static readonly Color BG = Hex("#0B0E13"), PANEL = Hex("#161B23"), TRACK = Hex("#262D38");
        public static readonly Color LABEL = Hex("#8D96A3"), WHITE = Hex("#F2F4F7"), BARC = Hex("#C9D1DC");
        public static readonly Color GREEN = Hex("#34C759"), AMBER = Hex("#FFB020"), RED = Hex("#FF453A");
        public static readonly Color BLUE = Hex("#4DA3FF"), DIM = Hex("#5A6370");
        private static Color Hex(string h) { return ColorTranslator.FromHtml(h); }
    }

    /// <summary>How serious a screen's alert is. An alert can keep its screen up (see [labdashboard] *_alert_hold).</summary>
    internal enum AlertLevel { Warning = 1, Critical = 2 }
}
