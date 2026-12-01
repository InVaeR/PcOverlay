using System.IO;
using System.Text;
using LibreHardwareMonitor.Hardware;

namespace PcOverlay;

public sealed record SensorSnapshot(
    string CpuName,
    float? CpuLoad, float? CpuTemp, float? CpuPower, float? CpuClockMhz,
    string GpuName,
    float? GpuLoad, float? GpuTemp, float? GpuPower, float? GpuClockMhz, float? GpuMemUsedMb,
    float? RamUsedGb, float? RamAvailableGb);

public sealed class HardwareMonitor : IDisposable
{
    private readonly Computer _computer;
    private readonly IReadOnlyDictionary<string, string> _overrides;

    public HardwareMonitor(IReadOnlyDictionary<string, string> overrides)
    {
        _overrides = overrides;
        _computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true };
        _computer.Open();
    }

    public SensorSnapshot Read()
    {
        foreach (var hw in _computer.Hardware) UpdateRecursive(hw);

        var cpu = FirstHardware(HardwareType.Cpu);
        var gpu = FirstHardware(HardwareType.GpuAmd) ?? FirstHardware(HardwareType.GpuNvidia) ?? FirstHardware(HardwareType.GpuIntel);
        var memSensors = _computer.Hardware.Where(h => h.HardwareType == HardwareType.Memory).SelectMany(AllSensors).ToList();

        return new SensorSnapshot(
            CpuName: cpu?.Name ?? "CPU not found",
            CpuLoad: Pick("CpuLoad", cpu, SensorType.Load, "CPU Total")?.Value,
            CpuTemp: (Pick("CpuTemp", cpu, SensorType.Temperature, "Core (Tctl/Tdie)", "Tctl", "Tdie", "CPU Package", "Package")
                      ?? MaxSensor(cpu, SensorType.Temperature))?.Value,
            CpuPower: Pick("CpuPower", cpu, SensorType.Power, "Package", "CPU Package")?.Value,
            CpuClockMhz: Override("CpuClock")?.Value ?? MaxValue(cpu, SensorType.Clock, s => s.Name.StartsWith("Core #", StringComparison.OrdinalIgnoreCase)),
            GpuName: gpu?.Name ?? "GPU not found",
            // On APUs ADL sensors may be missing; "D3D 3D" (from Windows) is a reliable fallback for load.
            GpuLoad: Pick("GpuLoad", gpu, SensorType.Load, "GPU Core", "D3D 3D")?.Value,
            GpuTemp: (Pick("GpuTemp", gpu, SensorType.Temperature, "GPU Core", "GPU Hot Spot")
                      ?? FirstSensor(gpu, SensorType.Temperature))?.Value,
            GpuPower: (Pick("GpuPower", gpu, SensorType.Power, "GPU Package", "GPU Core")
                       ?? FirstSensor(gpu, SensorType.Power))?.Value,
            GpuClockMhz: Pick("GpuClock", gpu, SensorType.Clock, "GPU Core")?.Value,
            GpuMemUsedMb: Pick("GpuMem", gpu, SensorType.SmallData, "GPU Memory Used", "D3D Dedicated Memory Used")?.Value,
            RamUsedGb: (Override("RamUsed") ?? ByName(memSensors, SensorType.Data, "Memory Used"))?.Value,
            RamAvailableGb: (Override("RamAvailable") ?? ByName(memSensors, SensorType.Data, "Memory Available"))?.Value);
    }

    public void DumpSensors(string path)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"PcOverlay sensor dump {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine("Identifier can be put into config.json -> SensorOverrides.");
        sb.AppendLine();
        foreach (var hw in _computer.Hardware) DumpHardware(sb, hw, 0);
        File.WriteAllText(path, sb.ToString());
    }

    public void Dispose() => _computer.Close();

    private static void DumpHardware(StringBuilder sb, IHardware hw, int depth)
    {
        var indent = new string(' ', depth * 2);
        sb.AppendLine($"{indent}[{hw.HardwareType}] {hw.Name}  ({hw.Identifier})");
        foreach (var s in hw.Sensors.OrderBy(s => s.SensorType).ThenBy(s => s.Index))
        {
            sb.AppendLine($"{indent}  {s.SensorType,-12} {s.Name,-36} {Fmt(s.Value),10} (min {Fmt(s.Min)}, max {Fmt(s.Max)})  {s.Identifier}");
        }
        foreach (var sub in hw.SubHardware) DumpHardware(sb, sub, depth + 1);
        sb.AppendLine();
    }

    private static string Fmt(float? v) => v.HasValue ? v.Value.ToString("0.##") : "null";

    private static void UpdateRecursive(IHardware hw)
    {
        hw.Update();
        foreach (var sub in hw.SubHardware) UpdateRecursive(sub);
    }

    private IHardware? FirstHardware(HardwareType type) => _computer.Hardware.FirstOrDefault(h => h.HardwareType == type);

    private static IEnumerable<ISensor> AllSensors(IHardware hw) =>
        hw.Sensors.Concat(hw.SubHardware.SelectMany(AllSensors));

    private ISensor? Override(string key)
    {
        if (!_overrides.TryGetValue(key, out var id) || string.IsNullOrWhiteSpace(id)) return null;
        return _computer.Hardware.SelectMany(AllSensors).FirstOrDefault(s => s.Identifier.ToString() == id);
    }

    private ISensor? Pick(string key, IHardware? hw, SensorType type, params string[] names)
    {
        if (Override(key) is { } overridden) return overridden;
        if (hw is null) return null;
        var sensors = AllSensors(hw).Where(s => s.SensorType == type).ToList();
        return ByName(sensors, type, names);
    }

    private static ISensor? ByName(IReadOnlyList<ISensor> sensors, SensorType type, params string[] names)
    {
        foreach (var name in names)
        {
            var exact = sensors.FirstOrDefault(s => s.SensorType == type && s.Value.HasValue && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact;
        }
        foreach (var name in names)
        {
            var partial = sensors.FirstOrDefault(s => s.SensorType == type && s.Value.HasValue && s.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
            if (partial is not null) return partial;
        }
        return null;
    }

    private static ISensor? FirstSensor(IHardware? hw, SensorType type) =>
        hw is null ? null : AllSensors(hw).FirstOrDefault(s => s.SensorType == type && s.Value.HasValue);

    private static ISensor? MaxSensor(IHardware? hw, SensorType type) =>
        hw is null ? null : AllSensors(hw).Where(s => s.SensorType == type && s.Value.HasValue).MaxBy(s => s.Value);

    private static float? MaxValue(IHardware? hw, SensorType type, Func<ISensor, bool> filter)
    {
        if (hw is null) return null;
        var values = AllSensors(hw).Where(s => s.SensorType == type && s.Value.HasValue && filter(s)).Select(s => s.Value!.Value).ToList();
        return values.Count > 0 ? values.Max() : null;
    }
}
