using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace PcOverlay;

public readonly record struct FpsStats(double Fps, double OnePercentLowFps, double FrameTimeMs);

// Runs PresentMon console app and parses its CSV stream (ETW-based, no injection into games).
public sealed class PresentMonFpsSource : IDisposable
{
    private const double AverageWindowMs = 1000;
    private const double LowsWindowMs = 10000;
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(3);
    private static readonly string[] FrameTimeColumns = { "MsBetweenPresents", "FrameTime", "MsBetweenAppStart" };

    private readonly object _sync = new();
    private readonly Dictionary<int, FrameHistory> _byPid = new();
    private Process? _process;
    private bool _disposed;

    public string? Status { get; private set; }

    public static string? Locate(string baseDir, string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var full = Path.IsPathRooted(configuredPath) ? configuredPath : Path.Combine(baseDir, configuredPath);
            return File.Exists(full) ? full : null;
        }
        foreach (var dir in new[] { Path.Combine(baseDir, "tools"), baseDir })
        {
            if (!Directory.Exists(dir)) continue;
            var found = Directory.GetFiles(dir, "PresentMon*.exe").OrderByDescending(f => f).FirstOrDefault();
            if (found is not null) return found;
        }
        return null;
    }

    public void Start(string exePath)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "--output_stdout", "--no_console_stats", "--v1_metrics",
                                    "--session_name", "PcOverlay", "--stop_existing_session" })
        {
            psi.ArgumentList.Add(arg);
        }

        _process = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start returned null");
        Native.TieLifetimeToCurrentProcess(_process);
        _process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Info($"PresentMon: {e.Data}"); };
        _process.BeginErrorReadLine();
        Log.Info($"PresentMon started: {exePath} (pid {_process.Id})");

        new Thread(ReadLoop) { IsBackground = true, Name = "PresentMon reader" }.Start(_process);
    }

    public FpsStats? GetStats(int pid)
    {
        lock (_sync)
        {
            if (!_byPid.TryGetValue(pid, out var h) || DateTime.UtcNow - h.LastReceivedUtc > StaleAfter) return null;
            return h.Compute();
        }
    }

    private void ReadLoop(object? state)
    {
        var process = (Process)state!;
        try
        {
            var reader = process.StandardOutput;
            int pidIdx = -1, msIdx = -1;
            string? line;

            while ((line = reader.ReadLine()) is not null)
            {
                var cols = line.Split(',');
                if (pidIdx < 0)
                {
                    pidIdx = Array.FindIndex(cols, c => c.Trim().Equals("ProcessID", StringComparison.OrdinalIgnoreCase));
                    foreach (var name in FrameTimeColumns)
                    {
                        msIdx = Array.FindIndex(cols, c => c.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));
                        if (msIdx >= 0) break;
                    }
                    if (pidIdx >= 0 && msIdx >= 0)
                    {
                        Log.Info($"PresentMon header OK: pid col {pidIdx}, frametime col '{cols[msIdx]}'");
                        Status = null;
                    }
                    else
                    {
                        pidIdx = -1;
                        Log.Info($"PresentMon non-header line: {line}");
                    }
                    continue;
                }

                if (cols.Length <= Math.Max(pidIdx, msIdx)) continue;
                if (!int.TryParse(cols[pidIdx], out var pid)) continue;
                if (!double.TryParse(cols[msIdx], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) || ms <= 0) continue;
                Add(pid, ms);
            }
        }
        catch (Exception ex)
        {
            if (!_disposed) Log.Error(ex, "PresentMon reader");
        }

        if (!_disposed)
        {
            var code = process.HasExited ? process.ExitCode.ToString() : "?";
            Status = $"PresentMon exited (code {code}), see log.txt";
            Log.Error(Status);
        }
    }

    private void Add(int pid, double ms)
    {
        lock (_sync)
        {
            if (!_byPid.TryGetValue(pid, out var h))
            {
                h = new FrameHistory();
                _byPid[pid] = h;
                foreach (var stale in _byPid.Where(kv => DateTime.UtcNow - kv.Value.LastReceivedUtc > TimeSpan.FromSeconds(30)).Select(kv => kv.Key).ToList())
                    _byPid.Remove(stale);
            }
            h.Add(ms);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        try
        {
            if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to stop PresentMon");
        }
        _process?.Dispose();
    }

    private sealed class FrameHistory
    {
        private readonly Queue<double> _frames = new();
        private double _sumMs;

        public DateTime LastReceivedUtc { get; private set; } = DateTime.UtcNow;

        public void Add(double ms)
        {
            _frames.Enqueue(ms);
            _sumMs += ms;
            while (_sumMs > LowsWindowMs && _frames.Count > 1) _sumMs -= _frames.Dequeue();
            LastReceivedUtc = DateTime.UtcNow;
        }

        // Uses frame durations, not arrival time: PresentMon delivers rows in batches.
        public FpsStats? Compute()
        {
            if (_frames.Count == 0) return null;
            var all = _frames.ToArray();

            double sum = 0;
            int count = 0;
            for (int i = all.Length - 1; i >= 0 && sum < AverageWindowMs; i--)
            {
                sum += all[i];
                count++;
            }
            var avgMs = sum / count;

            Array.Sort(all);
            var p99Ms = all[Math.Min(all.Length - 1, (int)Math.Ceiling(all.Length * 0.99) - 1)];

            return new FpsStats(1000.0 / avgMs, 1000.0 / p99Ms, avgMs);
        }
    }
}
