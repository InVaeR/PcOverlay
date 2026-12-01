using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace PcOverlay;

public sealed class OverlayWindow : Window
{
    private const int HotkeyToggle = 1, HotkeyCorner = 2, HotkeyQuit = 3;
    private const uint VK_F10 = 0x79, VK_F11 = 0x7A, VK_F12 = 0x7B;

    private static readonly Brush ValueBrush = Frozen(Color.FromRgb(0xF0, 0xF0, 0xF0));
    private static readonly Brush DimBrush = Frozen(Color.FromRgb(0x9A, 0x9A, 0x9A));
    private static readonly Brush WarnBrush = Frozen(Color.FromRgb(0xFF, 0xC8, 0x3D));
    private static readonly Brush CritBrush = Frozen(Color.FromRgb(0xFF, 0x55, 0x55));
    private static readonly Brush FpsLabel = Frozen(Color.FromRgb(0x7C, 0xFC, 0x7C));
    private static readonly Brush CpuLabel = Frozen(Color.FromRgb(0x5C, 0xC8, 0xFF));
    private static readonly Brush GpuLabel = Frozen(Color.FromRgb(0xFF, 0x8C, 0x42));
    private static readonly Brush RamLabel = Frozen(Color.FromRgb(0xC8, 0x8C, 0xFF));

    private readonly OverlayConfig _config;
    private readonly string _baseDir;
    private readonly string _configPath;
    private readonly TextBlock _fpsRow = new(), _cpuRow = new(), _gpuRow = new(), _ramRow = new(), _statusRow = new();
    private readonly DispatcherTimer _uiTimer;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<int, string> _processNames = new();

    private PresentMonFpsSource? _fps;
    private string? _fpsUnavailableReason;
    private volatile SensorSnapshot? _snapshot;
    private volatile string? _sensorStatus = "Sensors: initializing...";
    private IntPtr _hwnd;
    private Task? _sensorTask;

