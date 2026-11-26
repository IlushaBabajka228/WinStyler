using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinStyler.Core.Interop;
using WinStyler.Core.Theming;

namespace WinStyler.Core.Controls;

/// <summary>
/// Невидимое окно-"стекло" под прозрачной панелью (например, Dock).
///
/// Размытие берётся у самой Windows (HostBackdropBrush — то же, что "акрил" в Windows 11)
/// и обрезается скруглённым прямоугольником средствами композиции — поэтому углы
/// гладкие и точно совпадают с подложкой. Старое размытие (SetWindowCompositionAttribute)
/// форму окна игнорирует и рисует прямоугольник — оно осталось только как запасной вариант.
/// </summary>
public sealed class GlassBackdropWindow : Window
{
    private IntPtr _hwnd;
    private int _x = int.MinValue, _y, _w, _h, _r;
    private bool _shown;

    private Compositor? _compositor;
    private DesktopWindowTarget? _target;
    private SpriteVisual? _visual;
    private CompositionRoundedRectangleGeometry? _shape;
    private bool _fallback;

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

    /// <summary>Работает ли "настоящее" стекло со скруглёнными углами.</summary>
    public bool UsesComposition => _visual != null;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.AddExStyle(_hwnd, NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT);
        Glass.PrepareTransparent(this);
        Glass.SetRoundCorners(_hwnd, false);
        Glass.SetBorderColor(_hwnd, null);

        try
        {
            InitComposition();
        }
        catch (Exception ex)
        {
            // Старые сборки Windows — обычное размытие (с прямоугольными углами).
            _visual = null;
            _fallback = true;
            Glass.SetBlur(_hwnd, true);
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(Settings.SettingsStore.Dir, "errors.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Glass composition: {ex}\n\n");
            }
            catch { /* ignore */ }
        }
    }

    // ----- Композиция Windows -----

    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompositorDesktopInterop
    {
        void CreateDesktopWindowTarget(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool isTopmost, out IntPtr target);
        void EnsureOnThread(int threadId);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int dwSize;
        public int threadType;    // 2 = DQTYPE_THREAD_CURRENT
        public int apartmentType; // 2 = DQTAT_COM_STA
    }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);

    private static IntPtr _queueController;

    private static void EnsureDispatcherQueue()
    {
        if (_queueController != IntPtr.Zero || global::Windows.System.DispatcherQueue.GetForCurrentThread() != null) return;
        var options = new DispatcherQueueOptions { dwSize = Marshal.SizeOf<DispatcherQueueOptions>(), threadType = 2, apartmentType = 2 };
        Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options, out _queueController));
    }

    private void InitComposition()
    {
        EnsureDispatcherQueue();
        _compositor = new Compositor();

        // Разрешаем окну брать размытый фон рабочего стола.
        int on = 1;
        NativeMethods.DwmSetWindowAttribute(_hwnd, 17 /* DWMWA_USE_HOSTBACKDROPBRUSH */, ref on, sizeof(int));

        var unknown = ((WinRT.IWinRTObject)_compositor).NativeObject.ThisPtr;
        var interop = (ICompositorDesktopInterop)Marshal.GetObjectForIUnknown(unknown);
        interop.CreateDesktopWindowTarget(_hwnd, true, out var raw);
        _target = DesktopWindowTarget.FromAbi(raw);
        Marshal.Release(raw);

        _shape = _compositor.CreateRoundedRectangleGeometry();
        _visual = _compositor.CreateSpriteVisual();
        _visual.Brush = _compositor.CreateHostBackdropBrush();
        _visual.Clip = _compositor.CreateGeometricClip(_shape);
        _target.Root = _visual;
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
                if (_visual != null && _shape != null)
                {
                    _visual.Size = new Vector2(w, h);
                    _shape.Size = new Vector2(w, h);
                    _shape.CornerRadius = new Vector2(radius, radius);
                }
                else if (_fallback)
                {
                    var rgn = NativeMethods.CreateRoundRectRgn(0, 0, w + 1, h + 1, radius * 2, radius * 2);
                    NativeMethods.SetWindowRgn(_hwnd, rgn, true);
                }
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
