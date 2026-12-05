// The catalog of things a box slot can show.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using LibreHardwareMonitor.Hardware;

namespace ShaferWare.SysDash
{
    internal static class Palette
    {
        public static readonly Color BG = Hex("#0B0E13"), PANEL = Hex("#161B23"), TRACK = Hex("#262D38");
        public static readonly Color LABEL = Hex("#8D96A3"), WHITE = Hex("#F2F4F7"), BARC = Hex("#C9D1DC");
        public static readonly Color GREEN = Hex("#34C759"), AMBER = Hex("#FFB020"), RED = Hex("#FF453A");
        private static Color Hex(string h) { return ColorTranslator.FromHtml(h); }

        public static Color? Status(float? v, double warn, double crit)
        {
            if (!v.HasValue) return null;
            return v.Value >= crit ? RED : v.Value >= warn ? AMBER : GREEN;
        }
    }

    internal sealed class MetricDef
    {
        public string Key, Category, Name, Label, Unit = "";
        public Func<SensorSet, float?> Value;
        public Func<SensorSet, Settings, string> Text;     // value with unit (rows, side value)
        public Func<SensorSet, Settings, string> Big;      // number only (big value; Unit drawn beside it)
        public Func<SensorSet, Settings, string> Tile;     // bottom-strip tile text
        public Func<SensorSet, Settings, string> Sub;      // optional small text under a tile
        public Func<SensorSet, Settings, Color?> Color;    // null = default white
        public Func<SensorSet, Settings, double> BarMax;
        public Func<SensorSet, float?> BarValue;

        public string Display { get { return Category + " · " + Name; } }

        public static string F(float? v, string fmt, string suffix = "", float scale = 1f)
        {
            return v.HasValue ? (v.Value / scale).ToString(fmt, CultureInfo.InvariantCulture) + suffix : "--";
        }
    }

    internal static class Metrics
    {
        public const string None = "none";
        private static readonly List<MetricDef> _builtins = new List<MetricDef>();
        private static readonly Dictionary<string, MetricDef> _byKey = new Dictionary<string, MetricDef>(StringComparer.OrdinalIgnoreCase);
        private static readonly object _lock = new object();

        public static IEnumerable<MetricDef> Builtins { get { return _builtins; } }

