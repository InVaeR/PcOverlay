using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcOverlay;

public enum OverlayCorner { TopLeft, TopRight, BottomRight, BottomLeft }

public sealed class OverlayConfig
{
    public OverlayCorner Corner { get; set; } = OverlayCorner.TopLeft;
    public double Margin { get; set; } = 12;
    public string FontFamily { get; set; } = "Consolas";
    public double FontSize { get; set; } = 15;
    public double BackgroundOpacity { get; set; } = 0.55;

    public int SensorIntervalMs { get; set; } = 1000;
    public int UiIntervalMs { get; set; } = 500;

    public bool ShowFps { get; set; } = true;
    public bool ShowCpu { get; set; } = true;
    public bool ShowGpu { get; set; } = true;
    public bool ShowRam { get; set; } = true;

    public double TempWarn { get; set; } = 80;
    public double TempCrit { get; set; } = 90;
    public double LoadWarn { get; set; } = 90;

    public string? PresentMonPath { get; set; }

    // Keys: CpuLoad, CpuTemp, CpuPower, CpuClock, GpuLoad, GpuTemp, GpuPower, GpuClock, GpuMem, RamUsed, RamAvailable.
    // Values: sensor identifiers from sensors.txt, e.g. "/amdcpu/0/temperature/2".
    public Dictionary<string, string> SensorOverrides { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static OverlayConfig LoadOrCreate(string path)
    {
        if (File.Exists(path))
        {
            try
            {
                return JsonSerializer.Deserialize<OverlayConfig>(File.ReadAllText(path), JsonOptions) ?? new OverlayConfig();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "config.json is invalid, using defaults");
                return new OverlayConfig();
            }
        }

        var config = new OverlayConfig();
        config.Save(path);
        return config;
    }

    public void Save(string path)
    {
        try { File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions)); }
        catch (Exception ex) { Log.Error(ex, "Failed to save config.json"); }
    }
}
