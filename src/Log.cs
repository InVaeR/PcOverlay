using System.IO;

namespace PcOverlay;

public static class Log
{
    private static readonly object Sync = new();
    private static string? _path;

    public static void Init(string path)
    {
        _path = path;
        try { File.WriteAllText(path, $"[{DateTime.Now:HH:mm:ss}] PcOverlay started{Environment.NewLine}"); }
        catch { _path = null; }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Error(string message) => Write("ERROR", message);
    public static void Error(Exception ex, string context) => Write("ERROR", $"{context}: {ex}");

    private static void Write(string level, string message)
    {
        if (_path is null) return;
        lock (Sync)
        {
            try { File.AppendAllText(_path, $"[{DateTime.Now:HH:mm:ss}] {level} {message}{Environment.NewLine}"); }
            catch { }
        }
    }
}