        static Metrics()
        {
            // ---------------- CPU
            Add(new MetricDef
            {
                Key = "cpu.temp", Category = "CPU", Name = "Temperature (Tctl/Tdie)", Label = "CPU TEMP", Unit = "°C",
                Value = s => s.Get("cpu.temp"),
                Text = (s, c) => MetricDef.F(s.Get("cpu.temp"), "0", "°C"),
                Color = (s, c) => CpuTempColor(s.Get("cpu.temp"), c),
                BarMax = (s, c) => 100
            });
            Add(Simple("cpu.ccd", "CPU", "CCD Temperature", "CCD TEMP", "°C", "0", 100, (v, c) => Palette.Status(v, 75, 90)));
            Add(new MetricDef
            {
                Key = "cpu.power", Category = "CPU", Name = "Package Power", Label = "POWER", Unit = "W",
                Value = s => s.Get("cpu.power"),
                Text = (s, c) => MetricDef.F(s.Get("cpu.power"), "0", " W"),
                BarMax = (s, c) => c.CpuPptLimit
            });
            Add(Simple("cpu.load", "CPU", "Load", "LOAD", "%", "0", 100, null));
            Add(Clock("cpu.clock.boost", "CPU", "Boost Clock (Cores Avg)", "BOOST CLOCK", 5000));
            Add(Clock("cpu.clock.eff", "CPU", "Effective Clock (Cores Avg)", "CLOCK", 5000));
            Add(new MetricDef
            {
                Key = "cpu.tempcap", Category = "CPU", Name = "Temperature vs Cap", Label = "TEMP vs CAP", Unit = "°C",
                Value = s => s.Get("cpu.temp"),
                Text = (s, c) => s.Get("cpu.temp").HasValue
                    ? MetricDef.F(s.Get("cpu.temp"), "0", "° / ") + c.CpuTempCap.ToString("0", CultureInfo.InvariantCulture) + "°" : "--",
                Color = (s, c) => CpuTempColor(s.Get("cpu.temp"), c),
                BarMax = (s, c) => c.CpuTempCap
            });

            // ---------------- GPU
            Add(Simple("gpu.temp", "GPU", "Temperature", "GPU TEMP", "°C", "0", 100, (v, c) => Palette.Status(v, 75, 83)));
            Add(Simple("gpu.hot", "GPU", "Hot Spot", "HOT SPOT", "°C", "0", 110, (v, c) => Palette.Status(v, 90, 100)));
            Add(Simple("gpu.load", "GPU", "Load", "LOAD", "%", "0", 100, null));
            Add(new MetricDef
            {
                Key = "gpu.power", Category = "GPU", Name = "Power", Label = "POWER", Unit = "W",
                Value = s => s.Get("gpu.power"),
                Text = (s, c) => MetricDef.F(s.Get("gpu.power"), "0", " W"),
                BarMax = (s, c) => c.GpuPowerMax
            });
            Add(Simple("gpu.clock", "GPU", "Core Clock", "GPU CLOCK", "MHz", "0", 2200, null));
            Add(Simple("gpu.memclock", "GPU", "Memory Clock", "MEM CLOCK", "MHz", "0", 8000, null));
            Add(new MetricDef
            {
                Key = "gpu.vram", Category = "GPU", Name = "VRAM Used", Label = "VRAM", Unit = "%",
                Value = s => VramPct(s),
                Text = (s, c) => s.Get("gpu.vram.used").HasValue && s.Get("gpu.vram.total").HasValue
                    ? MetricDef.F(s.Get("gpu.vram.used"), "0.0", " / ", 1024f) + MetricDef.F(s.Get("gpu.vram.total"), "0", " GB", 1024f) : "--",
                Big = (s, c) => MetricDef.F(VramPct(s), "0"),
                Tile = (s, c) => MetricDef.F(VramPct(s), "0", "%"),
                Sub = (s, c) => MetricDef.F(s.Get("gpu.vram.used"), "0.0", " GB", 1024f),
                BarMax = (s, c) => 100
            });
            Add(Simple("gpu.fan", "GPU", "Fan Speed", "GPU FAN", "RPM", "0", 3500, null, true));

            // ---------------- Memory
            Add(new MetricDef
            {
                Key = "ram.load", Category = "Memory", Name = "RAM Load", Label = "RAM", Unit = "%",
                Value = s => s.Get("ram.load"),
                Text = (s, c) => MetricDef.F(s.Get("ram.load"), "0", "%"),
                Sub = (s, c) => RamText(s, c),
                Color = (s, c) => Palette.Status(s.Get("ram.load"), 80, 90),
                BarMax = (s, c) => 100
            });
            Add(new MetricDef
            {
                Key = "ram.used", Category = "Memory", Name = "RAM Used (GB)", Label = "RAM USED", Unit = "GB",
                Value = s => s.Get("ram.used"),
                Text = (s, c) => RamText(s, c),
                Big = (s, c) => MetricDef.F(s.Get("ram.used"), "0.0"),
                Tile = (s, c) => MetricDef.F(s.Get("ram.used"), "0.0", " GB"),
                BarValue = s => s.Get("ram.load"),
                BarMax = (s, c) => 100
            });

            // ---------------- Motherboard fans
            for (int i = 1; i <= 7; i++)
            {
                string k = "fan" + i;
                Add(new MetricDef
                {
                    Key = k, Category = "Fans", Name = "Board Fan #" + i, Label = "FAN " + i, Unit = "RPM",
                    Value = s => s.Get(k),
                    Text = (s, c) => MetricDef.F(s.Get(k), "0", " RPM"),
                    Tile = (s, c) => MetricDef.F(s.Get(k), "0"),
                    Color = (s, c) =>
                    {
                        var v = s.Get(k); var t = s.Get("cpu.temp");
                        return v.HasValue && v.Value <= 0 && t.HasValue && t.Value > 60 ? (Color?)Palette.RED : null;
                    },
                    BarMax = (s, c) => 3000
                });
            }
        }

        private static void Add(MetricDef d)
        {
            if (d.Big == null) { var key = d.Key; d.Big = (s, c) => MetricDef.F(s.Get(key), "0"); }
            if (d.Tile == null) d.Tile = d.Text;
            if (d.BarValue == null) d.BarValue = d.Value;
            if (d.BarMax == null) d.BarMax = (s, c) => 100;
            _builtins.Add(d);
            _byKey[d.Key] = d;
        }

        private static MetricDef Simple(string key, string cat, string name, string label, string unit, string fmt, double max,
                                        Func<float?, Settings, Color?> color, bool tileNumberOnly = false)
        {
            string suffix = unit == "%" ? "%" : unit == "°C" ? "°C" : " " + unit;
            var d = new MetricDef
            {
                Key = key, Category = cat, Name = name, Label = label, Unit = unit,
                Value = s => s.Get(key),
                Text = (s, c) => MetricDef.F(s.Get(key), fmt, suffix),
                Big = (s, c) => MetricDef.F(s.Get(key), fmt),
                BarMax = (s, c) => max
            };
            if (tileNumberOnly) d.Tile = (s, c) => MetricDef.F(s.Get(key), fmt);
            if (color != null) d.Color = (s, c) => color(s.Get(key), c);
            return d;
        }

        private static MetricDef Clock(string key, string cat, string name, string label, double maxMhz)
        {
            return new MetricDef
            {
                Key = key, Category = cat, Name = name, Label = label, Unit = "GHz",
                Value = s => s.Get(key),
                Text = (s, c) => MetricDef.F(s.Get(key), "0.00", " GHz", 1000f),
                Big = (s, c) => MetricDef.F(s.Get(key), "0.00", "", 1000f),
                BarMax = (s, c) => maxMhz
            };
        }

