using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using WinStyler.Core.Interop;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Platform;

/// <summary>Группа открытых окон одного приложения.</summary>
public sealed class AppWindowGroup
{
    public required string PrimaryKey { get; init; }
    /// <summary>Чем запускать приложение (exe или shell:AppsFolder\AUMID).</summary>
    public required string LaunchPath { get; init; }
    public string? ExePath { get; init; }
    public string Name { get; set; } = "";
    public HashSet<string> Keys { get; } = new();
    public HashSet<int> Pids { get; } = new();
    public List<IntPtr> Windows { get; } = new();
}

/// <summary>Находит окна, которые Windows показывает в Alt+Tab, и группирует их по приложениям.</summary>
public sealed class WindowTracker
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
            try { Consider(h, ownPid, groups, seenPids, seenWindows); }
            catch { /* пропускаем окна, о которых не удалось ничего узнать */ }
            return true;
        }, IntPtr.Zero);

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
            primary = "aumid:" + info.Aumid.ToLowerInvariant();
            launch = @"shell:AppsFolder\" + info.Aumid;
            name = info.Name;
        }
        else if (frameHost)
        {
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
            group = new AppWindowGroup
            {
                PrimaryKey = primary,
                LaunchPath = launch,
                ExePath = frameHost ? null : info.Exe,
                Name = name,
            };
            groups[primary] = group;
        }
        group.Keys.Add(primary);
        if (!frameHost) group.Keys.Add("exe:" + info.Exe.ToLowerInvariant());
        if (winAumid != null) group.Keys.Add("aumid:" + winAumid.ToLowerInvariant());
        group.Pids.Add((int)pid);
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

    /// <summary>Понятное имя программы, которой принадлежит окно.</summary>
    public string NameForWindow(IntPtr h)
    {
        string cls = NativeMethods.GetClass(h);
        if (cls is "Progman" or "WorkerW") return L.T("Рабочий стол");
        NativeMethods.GetWindowThreadProcessId(h, out uint pid);
        var info = GetProcInfo(pid);
        if (info.Exe != null && info.Exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            return NativeMethods.GetText(h);
        if (info.Exe != null && info.Exe.EndsWith(@"\explorer.exe", StringComparison.OrdinalIgnoreCase))
            return L.T("Проводник");
        return string.IsNullOrWhiteSpace(info.Name) ? NativeMethods.GetText(h) : info.Name;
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

        var info = new ProcInfo(exe, aumid, exe != null ? FriendlyName(exe) : "");
        _procCache[pid] = info;
        return info;
    }

    private static readonly Dictionary<string, string> NameCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Название программы из свойств exe-файла ("Google Chrome", а не "chrome").</summary>
    public static string FriendlyName(string exe)
    {
        lock (NameCache)
        {
            if (NameCache.TryGetValue(exe, out var cached)) return cached;
        }
        string name = Path.GetFileNameWithoutExtension(exe);
        try
        {
            var desc = FileVersionInfo.GetVersionInfo(exe).FileDescription;
            if (!string.IsNullOrWhiteSpace(desc)) name = desc.Trim();
        }
        catch
        {
            // Нет доступа к файлу — оставим имя файла.
        }
        lock (NameCache) NameCache[exe] = name;
        return name;
    }

    private static readonly Guid IID_IPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    private static readonly Guid PKEY_AppUserModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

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
                    if (pv.vt == 31 && pv.p != IntPtr.Zero) result = Marshal.PtrToStringUni(pv.p);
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

    /// <summary>
    /// Окна самой Windows во весь экран, которые не программа: переключатель Alt+Tab и «Представление задач»
    /// (Win 11 — XamlExplorerHostIslandWindow, Win 10 — MultitaskingViewFrame), «Пуск», поиск, центр уведомлений.
    /// Раньше Alt+Tab считался полноэкранной игрой — и закреплённая сочетанием строка меню уезжала.
    /// </summary>
    private static bool IsShellOverlay(string cls, uint pid)
    {
        if (cls is "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame" or "TaskSwitcherWnd" or "TaskSwitcherOverlayWnd" or "ForegroundStaging")
            return true;
        if (cls != "Windows.UI.Core.CoreWindow") return false;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            return p.ProcessName.ToLowerInvariant() is "explorer" or "shellexperiencehost" or "startmenuexperiencehost" or "searchhost" or "searchapp";
        }
        catch { return false; }
    }

    /// <summary>Открыто ли на переднем плане полноэкранное приложение (игра, видео).</summary>
    public static bool IsForegroundFullscreen()
    {
        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == Environment.ProcessId) return false;

        string cls = NativeMethods.GetClass(fg);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
        if (IsShellOverlay(cls, pid)) return false;
        // Игры в эксклюзивном полноэкранном режиме (Direct3D) и режим презентации.
        if (NativeMethods.SHQueryUserNotificationState(out int quns) == 0 && quns is 3 or 4) return true;

        // Браузер в полноэкранном режиме остаётся «развёрнутым» (IsZoomed = true), но теряет заголовок.
        // Обычное развёрнутое окно заголовок сохраняет — его полноэкранным не считаем.
        long style = NativeMethods.GetWindowLongPtr(fg, -16 /* GWL_STYLE */).ToInt64();
        if ((style & 0x00C00000 /* WS_CAPTION */) == 0x00C00000 && NativeMethods.IsZoomed(fg)) return false;

        if (!NativeMethods.GetWindowRect(fg, out var r)) return false;
        var mon = NativeMethods.MonitorFromWindow(fg, 2);
        var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(mon, ref mi)) return false;

        return r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top
            && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
    }
}

