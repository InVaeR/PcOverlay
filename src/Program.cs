using System.IO;
using System.Windows;

namespace PcOverlay;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        using var mutex = new Mutex(true, "PcOverlay.SingleInstance", out var isFirstInstance);
        if (!isFirstInstance) return;

        var baseDir = AppContext.BaseDirectory;
        Log.Init(Path.Combine(baseDir, "log.txt"));
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error($"Unhandled: {e.ExceptionObject}");

        var config = OverlayConfig.LoadOrCreate(Path.Combine(baseDir, "config.json"));

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Error(e.Exception, "UI thread");
            e.Handled = true;
        };
        app.Run(new OverlayWindow(config, baseDir));
    }
}
