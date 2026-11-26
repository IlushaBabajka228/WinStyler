using System.Runtime.InteropServices;
using WinStyler.Dock.Interop;

namespace WinStyler.Dock.Services;

/// <summary>Прячет и возвращает стандартную панель задач Windows.</summary>
internal static class TaskbarService
{
    private const uint ABM_GETSTATE = 4;
    private const uint ABM_SETSTATE = 10;
    private const int ABS_AUTOHIDE = 1;
    private const int ABS_ALWAYSONTOP = 2;

    private static IEnumerable<IntPtr> TrayWindows()
    {
        var main = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) yield return main;

        IntPtr prev = IntPtr.Zero;
        while (true)
        {
            prev = NativeMethods.FindWindowEx(IntPtr.Zero, prev, "Shell_SecondaryTrayWnd", null);
            if (prev == IntPtr.Zero) yield break;
            yield return prev;
        }
    }

    public static bool IsAutoHide()
    {
        var d = new NativeMethods.APPBARDATA { cbSize = Marshal.SizeOf<NativeMethods.APPBARDATA>() };
        return ((uint)NativeMethods.SHAppBarMessage(ABM_GETSTATE, ref d) & ABS_AUTOHIDE) != 0;
    }

    /// <summary>
    /// Режим "автоматически скрывать" освобождает место внизу экрана,
    /// чтобы развёрнутые окна занимали всю высоту.
    /// </summary>
    public static void SetAutoHide(bool on)
    {
        var d = new NativeMethods.APPBARDATA
        {
            cbSize = Marshal.SizeOf<NativeMethods.APPBARDATA>(),
            hWnd = NativeMethods.FindWindow("Shell_TrayWnd", null),
            lParam = new IntPtr(on ? ABS_AUTOHIDE : ABS_ALWAYSONTOP),
        };
        NativeMethods.SHAppBarMessage(ABM_SETSTATE, ref d);
    }

    public static void SetVisible(bool visible)
    {
        foreach (var h in TrayWindows())
            NativeMethods.ShowWindow(h, visible ? NativeMethods.SW_SHOW : NativeMethods.SW_HIDE);
    }

    /// <summary>Explorer иногда сам показывает панель обратно — прячем снова.</summary>
    public static void EnsureHidden()
    {
        foreach (var h in TrayWindows())
            if (NativeMethods.IsWindowVisible(h))
                NativeMethods.ShowWindow(h, NativeMethods.SW_HIDE);
    }
}

/// <summary>
/// Регистрирует док как "панель приложения" (AppBar), чтобы Windows резервировала
/// под него место — развёрнутые окна не будут заезжать под док.
/// </summary>
internal sealed class AppBar
{
    private const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3;
    public const uint ABE_LEFT = 0, ABE_RIGHT = 2, ABE_BOTTOM = 3;
    public const int ABN_POSCHANGED = 1;

    private IntPtr _hwnd;
    private uint _callback;
    private uint _edge;
    private int _thickness;

    public bool IsRegistered { get; private set; }

    public bool IsCallback(int msg) => IsRegistered && msg == (int)_callback;

    public void Set(IntPtr hwnd, uint edge, int thicknessPx)
    {
        if (IsRegistered && (hwnd != _hwnd || edge != _edge)) Remove();
        _hwnd = hwnd;
        _edge = edge;
        _thickness = thicknessPx;

        if (!IsRegistered)
        {
            _callback = NativeMethods.RegisterWindowMessage("WinStyler.Dock.AppBarMessage");
            var d = NewData();
            d.uCallbackMessage = _callback;
            NativeMethods.SHAppBarMessage(ABM_NEW, ref d);
            IsRegistered = true;
        }
        Reposition();
    }

    public void Reposition()
    {
        if (!IsRegistered) return;
        var mon = NativeMethods.PrimaryMonitorRect();
        var d = NewData();
        d.uEdge = _edge;
        d.rc = mon;
        Fit(ref d.rc);
        NativeMethods.SHAppBarMessage(ABM_QUERYPOS, ref d);
        Fit(ref d.rc);
        NativeMethods.SHAppBarMessage(ABM_SETPOS, ref d);
    }

    private void Fit(ref NativeMethods.RECT rc)
    {
        switch (_edge)
        {
            case ABE_BOTTOM: rc.Top = rc.Bottom - _thickness; break;
            case ABE_LEFT: rc.Right = rc.Left + _thickness; break;
            case ABE_RIGHT: rc.Left = rc.Right - _thickness; break;
        }
    }

    public void Remove()
    {
        if (!IsRegistered) return;
        var d = NewData();
        NativeMethods.SHAppBarMessage(ABM_REMOVE, ref d);
        IsRegistered = false;
    }

    private NativeMethods.APPBARDATA NewData() => new()
    {
        cbSize = Marshal.SizeOf<NativeMethods.APPBARDATA>(),
        hWnd = _hwnd,
    };
}
