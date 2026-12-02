using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using WinStyler.Core.Interop;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;

namespace WinStyler.Modules.Finder;

/// <summary>
/// Программы (CapCut, браузеры, торрент-клиенты) открывают папки через Проводник Windows — «Показать в папке».
/// Ловим появление такого окна, сразу прячем, узнаём папку и выделенный файл и открываем их в нашем Проводнике.
/// Не обычные папки (Панель управления, «Этот компьютер», сеть) остаются в Проводнике Windows.
/// </summary>
public static class ExplorerRedirect
{
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    private static IntPtr _hook;
    private static WinEventProc? _proc;
    private static readonly HashSet<IntPtr> _handled = new();

    /// <summary>До этого момента окна Проводника не перехватываем (пользователь сам попросил Проводник Windows).</summary>
    public static DateTime BypassUntil { get; set; }

    public static void Apply()
    {
        bool on = SettingsStore.Current.Explorer.ReplaceSystemWindows;
        if (on && _hook == IntPtr.Zero)
        {
            _proc = OnEvent;
            _hook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT);
        }
        else if (!on && _hook != IntPtr.Zero)
        {
            UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }
    }

    public static void Stop()
    {
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
    }

    /// <summary>Открыть именно Проводник Windows (без перехвата).</summary>
    public static void OpenSystem(string? target = null, string? args = null)
    {
        BypassUntil = DateTime.Now.AddSeconds(4);
        ShellActions.Open(target ?? "explorer.exe", args);
    }

    private static void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return;
        if (NativeMethods.GetClass(hwnd) != "CabinetWClass") return;
        if (DateTime.Now < BypassUntil || !_handled.Add(hwnd)) return;
        if (!SettingsStore.Current.Explorer.ReplaceSystemWindows) return;

        // Прячем сразу, пока человек его не увидел; не получится распознать папку — покажем обратно.
        NativeMethods.ShowWindow(hwnd, 0 /* SW_HIDE */);
        var started = DateTime.Now;
        string? folder = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        timer.Tick += (_, _) =>
        {
            double ms = (DateTime.Now - started).TotalMilliseconds;
            var (location, selected, isFileSystem) = Inspect(hwnd);
            if (location != null) folder ??= location;

            // Не папка на диске (Панель управления, «Этот компьютер») — отдаём Windows; ждём чуть-чуть: окно могло ещё не перейти по адресу.
            bool give = ms > 2500 || (location != null && !isFileSystem && ms > 600);
            if (give || folder != null && (selected != null || ms > 700))
                ForgetLater(hwnd);
            if (give)
            {
                timer.Stop();
                Restore(hwnd);
                return;
            }
            // Папку знаем; выделение после «/select» появляется чуть позже — ждём его немного.
            if (folder != null && (selected != null || ms > 700))
            {
                timer.Stop();
                ShellActions.Close(hwnd);
                try
                {
                    var w = Finder.Open(folder);
                    if (selected != null) w.Navigate(folder, select: selected);
                    Launcher.Launcher.ForceForeground(w);
                }
                catch
                {
                    BypassUntil = DateTime.Now.AddSeconds(4);
                    ShellActions.Open(folder);
                }
            }
        };
        timer.Start();
    }

    private static void ForgetLater(IntPtr hwnd)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        t.Tick += (_, _) => { t.Stop(); _handled.Remove(hwnd); };
        t.Start();
    }

    private static void Restore(IntPtr hwnd)
    {
        if (!NativeMethods.IsWindow(hwnd)) return;
        NativeMethods.ShowWindow(hwnd, 5 /* SW_SHOW */);
        ShellActions.FocusWindow(hwnd);
    }

    /// <summary>Какая папка открыта в окне Проводника и что в нём выделено.</summary>
    private static (string? Location, string? Selected, bool FileSystem) Inspect(IntPtr hwnd)
    {
        if (!NativeMethods.IsWindow(hwnd)) return (null, null, false);
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return (null, null, false);
            dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                foreach (dynamic w in shell.Windows())
                {
                    long h;
                    try { h = Convert.ToInt64(w.HWND); } catch { continue; }
                    if (h != hwnd.ToInt64()) continue;
                    string url = "";
                    try { url = w.LocationURL ?? ""; } catch { /* ещё не готово */ }
                    string? path = null;
                    try { path = w.Document?.Folder?.Self?.Path as string; } catch { /* ignore */ }
                    if (string.IsNullOrEmpty(url) && string.IsNullOrEmpty(path)) return (null, null, false);
                    string? local = null;
                    if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                    {
                        try { local = new Uri(url).LocalPath; } catch { /* ignore */ }
                    }
                    else if (path != null && path.Length > 2 && (path[1] == ':' || path.StartsWith(@"\\")) && Directory.Exists(path)) local = path;
                    if (local == null) return (path ?? url, null, false);

                    string? selected = null;
                    try
                    {
                        foreach (dynamic item in w.Document.SelectedItems())
                        {
                            selected = item.Path as string;
                            break;
                        }
                    }
                    catch { /* ignore */ }
                    return (local, selected, true);
                }
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
        catch { /* Shell занят — попробуем на следующем тике */ }
        return (null, null, false);
    }

    private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);
}
