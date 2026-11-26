using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using WinStyler.Core.Interop;
using WinStyler.Core.Theming;

namespace WinStyler.Core.Controls;

/// <summary>
/// Невидимое окно-"стекло" с размытием фона и скруглёнными углами.
/// Кладётся под прозрачную панель (например, Dock), чтобы за ней всё было размыто,
/// как в macOS. Положение задаётся в физических пикселях каждый кадр.
/// </summary>
public sealed class GlassBackdropWindow : Window
{
    private IntPtr _hwnd;
    private int _x = int.MinValue, _y, _w, _h, _r;
    private bool _shown;

    public GlassBackdropWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = 1;
        Height = 1;
        Left = -32000;
        Top = -32000;
        Title = "WinStyler Glass";
    }

    public IntPtr Handle => _hwnd != IntPtr.Zero ? _hwnd : (_hwnd = new WindowInteropHelper(this).EnsureHandle());

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.AddExStyle(_hwnd, NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT);
        Glass.PrepareTransparent(this);
        Glass.SetBlur(_hwnd, true);
        Glass.SetRoundCorners(_hwnd, false);
        Glass.SetBorderColor(_hwnd, null);
    }

    /// <summary>Поставить стекло в прямоугольник (физические пиксели) со скруглением radius.</summary>
    public void Place(int x, int y, int w, int h, int radius)
    {
        if (_hwnd == IntPtr.Zero) return;
        if (w <= 0 || h <= 0)
        {
            SetShown(false);
            return;
        }

        bool sizeChanged = w != _w || h != _h || radius != _r;
        if (x != _x || y != _y || sizeChanged)
        {
            NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOOWNERZORDER);
            if (sizeChanged)
            {
                var rgn = NativeMethods.CreateRoundRectRgn(0, 0, w + 1, h + 1, radius * 2, radius * 2);
                NativeMethods.SetWindowRgn(_hwnd, rgn, true); // регион теперь принадлежит системе
            }
            _x = x; _y = y; _w = w; _h = h; _r = radius;
        }
        SetShown(true);
    }

    public void SetShown(bool shown)
    {
        if (_hwnd == IntPtr.Zero || shown == _shown) return;
        _shown = shown;
        NativeMethods.ShowWindow(_hwnd, shown ? NativeMethods.SW_SHOWNOACTIVATE : NativeMethods.SW_HIDE);
    }
}
