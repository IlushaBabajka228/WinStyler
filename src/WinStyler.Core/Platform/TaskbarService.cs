using System.Runtime.InteropServices;
using WinStyler.Core.Interop;
using WinStyler.Core.Settings;

namespace WinStyler.Core.Platform;

/// <summary>Прячет и возвращает стандартную панель задач Windows.</summary>
public static class TaskbarService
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

    public static void EnsureHidden()
    {
        foreach (var h in TrayWindows())
            if (NativeMethods.IsWindowVisible(h))
                NativeMethods.ShowWindow(h, NativeMethods.SW_HIDE);
    }

    // ---------- Управление по настройкам ----------

    private static WindowsSettings W => SettingsStore.Current.Windows;

    /// <summary>Прячет или возвращает панель задач согласно настройкам.</summary>
    public static void ApplySettings()
    {
        if (W.ReplaceTaskbar)
        {
            if (!W.TaskbarHiddenByUs)
            {
                W.OriginalTaskbarAutoHide = IsAutoHide();
                W.TaskbarHiddenByUs = true;
                SettingsStore.Save();
            }
            SetAutoHide(true);
            SetVisible(false);
        }
        else if (W.TaskbarHiddenByUs)
        {
            Restore();
        }
    }

    /// <summary>Вернуть панель задач как было до WinStyler.</summary>
    public static void Restore()
    {
        if (!W.TaskbarHiddenByUs) return;
        SetAutoHide(W.OriginalTaskbarAutoHide);
        SetVisible(true);
        W.TaskbarHiddenByUs = false;
        SettingsStore.Save();
    }
}

/// <summary>
/// Регистрирует окно как "панель приложения" (AppBar): Windows резервирует под него
/// место у края экрана, и развёрнутые окна туда не заезжают.
/// </summary>
public sealed class AppBar
{
    private const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3;
    public const uint ABE_LEFT = 0, ABE_TOP = 1, ABE_RIGHT = 2, ABE_BOTTOM = 3;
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
        bool changed = !IsRegistered || thicknessPx != _thickness;
        _hwnd = hwnd;
        _edge = edge;
        _thickness = thicknessPx;

        if (!IsRegistered)
        {
            _callback = NativeMethods.RegisterWindowMessage("WinStyler.AppBarMessage");
            var d = NewData();
            d.uCallbackMessage = _callback;
            NativeMethods.SHAppBarMessage(ABM_NEW, ref d);
            IsRegistered = true;
        }
        if (changed) Reposition();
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
            case ABE_TOP: rc.Bottom = rc.Top + _thickness; break;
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