        private static float? VramPct(SensorSet s)
        {
            var u = s.Get("gpu.vram.used"); var t = s.Get("gpu.vram.total");
            return u.HasValue && t.HasValue && t.Value > 0 ? (float?)(u.Value / t.Value * 100f) : null;
        }

        private static string RamText(SensorSet s, Settings c)
        {
            var used = s.Get("ram.used"); var avail = s.Get("ram.avail");
            double total = c.RamTotalGb > 0 ? c.RamTotalGb : (used.HasValue && avail.HasValue ? Math.Round(used.Value + avail.Value) : 0);
            return MetricDef.F(used, "0.0") + (total > 0 ? " / " + total.ToString("0", CultureInfo.InvariantCulture) + " GB" : " GB");
        }

        public static Color? CpuTempColor(float? t, Settings c)
        {
            if (!t.HasValue) return null;
            if (t.Value >= c.CpuTempCap - 1 || t.Value >= 90) return Palette.RED;
            return t.Value >= 75 ? Palette.AMBER : Palette.GREEN;
        }

        /// <summary>Built-in metric or any LibreHardwareMonitor sensor ("sensor:&lt;identifier&gt;"). Null for "none".</summary>
        public static MetricDef Get(string key, SensorSet set)
        {
            if (string.IsNullOrEmpty(key) || string.Equals(key, None, StringComparison.OrdinalIgnoreCase)) return null;
            lock (_lock)
            {
                MetricDef d;
                if (_byKey.TryGetValue(key, out d)) return d;
                if (!key.StartsWith("sensor:", StringComparison.OrdinalIgnoreCase)) return null;
                SensorValue sv = null;
                if (set != null) set.ById.TryGetValue(key.Substring(7), out sv);
                if (sv == null) return Generic(key, null);           // not seen yet - don't cache
                d = Generic(key, sv);
                _byKey[key] = d;
                return d;
            }
        }

        /// <summary>Every choice for the editor drop-downs: built-ins first, then each live sensor.</summary>
        public static List<MetricDef> Choices(SensorSet set)
        {
            var list = new List<MetricDef>(_builtins);
            if (set != null)
                foreach (var sv in set.All.OrderBy(x => x.Hardware).ThenBy(x => x.Type).ThenBy(x => x.Name))
                {
                    var d = Get("sensor:" + sv.Id, set);
                    if (d != null) list.Add(d);
                }
            return list;
        }

        private static MetricDef Generic(string key, SensorValue sv)
        {
            string fmt = "0", unit = "", suffix = ""; double max = 100; float scale = 1f;
            Func<float?, Color?> color = null;
            SensorType type = sv != null ? sv.Type : SensorType.Factor;
            switch (type)
            {
                case SensorType.Temperature: unit = "°C"; suffix = "°C"; max = 100; color = v => Palette.Status(v, 75, 90); break;
                case SensorType.Load: case SensorType.Control: case SensorType.Level: unit = "%"; suffix = "%"; break;
                case SensorType.Fan: unit = "RPM"; suffix = " RPM"; max = 3000; break;
                case SensorType.Power: unit = "W"; suffix = " W"; max = 200; break;
                case SensorType.Clock: unit = "MHz"; suffix = " MHz"; max = 5000; break;
                case SensorType.Voltage: unit = "V"; suffix = " V"; fmt = "0.000"; max = 2; break;
                case SensorType.Current: unit = "A"; suffix = " A"; fmt = "0.0"; max = 150; break;
                case SensorType.Data: unit = "GB"; suffix = " GB"; fmt = "0.0"; max = 64; break;
                case SensorType.SmallData: unit = "MB"; suffix = " MB"; max = 16384; break;
                case SensorType.Throughput: unit = "MB/s"; suffix = " MB/s"; fmt = "0.0"; scale = 1048576f; max = 500; break;
                case SensorType.Frequency: unit = "Hz"; suffix = " Hz"; break;
                default: fmt = "0.##"; break;
            }
            string name = sv != null ? sv.Name : key.Substring(7);
            string hw = sv != null ? sv.Hardware : "Sensor";
            var d = new MetricDef
            {
                Key = key, Category = "Sensor", Name = hw + " · " + name + (sv != null ? " (" + sv.Type + ")" : ""),
                Label = name.ToUpperInvariant(), Unit = unit,
                Value = s => s.Get(key),
                Text = (s, c) => MetricDef.F(s.Get(key), fmt, suffix, scale),
                Big = (s, c) => MetricDef.F(s.Get(key), fmt, "", scale),
                BarValue = s => { var v = s.Get(key); return v.HasValue ? (float?)(v.Value / scale) : null; },
                BarMax = (s, c) => max
            };
            d.Tile = type == SensorType.Fan ? (s, c) => MetricDef.F(s.Get(key), "0") : d.Text;
            if (color != null) d.Color = (s, c) => color(s.Get(key));
            return d;
        }
    }
}
