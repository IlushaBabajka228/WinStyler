using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WinStyler.Core.Interop;
using WinStyler.Core.Localization;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;

namespace WinStyler.Modules.Docking;

/// <summary>
/// Выбор окна, когда у программы их несколько: живые миниатюры каждого окна (как превью в панели задач Windows)
/// с заголовком и кнопкой «закрыть». Открывается кликом по иконке в Dock.
/// </summary>
public sealed class WindowPicker : Window
{
    private const double ThumbW = 224, ThumbH = 140;
    // Ширина карточки: миниатюра + отступы подписи (6) + поля (12) + внешний отступ (4).
    private const double CardW = ThumbW + 22;

    private static WindowPicker? _current;

    private readonly List<(IntPtr Window, Border Slot, IntPtr Thumb)> _cards = new();
    private readonly ImageSource? _icon;
    private IntPtr _hwnd;
    private bool _closing;

    public static bool IsOpen => _current != null;

    /// <summary>Показать выбор окна над иконкой Dock.</summary>
    public static void Open(IReadOnlyList<IntPtr> windows, ImageSource? icon, FrameworkElement anchor, DockPosition dock, Action? closed = null)
    {
        _current?.CloseNow();
        var p = new WindowPicker(windows, icon);
        _current = p;
        p.Closed += (_, _) =>
        {
            if (_current == p) _current = null;
            closed?.Invoke();
        };
        p.Place(anchor, dock);
        // До показа WPF не знает настоящий размер окна — переставляем, когда он появится.
        p.SizeChanged += (_, _) => p.Place(anchor, dock);
        p.Show();
        p.Activate();
    }

    public static void CloseCurrent() => _current?.CloseNow();

    private WindowPicker(IReadOnlyList<IntPtr> windows, ImageSource? icon)
    {
        _icon = icon;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)FindResource("UiFont");
        FontSize = 12.5;
        SetResourceReference(ForegroundProperty, "Glass.Text");

        int columns = Math.Min(windows.Count, Math.Max(1, (int)((SystemParameters.WorkArea.Width - 80) / CardW)));
        var wrap = new WrapPanel { MaxWidth = columns * CardW + 1 };
        foreach (var w in windows) wrap.Children.Add(Card(w));

        var body = new Border
        {
            Child = wrap,
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(14),
            RenderTransform = new ScaleTransform(0.96, 0.96),
            RenderTransformOrigin = new Point(0.5, 1),
            Opacity = 0,
        };
        if (SettingsStore.Current.Appearance.Glass) body.SetResourceReference(Border.BackgroundProperty, "Glass.FlyoutTint");
        else body.SetResourceReference(Border.BackgroundProperty, "Theme.WindowBg");
        Content = body;

