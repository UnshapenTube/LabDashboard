// Sensor reading through LibreHardwareMonitorLib.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using LibreHardwareMonitor.Hardware;

namespace ShaferWare.SysDash
{
    internal sealed class SensorValue
    {
        public string Id, Name, Hardware;
        public SensorType Type;
        public float? Value;
    }

    /// <summary>One immutable read of every sensor, plus the named built-in values.</summary>
    internal sealed class SensorSet
    {
        public bool Ok;
        public string CpuName = "CPU", GpuName = "GPU";
        public readonly Dictionary<string, float?> Builtins = new Dictionary<string, float?>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, SensorValue> ById = new Dictionary<string, SensorValue>(StringComparer.OrdinalIgnoreCase);
        public readonly List<SensorValue> All = new List<SensorValue>();

        public float? Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            if (key.StartsWith("sensor:", StringComparison.OrdinalIgnoreCase))
            {
                SensorValue sv;
                return ById.TryGetValue(key.Substring(7), out sv) ? sv.Value : null;
            }
            float? v;
            return Builtins.TryGetValue(key, out v) ? v : null;
        }

        public static SensorSet Sample()
        {
            var s = new SensorSet { Ok = true, CpuName = "8-Core CPU", GpuName = "Graphics Card" };
            var b = s.Builtins;
            b["cpu.temp"] = 72; b["cpu.power"] = 104; b["cpu.load"] = 100; b["cpu.clock.boost"] = 4250; b["cpu.clock.eff"] = 4180;
            b["cpu.ccd"] = 74;
            b["gpu.temp"] = 72; b["gpu.hot"] = 84; b["gpu.load"] = 97; b["gpu.power"] = 168; b["gpu.clock"] = 1905; b["gpu.memclock"] = 7001;
            b["gpu.vram.used"] = 5100; b["gpu.vram.total"] = 8192; b["gpu.fan"] = 1650;
            b["ram.load"] = 41; b["ram.used"] = 13.1f; b["ram.avail"] = 18.9f;
            float[] fans = { 745, 1750, 1380, 1980, 0, 2310, 0 };
            for (int i = 0; i < 7; i++) b["fan" + (i + 1)] = fans[i];
            return s;
        }
    }

    internal sealed class SensorReader : IDisposable
    {
        private readonly Computer _pc;
        private readonly IHardware _cpu, _gpu, _mobo, _mem;
        private readonly List<IHardware> _tracked = new List<IHardware>();

        public SensorReader()
        {
            _pc = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMotherboardEnabled = true, IsMemoryEnabled = true };
            _pc.Open();
            foreach (var hw in _pc.Hardware)
            {
                switch (hw.HardwareType)
                {
                    case HardwareType.Cpu: if (_cpu == null) _cpu = hw; break;
                    case HardwareType.GpuNvidia:
                    case HardwareType.GpuAmd:
                        if (_gpu == null || _gpu.HardwareType == HardwareType.GpuIntel) _gpu = hw; break;
                    case HardwareType.GpuIntel: if (_gpu == null) _gpu = hw; break;
                    case HardwareType.Motherboard: if (_mobo == null) _mobo = hw; break;
                    case HardwareType.Memory:
                        if (hw.Name.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) >= 0) break;
                        if (_mem == null || hw.Name.IndexOf("Total", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            hw.Update();
                            if (hw.Sensors.Any(x => x.SensorType == SensorType.Load)) _mem = hw;
                        }
                        break;
                }
            }
            foreach (var h in new[] { _cpu, _gpu, _mobo, _mem }) if (h != null) _tracked.Add(h);
            Log.Write(string.Format("sensors: cpu={0} gpu={1} board={2} memory={3}", N(_cpu), N(_gpu), N(_mobo), N(_mem)));
        }

        private static string N(IHardware h) { return h == null ? "none" : h.Name; }

        private static IEnumerable<ISensor> SensorsOf(IHardware hw)
        {
            if (hw == null) yield break;
            foreach (var s in hw.Sensors) yield return s;
            foreach (var sub in hw.SubHardware) foreach (var s in sub.Sensors) yield return s;
        }

        private static float? Find(IHardware hw, SensorType type, params string[] names)
        {
            foreach (var name in names)
                foreach (var s in SensorsOf(hw))
                    if (s.SensorType == type && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase) && s.Value.HasValue)
                        return s.Value;
            return null;
        }

        public SensorSet Read()
        {
            foreach (var hw in _tracked)
            {
                hw.Update();
                foreach (var sub in hw.SubHardware) sub.Update();
            }
            var set = new SensorSet { Ok = _cpu != null || _gpu != null };
            if (_cpu != null) set.CpuName = _cpu.Name;
            if (_gpu != null) set.GpuName = _gpu.Name;

            // every sensor, for "any sensor" choices in the editor
            foreach (var hw in _tracked)
                foreach (var s in SensorsOf(hw))
                {
                    var sv = new SensorValue
                    {
                        Id = s.Identifier.ToString(), Name = s.Name, Hardware = s.Hardware.Name, Type = s.SensorType, Value = s.Value
                    };
                    set.ById[sv.Id] = sv;
                    set.All.Add(sv);
                }

            var b = set.Builtins;
            b["cpu.temp"] = Find(_cpu, SensorType.Temperature, "Core (Tctl/Tdie)", "Core (Tctl)", "CPU Package", "Core Max", "Core Average");
            b["cpu.ccd"] = Find(_cpu, SensorType.Temperature, "CCD1 (Tdie)", "CCDs Max (Tdie)", "Core Max");
            b["cpu.power"] = Find(_cpu, SensorType.Power, "Package", "CPU Package");
            b["cpu.load"] = Find(_cpu, SensorType.Load, "CPU Total");
            b["cpu.clock.boost"] = Find(_cpu, SensorType.Clock, "Cores (Average)", "Cores (Average Effective)");
            b["cpu.clock.eff"] = Find(_cpu, SensorType.Clock, "Cores (Average Effective)", "Cores (Average)");
            b["gpu.temp"] = Find(_gpu, SensorType.Temperature, "GPU Core");
            b["gpu.hot"] = Find(_gpu, SensorType.Temperature, "GPU Hot Spot");
            b["gpu.power"] = Find(_gpu, SensorType.Power, "GPU Package", "GPU Power", "GPU Core");
            b["gpu.load"] = Find(_gpu, SensorType.Load, "GPU Core");
            b["gpu.clock"] = Find(_gpu, SensorType.Clock, "GPU Core");
            b["gpu.memclock"] = Find(_gpu, SensorType.Clock, "GPU Memory");
            b["gpu.vram.used"] = Find(_gpu, SensorType.SmallData, "GPU Memory Used");
            b["gpu.vram.total"] = Find(_gpu, SensorType.SmallData, "GPU Memory Total");
            float? gfan = Find(_gpu, SensorType.Fan, "GPU Fan", "GPU Fan 1");
            if (!gfan.HasValue) gfan = SensorsOf(_gpu).Where(x => x.SensorType == SensorType.Fan && x.Value.HasValue).Select(x => x.Value).FirstOrDefault();
            b["gpu.fan"] = gfan;
            b["ram.load"] = Find(_mem, SensorType.Load, "Memory");
            b["ram.used"] = Find(_mem, SensorType.Data, "Memory Used");
            b["ram.avail"] = Find(_mem, SensorType.Data, "Memory Available");
            for (int i = 1; i <= 7; i++) b["fan" + i] = Find(_mobo, SensorType.Fan, "Fan #" + i);
            return set;
        }

        public void WriteList(string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("ShaferWare SysDash - every sensor LibreHardwareMonitor can see");
            sb.AppendLine("Motherboard 'Fan #N' entries appear in the editor as 'Board Fan #N'.");
            sb.AppendLine();
            foreach (var hw in _pc.Hardware) Dump(hw, sb, "");
            File.WriteAllText(path, sb.ToString());
        }

        private static void Dump(IHardware hw, StringBuilder sb, string indent)
        {
            hw.Update();
            sb.AppendLine(indent + "[" + hw.HardwareType + "] " + hw.Name);
            foreach (var s in hw.Sensors.OrderBy(x => x.SensorType).ThenBy(x => x.Index))
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0}    {1,-12} {2,-34} {3}",
                    indent, s.SensorType, s.Name, s.Value.HasValue ? s.Value.Value.ToString("0.##", CultureInfo.InvariantCulture) : "-"));
            foreach (var sub in hw.SubHardware) Dump(sub, sb, indent + "    ");
        }

        public void Dispose()
        {
            try { _pc.Close(); } catch { }
        }
    }
}