    public OverlayWindow(OverlayConfig config, string baseDir)
    {
        _config = config;
        _baseDir = baseDir;
        _configPath = Path.Combine(baseDir, "config.json");

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "PcOverlay";

        var panel = new StackPanel();
        foreach (var row in new[] { _fpsRow, _cpuRow, _gpuRow, _ramRow, _statusRow })
        {
            row.FontFamily = new FontFamily(config.FontFamily);
            row.FontSize = config.FontSize;
            panel.Children.Add(row);
        }
        _statusRow.FontSize = config.FontSize * 0.75;
        _statusRow.Foreground = WarnBrush;

        Content = new Border
        {
            Background = Frozen(Color.FromArgb((byte)(Math.Clamp(config.BackgroundOpacity, 0, 1) * 255), 0, 0, 0)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 6, 10, 6),
            Child = panel,
        };

        SourceInitialized += OnSourceInitialized;
        SizeChanged += (_, _) => Reposition();
        Closed += OnClosed;

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(100, config.UiIntervalMs)) };
        _uiTimer.Tick += (_, _) => Refresh();

        StartFps();
        _sensorTask = Task.Run(() => SensorLoop(_cts.Token));
        _uiTimer.Start();
        Refresh();
    }

    private void StartFps()
    {
        if (!_config.ShowFps) return;
        var exe = PresentMonFpsSource.Locate(_baseDir, _config.PresentMonPath);
        if (exe is null)
        {
            _fpsUnavailableReason = "PresentMon.exe not found in tools\\";
            Log.Error(_fpsUnavailableReason);
            return;
        }
        try
        {
            _fps = new PresentMonFpsSource();
            _fps.Start(exe);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "PresentMon start");
            _fpsUnavailableReason = "PresentMon failed to start, see log.txt";
            _fps = null;
        }
    }

    private void SensorLoop(CancellationToken ct)
    {
        HardwareMonitor? monitor = null;
        try
        {
            monitor = new HardwareMonitor(_config.SensorOverrides);
            _sensorStatus = null;
            var reads = 0;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    _snapshot = monitor.Read();
                    // Some sensors only get values after the second update.
                    if (++reads == 2)
                    {
                        var dumpPath = Path.Combine(_baseDir, "sensors.txt");
                        monitor.DumpSensors(dumpPath);
                        Log.Info($"Sensor dump written: {dumpPath}");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Sensor read");
                }
                ct.WaitHandle.WaitOne(Math.Max(250, _config.SensorIntervalMs));
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "LibreHardwareMonitor init");
            _sensorStatus = "Sensors failed to initialize, see log.txt";
        }
        finally
        {
            monitor?.Dispose();
        }
    }

    private void Refresh()
    {
        var s = _snapshot;
        var c = _config;

        SetVisible(_fpsRow, c.ShowFps);
        SetVisible(_cpuRow, c.ShowCpu);
        SetVisible(_gpuRow, c.ShowGpu);
        SetVisible(_ramRow, c.ShowRam);

        if (c.ShowFps) RenderFps();

        if (c.ShowCpu)
        {
            Render(_cpuRow, "CPU ", CpuLabel,
                Load(s?.CpuLoad), Temp(s?.CpuTemp), Num(s?.CpuPower, "0", "W"), Ghz(s?.CpuClockMhz));
        }
        if (c.ShowGpu)
        {
            Render(_gpuRow, "GPU ", GpuLabel,
                Load(s?.GpuLoad), Temp(s?.GpuTemp), Num(s?.GpuPower, "0", "W"), Ghz(s?.GpuClockMhz),
                s?.GpuMemUsedMb is { } mb ? ($"VRAM {mb / 1024:0.0}G", ValueBrush) : (null, null));
        }
        if (c.ShowRam)
        {
            var used = s?.RamUsedGb;
            var total = used + s?.RamAvailableGb;
            Render(_ramRow, "RAM ", RamLabel,
                used is null ? ("n/a", DimBrush) : ($"{used:0.0}/{total:0.0} GB", used / total * 100 >= c.LoadWarn ? WarnBrush : ValueBrush));
        }

        var status = _sensorStatus ?? (s is not null && s.CpuTemp is null ? "CPU temp n/a: install PawnIO driver (see README)" : null);
        status ??= _fps?.Status;
        _statusRow.Text = status ?? "";
        SetVisible(_statusRow, status is not null);

        if (_hwnd != IntPtr.Zero && IsVisible)
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    private void RenderFps()
    {
        if (_fps is null)
        {
            Render(_fpsRow, "FPS ", FpsLabel, ("n/a", DimBrush), (_fpsUnavailableReason, DimBrush));
            return;
        }

        var pid = Native.GetForegroundProcessId();
        var stats = pid > 0 ? _fps.GetStats(pid) : null;
        if (stats is not { } f)
        {
            Render(_fpsRow, "FPS ", FpsLabel, ("--", DimBrush), (ProcessName(pid), DimBrush));
            return;
        }

        Render(_fpsRow, "FPS ", FpsLabel,
            ($"{f.Fps,4:0}", ValueBrush),
            ($"1% {f.OnePercentLowFps:0}", ValueBrush),
            ($"{f.FrameTimeMs:0.0}ms", ValueBrush),
            (ProcessName(pid), DimBrush));
    }

    private (string?, Brush?) Load(float? v) => v is null ? ("n/a", DimBrush) : ($"{v,3:0}%", v >= _config.LoadWarn ? WarnBrush : ValueBrush);

    private (string?, Brush?) Temp(float? v)
    {
        if (v is null) return ("--°C", DimBrush);
        var brush = v >= _config.TempCrit ? CritBrush : v >= _config.TempWarn ? WarnBrush : ValueBrush;
        return ($"{v,3:0}°C", brush);
    }

    private static (string?, Brush?) Num(float? v, string format, string unit) =>
        v is null ? (null, null) : ($"{v.Value.ToString(format, CultureInfo.InvariantCulture)}{unit}", ValueBrush);

    private static (string?, Brush?) Ghz(float? mhz) =>
        mhz is null or <= 0 ? (null, null) : ($"{(mhz.Value / 1000).ToString("0.00", CultureInfo.InvariantCulture)}GHz", ValueBrush);

    private static void Render(TextBlock row, string label, Brush labelBrush, params (string? text, Brush? brush)[] parts)
    {
        row.Inlines.Clear();
        row.Inlines.Add(new Run(label) { Foreground = labelBrush, FontWeight = FontWeights.Bold });
        foreach (var (text, brush) in parts)
        {
            if (string.IsNullOrEmpty(text)) continue;
            row.Inlines.Add(new Run(" " + text + " ") { Foreground = brush ?? ValueBrush });
        }
    }

    private string? ProcessName(int pid)
    {
        if (pid <= 0) return null;
        if (_processNames.TryGetValue(pid, out var name)) return name;
        try
        {
            using var p = Process.GetProcessById(pid);
            name = p.ProcessName;
        }
        catch
        {
            name = $"pid {pid}";
        }
        if (_processNames.Count > 256) _processNames.Clear();
        _processNames[pid] = name;
        return name;
    }

    private static void SetVisible(UIElement e, bool visible) => e.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;

        var ex = (long)Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
        ex |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));

        HwndSource.FromHwnd(_hwnd)!.AddHook(WndProc);
        const uint mods = Native.MOD_CONTROL | Native.MOD_SHIFT | Native.MOD_NOREPEAT;
        RegisterHotkey(HotkeyToggle, mods, VK_F10, "Ctrl+Shift+F10");
        RegisterHotkey(HotkeyCorner, mods, VK_F11, "Ctrl+Shift+F11");
        RegisterHotkey(HotkeyQuit, mods, VK_F12, "Ctrl+Shift+F12");

        Reposition();
    }

    private void RegisterHotkey(int id, uint mods, uint vk, string name)
    {
        if (!Native.RegisterHotKey(_hwnd, id, mods, vk))
            Log.Error($"Hotkey {name} is taken by another app (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != Native.WM_HOTKEY) return IntPtr.Zero;
        handled = true;
        switch (wParam.ToInt32())
        {
            case HotkeyToggle:
                Visibility = IsVisible ? Visibility.Hidden : Visibility.Visible;
                break;
            case HotkeyCorner:
                _config.Corner = (OverlayCorner)(((int)_config.Corner + 1) % 4);
                _config.Save(_configPath);
                Reposition();
                break;
            case HotkeyQuit:
                Close();
                break;
        }
        return IntPtr.Zero;
    }

    // Uses the full primary screen (not work area) so it lines up with fullscreen games.
    private void Reposition()
    {
        var m = _config.Margin;
        var w = ActualWidth;
        var h = ActualHeight;
        var sw = SystemParameters.PrimaryScreenWidth;
        var sh = SystemParameters.PrimaryScreenHeight;

        (Left, Top) = _config.Corner switch
        {
            OverlayCorner.TopRight => (sw - w - m, m),
            OverlayCorner.BottomRight => (sw - w - m, sh - h - m),
            OverlayCorner.BottomLeft => (m, sh - h - m),
            _ => (m, m),
        };
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _uiTimer.Stop();
        if (_hwnd != IntPtr.Zero)
        {
            Native.UnregisterHotKey(_hwnd, HotkeyToggle);
            Native.UnregisterHotKey(_hwnd, HotkeyCorner);
            Native.UnregisterHotKey(_hwnd, HotkeyQuit);
        }
        _cts.Cancel();
        _fps?.Dispose();
        try { _sensorTask?.Wait(TimeSpan.FromSeconds(3)); } catch { }
        Log.Info("PcOverlay stopped");
        Application.Current.Shutdown();
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
