using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace WinStyler.Core.Controls;

/// <summary>
/// Автопрокрутка колёсиком, как в браузере: нажали колёсико — появился значок-якорь,
/// чем дальше увели мышь от него, тем быстрее листается. Любой клик, колесо или Esc — стоп.
/// Если колёсико держали и тянули — прокрутка останавливается, когда его отпустят.
/// Работает во всех списках WinStyler (включается один раз при запуске).
/// </summary>
public static class AutoScroll
{
    private static ScrollViewer? _target;
    private static Point _anchor;           // в экранных координатах (DIP окна)
    private static Popup? _mark;
    private static DateTime _startedAt;
    private static TimeSpan _last;
    private static bool _dragged;
    private static double _posY, _posX;

    public static void Install()
    {
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler(OnMouseDown), true);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseUpEvent, new MouseButtonEventHandler(OnMouseUp), true);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler((_, _) => Stop()), true);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewKeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (_target == null || e.Key != Key.Escape) return;
            Stop();
            e.Handled = true;
        }), true);
        EventManager.RegisterClassHandler(typeof(ScrollViewer), Mouse.LostMouseCaptureEvent, new MouseEventHandler((s, _) =>
        {
            if (ReferenceEquals(s, _target) && Mouse.Captured == null) Stop();
        }));
    }

    private static void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_target != null)
        {
            // Любое нажатие во время автопрокрутки только останавливает её.
            Stop();
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Middle || e.OriginalSource is not DependencyObject src) return;
        var sv = FindScrollable(src);
        if (sv == null) return;
        _target = sv;
        _anchor = e.GetPosition(sv);
        _startedAt = DateTime.Now;
        _dragged = false;
        _last = TimeSpan.Zero;
        _posY = sv.VerticalOffset;
        _posX = sv.HorizontalOffset;
        ShowMark(sv, _anchor);
        Mouse.Capture(sv, CaptureMode.SubTree);
        CompositionTarget.Rendering += OnFrame;
        e.Handled = true;
    }

    private static void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_target == null || e.ChangedButton != MouseButton.Middle) return;
        e.Handled = true;
        // Короткий клик — режим «отпустил и води мышью»; держали и тянули — отпустили, значит, хватит.
        if (_dragged || (DateTime.Now - _startedAt).TotalMilliseconds > 350 && Distance() > 12) Stop();
    }

    private static double Distance()
    {
        if (_target == null) return 0;
        var p = Mouse.GetPosition(_target);
        return Math.Abs(p.Y - _anchor.Y) + Math.Abs(p.X - _anchor.X);
    }

    /// <summary>Ближайший к курсору ScrollViewer, которому есть что листать.</summary>
    private static ScrollViewer? FindScrollable(DependencyObject d)
    {
        for (var x = d; x != null; x = x is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
        {
            if (x is TextBoxBase or ScrollBar) return null;
            if (x is ScrollViewer sv && (sv.ScrollableHeight > 0 || sv.ScrollableWidth > 0)) return sv;
        }
        return null;
    }

    private static void OnFrame(object? sender, EventArgs e)
    {
        var sv = _target;
        if (sv == null || !sv.IsVisible) { Stop(); return; }
        var t = ((RenderingEventArgs)e).RenderingTime;
        double dt = _last == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((t - _last).TotalSeconds, 0, 0.05);
        _last = t;
        var p = Mouse.GetPosition(sv);
        double dy = p.Y - _anchor.Y, dx = p.X - _anchor.X;
        if (Math.Abs(dy) > 12 || Math.Abs(dx) > 12) _dragged = Mouse.MiddleButton == MouseButtonState.Pressed || _dragged;
        // Мёртвая зона 10 px, дальше скорость растёт плавно (квадратично), как в браузерах.
        static double Speed(double d)
        {
            double a = Math.Max(0, Math.Abs(d) - 10);
            return Math.Sign(d) * (a * 6 + a * a * 0.12);
        }
        // При CanContentScroll смещение считается в строках, а не в пикселях: переводим через размер видимой части.
        double unitY = sv.ViewportHeight > 0 && sv.ActualHeight > 0 ? sv.ViewportHeight / sv.ActualHeight : 1;
        double unitX = sv.ViewportWidth > 0 && sv.ActualWidth > 0 ? sv.ViewportWidth / sv.ActualWidth : 1;
        // Своё дробное положение: виртуализированный список округляет до строки, и медленная прокрутка «залипала» бы.
        _posY = Math.Clamp(_posY + Speed(dy) * dt * unitY, 0, sv.ScrollableHeight);
        if (Math.Abs(sv.VerticalOffset - _posY) > 0.001) sv.ScrollToVerticalOffset(_posY);
        if (sv.ScrollableWidth > 0)
        {
            _posX = Math.Clamp(_posX + Speed(dx) * dt * unitX, 0, sv.ScrollableWidth);
            if (Math.Abs(sv.HorizontalOffset - _posX) > 0.001) sv.ScrollToHorizontalOffset(_posX);
        }
        Mouse.OverrideCursor = Math.Abs(dy) <= 10 && Math.Abs(dx) <= 10 ? Cursors.ScrollAll : dy < -10 ? Cursors.ScrollN : dy > 10 ? Cursors.ScrollS : dx < 0 ? Cursors.ScrollW : Cursors.ScrollE;
    }

    private static void ShowMark(ScrollViewer sv, Point at)
    {
        var dot = new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x2C, 0x2C, 0x2E)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)),
            Child = new TextBlock
            {
                Text = "\n", FontSize = 8, LineHeight = 9, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = Brushes.White,
                TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
            IsHitTestVisible = false,
        };
        _mark = new Popup
        {
            Child = dot, PlacementTarget = sv, Placement = PlacementMode.Relative,
            HorizontalOffset = at.X - 14, VerticalOffset = at.Y - 14, AllowsTransparency = true, IsHitTestVisible = false,
        };
        _mark.IsOpen = true;
    }

    public static void Stop()
    {
        if (_target == null) return;
        CompositionTarget.Rendering -= OnFrame;
        if (Mouse.Captured == _target) Mouse.Capture(null);
        _target = null;
        Mouse.OverrideCursor = null;
        if (_mark != null) { _mark.IsOpen = false; _mark = null; }
    }
}