/// <summary>
/// Общий для всех модулей наблюдатель за окнами: раз в 0.7 с обновляет список
/// открытых программ и следит за полноэкранными приложениями.
/// </summary>
public static class WindowWatcher
{
    public static WindowTracker Tracker { get; } = new();
    public static IReadOnlyList<AppWindowGroup> Groups { get; private set; } = Array.Empty<AppWindowGroup>();
    public static bool FullscreenActive { get; private set; }

    public static event Action? Updated;
    public static event Action? FullscreenChanged;

    private static DispatcherTimer? _timer;

    public static void Start()
    {
        if (_timer != null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        // Полноэкранный режим проверяем чаще: проверка дешёвая, а строка меню поверх видео заметна сразу.
        _fsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _fsTimer.Tick += (_, _) => RefreshFullscreen();
        _fsTimer.Start();
        Refresh();
    }

    private static DispatcherTimer? _fsTimer;

    /// <summary>Перепроверить, не открыто ли полноэкранное окно (видео, игра).</summary>
    public static void RefreshFullscreen()
    {
        bool fs;
        try { fs = WindowTracker.IsForegroundFullscreen(); }
        catch { return; }
        if (fs != FullscreenActive)
        {
            FullscreenActive = fs;
            FullscreenChanged?.Invoke();
        }
    }

    public static void Refresh()
    {
        try { Groups = Tracker.Scan(); }
        catch { /* в следующий раз */ }

        RefreshFullscreen();
        Updated?.Invoke();
    }
}

/// <summary>Следит за сменой активного окна (без опроса — через системный хук).</summary>
public sealed class ForegroundWatcher : IDisposable
{
    private readonly NativeMethods.WinEventDelegate _proc; // держим ссылку, чтобы GC не собрал
    private readonly IntPtr _hook;

    /// <summary>Активное окно сменилось (окна самого WinStyler игнорируются).</summary>
    public event Action<IntPtr>? Changed;

    public IntPtr Current { get; private set; }

    public ForegroundWatcher()
    {
        _proc = OnEvent;
        _hook = NativeMethods.SetWinEventHook(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _proc, 0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT);
        Update(NativeMethods.GetForegroundWindow());
    }

    private void OnEvent(IntPtr hook, uint type, IntPtr hwnd, int idObject, int idChild, uint thread, uint time) => Update(hwnd);

    private void Update(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == Environment.ProcessId) return;
        Current = hwnd;
        Changed?.Invoke(hwnd);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_hook);
    }
}