        // Клик по Dock сначала активирует сам Dock — окно выбора теряет фокус сразу после показа.
        // В первые полсекунды возвращаем фокус себе, а не закрываемся (иначе открывается «через раз»).
        var shownAt = DateTime.UtcNow;
        int reclaims = 0;
        Deactivated += (_, _) =>
        {
            if ((DateTime.UtcNow - shownAt).TotalMilliseconds < 500 && reclaims++ < 3)
            {
                Dispatcher.BeginInvoke(() => { if (IsVisible) Launcher.Launcher.ForceForeground(this); });
                return;
            }
            CloseNow();
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) CloseNow(); };
        Loaded += (_, _) =>
        {
            var d = TimeSpan.FromMilliseconds(160);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
            body.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1, d) { EasingFunction = ease });
            body.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1, d) { EasingFunction = ease });
            // Миниатюры DWM не умеют анимироваться вместе с WPF — включаем, когда карточки встали на места.
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(170) };
            t.Tick += (_, _) => { t.Stop(); RegisterThumbnails(); };
            t.Start();
        };
        Closed += (_, _) => UnregisterThumbnails();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.AddExStyle(_hwnd, NativeMethods.WS_EX_TOOLWINDOW);
        Glass.PrepareTransparent(this);
        if (SettingsStore.Current.Appearance.Glass) Glass.SetBlur(_hwnd, true);
        Glass.SetRoundCorners(_hwnd, true);
        Glass.SetDarkFrame(_hwnd, ThemeManager.IsDark);
    }

    private void CloseNow()
    {
        if (_closing) return;
        _closing = true;
        UnregisterThumbnails();
        Close();
    }

    // ---------- Карточка окна ----------

    private FrameworkElement Card(IntPtr window)
    {
        var slot = new Border
        {
            Width = ThumbW, Height = ThumbH, CornerRadius = new CornerRadius(8),
        };
        slot.SetResourceReference(Border.BackgroundProperty, "Glass.Control");
        // Свёрнутое окно DWM не рисует — показываем крупную иконку программы.
        if (NativeMethods.IsIconic(window) && _icon != null)
        {
            slot.Child = new Grid
            {
                Children =
                {
                    new Image { Source = _icon, Width = 56, Height = 56, Opacity = 0.9 },
                    new TextBlock
                    {
                        Text = L.T("Свёрнуто"), FontSize = 11, Opacity = 0.7,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 10),
                    },
                },
            };
        }

        string title = NativeMethods.GetText(window);
        if (string.IsNullOrWhiteSpace(title)) title = L.T("Без названия");
        var caption = new DockPanel { Margin = new Thickness(4, 7, 2, 1), Width = ThumbW };
        var close = new Border
        {
            Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Cursor = Cursors.Hand,
            ToolTip = L.T("Закрыть окно"), Visibility = Visibility.Hidden,
            Child = new TextBlock
            {
                Text = "", FontSize = 9, FontFamily = (FontFamily)FindResource("IconFont"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        ((TextBlock)close.Child).SetResourceReference(TextBlock.ForegroundProperty, "Glass.Text");
        close.MouseEnter += (_, _) => close.SetResourceReference(Border.BackgroundProperty, "Glass.Active");
        close.MouseLeave += (_, _) => close.Background = Brushes.Transparent;
        close.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShellActions.Close(window);
            CloseNow();
        };
        DockPanel.SetDock(close, Dock.Right);
        caption.Children.Add(close);
        caption.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = title });

        var stack = new StackPanel();
        stack.Children.Add(slot);
        stack.Children.Add(caption);

        var card = new Border { Child = stack, Padding = new Thickness(6), Margin = new Thickness(2), CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        card.MouseEnter += (_, _) => { card.SetResourceReference(Border.BackgroundProperty, "Glass.Hover"); close.Visibility = Visibility.Visible; };
        card.MouseLeave += (_, _) => { card.Background = Brushes.Transparent; close.Visibility = Visibility.Hidden; };
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled) return;
            CloseNow();
            ShellActions.FocusWindow(window);
        };
        card.MouseUp += (_, e) =>
        {
            // Средняя кнопка — закрыть окно, как в панели задач.
            if (e.ChangedButton != MouseButton.Middle) return;
            ShellActions.Close(window);
            CloseNow();
        };
        _cards.Add((window, slot, IntPtr.Zero));
        return card;
    }

    private void Place(FrameworkElement anchor, DockPosition dock)
    {
        // Размер считаем заранее, чтобы сразу поставить окно на место.
        Size size;
        if (ActualWidth > 0 && ActualHeight > 0) size = new Size(ActualWidth, ActualHeight);
        else
        {
            Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            size = DesiredSize;
        }
        if (!anchor.IsVisible) return;
        var tl = anchor.PointToScreen(new Point(0, 0));
        var br = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));
        var src = PresentationSource.FromVisual(anchor);
        var m = src?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var a = m.Transform(tl);
        var b = m.Transform(br);
        var area = new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        double x, y;
        switch (dock)
        {
            case DockPosition.Left:
                x = b.X + 14;
                y = (a.Y + b.Y) / 2 - size.Height / 2;
                break;
            case DockPosition.Right:
                x = a.X - size.Width - 14;
                y = (a.Y + b.Y) / 2 - size.Height / 2;
                break;
            case DockPosition.Top:
                x = (a.X + b.X) / 2 - size.Width / 2;
                y = b.Y + 14;
                break;
            default:
                x = (a.X + b.X) / 2 - size.Width / 2;
                y = a.Y - size.Height - 14;
                break;
        }
        Left = Math.Clamp(x, area.Left + 6, Math.Max(area.Left + 6, area.Right - size.Width - 6));
        Top = Math.Clamp(y, area.Top + 6, Math.Max(area.Top + 6, area.Bottom - size.Height - 6));
    }

    // ---------- Миниатюры DWM ----------

    private void RegisterThumbnails()
    {
        if (_closing || _hwnd == IntPtr.Zero) return;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        for (int i = 0; i < _cards.Count; i++)
        {
            var (window, slot, _) = _cards[i];
            if (NativeMethods.IsIconic(window) && _icon != null) continue;
            if (DwmRegisterThumbnail(_hwnd, window, out var thumb) != 0) continue;
            _cards[i] = (window, slot, thumb);

            var pos = slot.TransformToAncestor(this).Transform(new Point(0, 0));
            double w = slot.ActualWidth, h = slot.ActualHeight;
            double sw = w, sh = h;
            if (DwmQueryThumbnailSourceSize(thumb, out var src) == 0 && src.cx > 0 && src.cy > 0)
            {
                double k = Math.Min(w / src.cx * scale, h / src.cy * scale);
                k = Math.Min(k, 1 * scale);
                sw = src.cx * k / scale;
                sh = src.cy * k / scale;
            }
            double left = pos.X + (w - sw) / 2, top = pos.Y + (h - sh) / 2;
            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY | DWM_TNP_SOURCECLIENTAREAONLY,
                rcDestination = new RECT
                {
                    Left = (int)Math.Round(left * scale), Top = (int)Math.Round(top * scale),
                    Right = (int)Math.Round((left + sw) * scale), Bottom = (int)Math.Round((top + sh) * scale),
                },
                opacity = 255,
                fVisible = true,
                fSourceClientAreaOnly = false,
            };
            DwmUpdateThumbnailProperties(thumb, ref props);
        }
    }

    private void UnregisterThumbnails()
    {
        for (int i = 0; i < _cards.Count; i++)
        {
            if (_cards[i].Thumb == IntPtr.Zero) continue;
            DwmUnregisterThumbnail(_cards[i].Thumb);
            _cards[i] = (_cards[i].Window, _cards[i].Slot, IntPtr.Zero);
        }
    }

    private const int DWM_TNP_RECTDESTINATION = 0x1, DWM_TNP_OPACITY = 0x4, DWM_TNP_VISIBLE = 0x8, DWM_TNP_SOURCECLIENTAREAONLY = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_THUMBNAIL_PROPERTIES
    {
        public int dwFlags;
        public RECT rcDestination;
        public RECT rcSource;
        public byte opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumb);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES props);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE size);
}
