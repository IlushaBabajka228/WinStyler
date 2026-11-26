using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using WinStyler.Dock.Interop;

namespace WinStyler.Dock.Services;

/// <summary>Группа открытых окон одного приложения.</summary>
internal sealed class AppWindowGroup
{
    public required string PrimaryKey { get; init; }
    /// <summary>Чем запускать приложение (exe или shell:AppsFolder\AUMID).</summary>
    public required string LaunchPath { get; init; }
    public string Name { get; set; } = "";
    public HashSet<string> Keys { get; } = new();
    public List<IntPtr> Windows { get; } = new();
}

/// <summary>Находит все окна, которые Windows показывает в Alt+Tab, и группирует их по приложениям.</summary>
internal sealed class WindowTracker
{
    private sealed record ProcInfo(string? Exe, string? Aumid, string Name);

    private readonly Dictionary<uint, ProcInfo> _procCache = new();
    private readonly Dictionary<IntPtr, string?> _windowAumidCache = new();

    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
    };

    public List<AppWindowGroup> Scan()
    {
        uint ownPid = (uint)Environment.ProcessId;
        var groups = new Dictionary<string, AppWindowGroup>();
        var seenPids = new HashSet<uint>();
        var seenWindows = new HashSet<IntPtr>();

        NativeMethods.EnumWindows((h, _) =>
        {
            try
            {
                Consider(h, ownPid, groups, seenPids, seenWindows);
            }
            catch
            {
                // Пропускаем окна, о которых не удалось ничего узнать.
            }
            return true;
        }, IntPtr.Zero);

        // Чистим кэши от закрытых процессов/окон.
        foreach (var pid in _procCache.Keys.Where(p => !seenPids.Contains(p)).ToList()) _procCache.Remove(pid);
        foreach (var h in _windowAumidCache.Keys.Where(w => !seenWindows.Contains(w)).ToList()) _windowAumidCache.Remove(h);

        return groups.Values.ToList();
    }

    private void Consider(IntPtr h, uint ownPid, Dictionary<string, AppWindowGroup> groups,
        HashSet<uint> seenPids, HashSet<IntPtr> seenWindows)
    {
        if (!IsAltTabWindow(h)) return;

        NativeMethods.GetWindowThreadProcessId(h, out uint pid);
        if (pid == ownPid) return;
        seenPids.Add(pid);
        seenWindows.Add(h);

        var info = GetProcInfo(pid);
        if (info.Exe == null) return;

        string? winAumid = GetWindowAumid(h);
        bool frameHost = info.Exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);

        string primary, launch, name;
        if (info.Aumid != null)
        {
            // Приложение из Microsoft Store (Блокнот, Калькулятор, Терминал...)
            primary = "aumid:" + info.Aumid.ToLowerInvariant();
            launch = @"shell:AppsFolder\" + info.Aumid;
            name = info.Name;
        }
        else if (frameHost)
        {
            // Старые UWP-приложения живут в чужом процессе-обёртке.
            if (winAumid == null) return;
            primary = "aumid:" + winAumid.ToLowerInvariant();
            launch = @"shell:AppsFolder\" + winAumid;
            name = NativeMethods.GetText(h);
        }
        else
        {
            primary = "exe:" + info.Exe.ToLowerInvariant();
            launch = info.Exe;
            name = info.Name;
        }

        if (!groups.TryGetValue(primary, out var group))
        {
            group = new AppWindowGroup { PrimaryKey = primary, LaunchPath = launch, Name = name };
            groups[primary] = group;
        }
        group.Keys.Add(primary);
        if (!frameHost) group.Keys.Add("exe:" + info.Exe.ToLowerInvariant());
        if (winAumid != null) group.Keys.Add("aumid:" + winAumid.ToLowerInvariant());
        group.Windows.Add(h);
    }

    public static bool IsAltTabWindow(IntPtr h)
    {
        if (!NativeMethods.IsWindowVisible(h)) return false;
        if (NativeMethods.GetWindow(h, NativeMethods.GW_OWNER) != IntPtr.Zero) return false;

        long ex = NativeMethods.GetWindowLongPtr(h, NativeMethods.GWL_EXSTYLE).ToInt64();
        if ((ex & NativeMethods.WS_EX_TOOLWINDOW) != 0 && (ex & NativeMethods.WS_EX_APPWINDOW) == 0) return false;

        if (NativeMethods.DwmGetWindowAttribute(h, NativeMethods.DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0)
            return false;

        if (NativeMethods.GetWindowTextLength(h) == 0) return false;
        return !IgnoredClasses.Contains(NativeMethods.GetClass(h));
    }

    private ProcInfo GetProcInfo(uint pid)
    {
        if (_procCache.TryGetValue(pid, out var cached)) return cached;

        string? exe = null, aumid = null;
        IntPtr hp = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hp != IntPtr.Zero)
        {
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (NativeMethods.QueryFullProcessImageName(hp, 0, sb, ref size)) exe = sb.ToString();

                uint len = 512;
                var idSb = new StringBuilder((int)len);
                if (NativeMethods.GetApplicationUserModelId(hp, ref len, idSb) == 0) aumid = idSb.ToString();
            }
            finally
            {
                NativeMethods.CloseHandle(hp);
            }
        }

        string name = exe != null ? Path.GetFileNameWithoutExtension(exe) : "";
        if (exe != null)
        {
            try
            {
                var desc = FileVersionInfo.GetVersionInfo(exe).FileDescription;
                if (!string.IsNullOrWhiteSpace(desc)) name = desc.Trim();
            }
            catch
            {
                // Нет доступа к файлу — оставим имя файла.
            }
        }

        var info = new ProcInfo(exe, aumid, name);
        _procCache[pid] = info;
        return info;
    }

    private static readonly Guid IID_IPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    private static readonly Guid PKEY_AppUserModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

    /// <summary>AppUserModelID окна — по нему Windows группирует окна на панели задач.</summary>
    private string? GetWindowAumid(IntPtr h)
    {
        if (_windowAumidCache.TryGetValue(h, out var cached)) return cached;

        string? result = null;
        var iid = IID_IPropertyStore;
        if (NativeMethods.SHGetPropertyStoreForWindow(h, ref iid, out var store) == 0 && store != null)
        {
            try
            {
                var key = new NativeMethods.PROPERTYKEY { fmtid = PKEY_AppUserModel, pid = 5 };
                if (store.GetValue(ref key, out var pv) == 0)
                {
                    if (pv.vt == 31 /* VT_LPWSTR */ && pv.p != IntPtr.Zero)
                        result = Marshal.PtrToStringUni(pv.p);
                    NativeMethods.PropVariantClear(ref pv);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }

        _windowAumidCache[h] = result;
        return result;
    }

    /// <summary>Открыто ли сейчас на переднем плане полноэкранное приложение (игра, видео).</summary>
    public static bool IsForegroundFullscreen(IntPtr ownWindow)
    {
        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == ownWindow) return false;

        string cls = NativeMethods.GetClass(fg);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
        if (NativeMethods.IsZoomed(fg)) return false; // просто развёрнутое окно — не полноэкранное

        if (!NativeMethods.GetWindowRect(fg, out var r)) return false;
        var mon = NativeMethods.MonitorFromWindow(fg, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(mon, ref mi)) return false;

        return r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top
            && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
    }
}
