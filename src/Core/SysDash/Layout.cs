// Layout = what each of the three boxes shows. Saved as a small text file (*.sdlayout).

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ShaferWare.SysDash
{
    internal sealed class Slot
    {
        public string Label = "";            // empty = metric's default label
        public string Metric = Metrics.None;
        public Slot() { }
        public Slot(string metric, string label = "") { Metric = metric; Label = label ?? ""; }
        public Slot Clone() { return new Slot(Metric, Label); }
    }

    /// <summary>Box A / Box B: big value, side value, three bar rows.</summary>
    internal sealed class PanelBox
    {
        public string Title = "auto";
        public Slot Big = new Slot();
        public Slot Side = new Slot();
        public Slot[] Rows = { new Slot(), new Slot(), new Slot() };

        public PanelBox Clone()
        {
            return new PanelBox { Title = Title, Big = Big.Clone(), Side = Side.Clone(), Rows = new[] { Rows[0].Clone(), Rows[1].Clone(), Rows[2].Clone() } };
        }

        public static PanelBox PresetCpu()
        {
            return new PanelBox
            {
                Big = new Slot("cpu.temp"), Side = new Slot("cpu.clock.boost", "BOOST CLOCK"),
                Rows = new[] { new Slot("cpu.power", "POWER"), new Slot("cpu.load", "LOAD"), new Slot("cpu.tempcap", "TEMP vs CAP") }
            };
        }

        public static PanelBox PresetGpu()
        {
            return new PanelBox
            {
                Big = new Slot("gpu.temp"), Side = new Slot("gpu.hot", "HOT SPOT"),
                Rows = new[] { new Slot("gpu.load", "LOAD"), new Slot("gpu.power", "POWER"), new Slot("gpu.vram", "VRAM") }
            };
        }

        public static PanelBox PresetMemory()
        {
            return new PanelBox
            {
                Title = "MEMORY", Big = new Slot("ram.load"), Side = new Slot("ram.used", "USED"),
                Rows = new[] { new Slot("ram.load", "RAM LOAD"), new Slot("gpu.vram", "VRAM"), new Slot() }
            };
        }

        public static PanelBox PresetClocks()
        {
            return new PanelBox
            {
                Title = "CLOCKS", Big = new Slot("cpu.load"), Side = new Slot("cpu.clock.boost", "CPU BOOST"),
                Rows = new[] { new Slot("cpu.clock.eff", "CPU EFFECTIVE"), new Slot("gpu.clock", "GPU CORE"), new Slot("gpu.memclock", "GPU MEMORY") }
            };
        }
    }

    /// <summary>Box C: the bottom strip of up to 7 tiles.</summary>
    internal sealed class StripBox
    {
        public const int MaxTiles = 7;
        public string Title = "COOLING  ·  RPM";
        public Slot[] Tiles = NewTiles();

        private static Slot[] NewTiles()
        {
            var t = new Slot[MaxTiles];
            for (int i = 0; i < MaxTiles; i++) t[i] = new Slot();
            return t;
        }

        public StripBox Clone()
        {
            var c = new StripBox { Title = Title };
            for (int i = 0; i < MaxTiles; i++) c.Tiles[i] = Tiles[i].Clone();
            return c;
        }

        public static StripBox PresetCooling(Settings cfg)
        {
            var c = new StripBox();
            int n = 0;
            for (int i = 0; i < 5 && n < MaxTiles; i++)
                if (cfg.LegacyFanIndex[i] > 0) c.Tiles[n++] = new Slot("fan" + cfg.LegacyFanIndex[i], cfg.LegacyFanNames[i]);
            if (cfg.LegacyShowGpuFan && n < MaxTiles) c.Tiles[n++] = new Slot("gpu.fan", "GPU FAN");
            if (n < MaxTiles) c.Tiles[n++] = new Slot("ram.load", "RAM");
            return c;
        }

        public static StripBox PresetSystem()
        {
            var c = new StripBox { Title = "SYSTEM" };
            string[] keys = { "cpu.load", "cpu.power", "gpu.load", "gpu.power", "gpu.vram", "ram.load" };
            string[] labels = { "CPU LOAD", "CPU PWR", "GPU LOAD", "GPU PWR", "VRAM", "RAM" };
            for (int i = 0; i < keys.Length; i++) c.Tiles[i] = new Slot(keys[i], labels[i]);
            return c;
        }
    }

    internal sealed class DashLayout
    {
        public string Header = "MY PC";
        public PanelBox A = PanelBox.PresetCpu();
        public PanelBox B = PanelBox.PresetGpu();
        public StripBox C = new StripBox();

        public DashLayout Clone()
        {
            return new DashLayout { Header = Header, A = A.Clone(), B = B.Clone(), C = C.Clone() };
        }

        public static DashLayout Default(Settings cfg)
        {
            return new DashLayout { Header = cfg.LegacyTitle, A = PanelBox.PresetCpu(), B = PanelBox.PresetGpu(), C = StripBox.PresetCooling(cfg) };
        }

        public static DashLayout Blank()
        {
            var l = new DashLayout { Header = "MY PC", A = new PanelBox(), B = new PanelBox(), C = new StripBox { Title = "" } };
            return l;
        }
    }

    internal static class LayoutFile
    {
        public const string Ext = ".sdlayout";
        public const string Filter = "SysDash layout (*.sdlayout)|*.sdlayout|All files (*.*)|*.*";

        public static void Save(DashLayout l, string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("; ShaferWare SysDash layout");
            sb.AppendLine("[layout]");
            sb.AppendLine("header = " + l.Header);
            WritePanel(sb, "boxA", l.A);
            WritePanel(sb, "boxB", l.B);
            sb.AppendLine();
            sb.AppendLine("[boxC]");
            sb.AppendLine("title = " + l.C.Title);
            for (int i = 0; i < StripBox.MaxTiles; i++)
            {
                sb.AppendLine("tile" + (i + 1) + " = " + l.C.Tiles[i].Metric);
                sb.AppendLine("tile" + (i + 1) + "_label = " + l.C.Tiles[i].Label);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            File.WriteAllText(path, sb.ToString());
        }

        private static void WritePanel(StringBuilder sb, string name, PanelBox p)
        {
            sb.AppendLine();
            sb.AppendLine("[" + name + "]");
            sb.AppendLine("title = " + p.Title);
            sb.AppendLine("big = " + p.Big.Metric);
            sb.AppendLine("big_label = " + p.Big.Label);
            sb.AppendLine("side = " + p.Side.Metric);
            sb.AppendLine("side_label = " + p.Side.Label);
            for (int i = 0; i < 3; i++)
            {
                sb.AppendLine("row" + (i + 1) + " = " + p.Rows[i].Metric);
                sb.AppendLine("row" + (i + 1) + "_label = " + p.Rows[i].Label);
            }
        }

        public static DashLayout Load(string path)
        {
            var kv = Ini.ReadSections(path);
            var l = DashLayout.Blank();
            l.Header = Get(kv, "layout.header", "");
            l.A = ReadPanel(kv, "boxA");
            l.B = ReadPanel(kv, "boxB");
            l.C.Title = Get(kv, "boxC.title", "");
            for (int i = 0; i < StripBox.MaxTiles; i++)
                l.C.Tiles[i] = new Slot(Get(kv, "boxC.tile" + (i + 1), Metrics.None), Get(kv, "boxC.tile" + (i + 1) + "_label", ""));
            return l;
        }

        private static PanelBox ReadPanel(Dictionary<string, string> kv, string name)
        {
            var p = new PanelBox
            {
                Title = Get(kv, name + ".title", "auto"),
                Big = new Slot(Get(kv, name + ".big", Metrics.None), Get(kv, name + ".big_label", "")),
                Side = new Slot(Get(kv, name + ".side", Metrics.None), Get(kv, name + ".side_label", ""))
            };
            for (int i = 0; i < 3; i++)
                p.Rows[i] = new Slot(Get(kv, name + ".row" + (i + 1), Metrics.None), Get(kv, name + ".row" + (i + 1) + "_label", ""));
            return p;
        }

        private static string Get(Dictionary<string, string> kv, string k, string d)
        {
            string v;
            return kv.TryGetValue(k, out v) ? v : d;
        }

        /// <summary>Loads the layout named in settings.ini; creates Layouts\Default.sdlayout the first time.</summary>
        public static DashLayout LoadActiveOrDefault(Settings cfg)
        {
            string path = cfg.LayoutFullPath;
            try
            {
                if (File.Exists(path))
                {
                    var l = Load(path);
                    Live.ActivePath = path;
                    return l;
                }
            }
            catch (Exception ex) { Log.Write("could not read layout " + path + ": " + ex.Message); }

            var def = DashLayout.Default(cfg);
            string defPath = Path.Combine(Program.LayoutDir, "Default" + Ext);
            try
            {
                if (!File.Exists(defPath)) Save(def, defPath);
                else def = Load(defPath);
                Live.ActivePath = defPath;
            }
            catch (Exception ex) { Log.Write("could not write default layout: " + ex.Message); }
            return def;
        }
    }
}
