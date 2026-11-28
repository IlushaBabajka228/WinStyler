using System.Runtime.InteropServices;
using System.Windows.Threading;
using WinStyler.Core.Interop;
using WinStyler.Core.Settings;

namespace WinStyler.Core.Platform;

/// <summary>
/// Уведомления Steam («Друг в сети», «Играет в …») Steam ставит над панелью задач Windows.
/// Мы её прячем, но Windows всё равно сообщает её место (низ экрана, ~48 px), и уведомление
/// висит в воздухе. Сдвигаем такие окна вниз на высоту спрятанной панели — как будто её нет.
/// </summary>
public static class ToastPlacement
{
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    private const uint ABM_GETTASKBARPOS = 5;
    private const uint ABE_BOTTOM = 3;

    private static readonly NativeMethods.WinEventDelegate ShowProc = OnShow;      // держим ссылки от GC
    private static readonly NativeMethods.WinEventDelegate MoveProc = OnMove;
    private static IntPtr _showHook;
    private static readonly Dictionary<uint, IntPtr> _moveHooks = new();         // процесс → подписка на перемещения
    private static readonly HashSet<IntPtr> _toasts = new();

    public static void Start()
    {
        if (_showHook != IntPtr.Zero) return;
        _showHook = NativeMethods.SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, ShowProc, 0, 0, 0 /* OUTOFCONTEXT */);
    }

    public static void Stop()
    {
        if (_showHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_showHook);
        _showHook = IntPtr.Zero;
        foreach (var h in _moveHooks.Values) NativeMethods.UnhookWinEvent(h);
        _moveHooks.Clear();
        _toasts.Clear();
    }

    /// <summary>Окно уведомлений Steam (новый клиент: «notificationtoasts_…»).</summary>
    public static bool IsToast(IntPtr hwnd) =>
        NativeMethods.GetText(hwnd).StartsWith("notificationtoasts", StringComparison.OrdinalIgnoreCase);

    private static void OnShow(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || hwnd == IntPtr.Zero) return;
        if (!_toasts.Contains(hwnd))
        {
            if (!IsToast(hwnd)) return;
            _toasts.Add(hwnd);
            // Следим и за перемещениями — Steam двигает окно, когда уведомлений становится больше.
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != 0 && !_moveHooks.ContainsKey(pid))
                _moveHooks[pid] = NativeMethods.SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE,
                    IntPtr.Zero, MoveProc, pid, 0, 0);
        }
        Fix(hwnd);
        // Steam иногда ставит окно на место чуть позже показа.
        foreach (int ms in new[] { 80, 300, 800 })
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (_, _) => { t.Stop(); Fix(hwnd); };
            t.Start();
        }
    }

    private static void OnMove(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || !_toasts.Contains(hwnd)) return;
        Fix(hwnd);
    }

    /// <summary>Сдвинуть окно вниз, если оно стоит над спрятанной панелью задач.</summary>
    public static void Fix(IntPtr hwnd)
    {
        var w = SettingsStore.Current.Windows;
        if (!(w.ReplaceTaskbar && w.TaskbarHiddenByUs)) return;
        if (!NativeMethods.IsWindowVisible(hwnd)) return;

        var bar = new NativeMethods.APPBARDATA { cbSize = Marshal.SizeOf<NativeMethods.APPBARDATA>() };
        if (NativeMethods.SHAppBarMessage(ABM_GETTASKBARPOS, ref bar) == UIntPtr.Zero || bar.uEdge != ABE_BOTTOM) return;
        int barTop = bar.rc.Top, shift = bar.rc.Bottom - bar.rc.Top;
        if (shift <= 0 || shift > 200) return;

        if (!NativeMethods.GetWindowRect(hwnd, out var r)) return;
        // Только окна у нижнего края над панелью (и на том же экране): уже сдвинутые не трогаем.
        if (r.Right <= bar.rc.Left || r.Left >= bar.rc.Right) return;
        if (r.Bottom > barTop + 2 || r.Bottom < barTop - 160) return;

        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top + shift, 0, 0,
            0x0001 | 0x0004 | 0x0010 /* NOSIZE | NOZORDER | NOACTIVATE */);
    }
}
