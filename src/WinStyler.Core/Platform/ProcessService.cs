using System.Diagnostics;
using System.IO;
using WinStyler.Core.Interop;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Platform;

public sealed class RunningAppInfo
{
    public required string Name { get; init; }
    public string? ExePath { get; init; }
    public string? IconPath { get; init; }
    public List<int> Pids { get; } = new();
    public List<IntPtr> Windows { get; } = new();
    public long MemoryBytes { get; set; }
    public bool HasWindows => Windows.Count > 0;
}

/// <summary>
/// Список запущенных программ: с окнами и работающих в фоне (то, что обычно
/// сидит в трее Windows: мессенджеры, лаунчеры, облака и т.п.).
/// </summary>
public static class ProcessService
{
    private static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedgewebview2.exe", "crashpad_handler.exe", "conhost.exe", "WinStyler.exe",
    };

    /// <summary>Тяжёлая работа — вызывать из фонового потока.</summary>
    public static List<RunningAppInfo> Collect(IReadOnlyList<AppWindowGroup> groups)
    {
        int session = Process.GetCurrentProcess().SessionId;
        int own = Environment.ProcessId;
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        var byExe = new Dictionary<string, List<Process>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == own || p.Id == 0 || p.SessionId != session) continue;
                var exe = NativeMethods.ProcessPath((uint)p.Id);
                if (exe == null) continue;
                if (!byExe.TryGetValue(exe, out var list)) byExe[exe] = list = new List<Process>();
                list.Add(p);
            }
            catch
            {
                // процесс уже завершился
            }
        }

        long Memory(string? exe) =>
            exe != null && byExe.TryGetValue(exe, out var list) ? list.Sum(p => { try { return p.WorkingSet64; } catch { return 0L; } }) : 0;

        var result = new List<RunningAppInfo>();
        var windowedExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var g in groups)
        {
            var info = new RunningAppInfo { Name = g.Name, ExePath = g.ExePath, IconPath = g.LaunchPath };
            info.Windows.AddRange(g.Windows);
            info.Pids.AddRange(g.Pids);
            if (g.ExePath != null)
            {
                windowedExes.Add(g.ExePath);
                if (byExe.TryGetValue(g.ExePath, out var all))
                    foreach (var p in all) if (!info.Pids.Contains(p.Id)) info.Pids.Add(p.Id);
            }
            info.MemoryBytes = Memory(g.ExePath);
            result.Add(info);
        }

        foreach (var (exe, procs) in byExe)
        {
            if (windowedExes.Contains(exe)) continue;
            if (exe.StartsWith(winDir, StringComparison.OrdinalIgnoreCase)) continue;
            if (Noise.Contains(Path.GetFileName(exe))) continue;

            var info = new RunningAppInfo { Name = WindowTracker.FriendlyName(exe), ExePath = exe, IconPath = exe };
            info.Pids.AddRange(procs.Select(p => p.Id));
            info.MemoryBytes = Memory(exe);
            result.Add(info);
        }

        return result
            .OrderByDescending(r => r.HasWindows)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static string FormatMemory(long bytes) =>
        bytes >= 1L << 30 ? L.F("{0:0.0} ГБ", bytes / (double)(1L << 30)) : L.F("{0} МБ", bytes / (1L << 20));
}
