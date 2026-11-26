using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WinStyler.Dock.Interop;
using WinStyler.Dock.Models;
using WinStyler.Dock.Services;

namespace WinStyler.Dock;

public sealed class DockTemplateSelector : DataTemplateSelector
{
    public DataTemplate? App { get; init; }
    public DataTemplate? Separator { get; init; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is DockItem { Kind: DockItemKind.Separator } ? Separator : App;
}

public partial class MainWindow : Window
{
    private const double ItemMargin = 3;      // отступ между иконками (с каждой стороны)
    private const double PlatePadding = 8;    // отступ иконок от краёв подложки
    private const double Gap = 6;             // зазор между доком и краем экрана
    private const double BottomLabelZone = 64;
    private const double SideLabelZone = 260;
    private const string StartId = "special:start";
    private const string TrashId = "special:trash";
    private const string SeparatorId = "special:separator";

    private DockSettings _settings;
    public DockSettings Settings => _settings;

    private readonly ObservableCollection<DockItem> _items = new();
    private readonly Dictionary<string, DockItem> _cache = new();
    private readonly WindowTracker _tracker = new();
    private readonly AppBar _appBar = new();
    private readonly DispatcherTimer _scanTimer;
    private List<AppWindowGroup> _groups = new();

    private IntPtr _hwnd;
    private Point? _mouse;                     // курсор относительно Items; null — не над доком
    private DateTime _lastFrame = DateTime.Now;
    private DateTime _visibleUntil = DateTime.MinValue;
    private double _hide;                      // 0 — док виден, 1 — спрятан (автоскрытие)
    private int _tick;
    private bool _menuOpen;
    private bool _cleanedUp;
    private IconStyle? _appliedIconStyle;

    // Перетаскивание иконок
    private DockItem? _pressItem;
    private Point _pressPoint;
    private bool _dragging;

    private SettingsWindow? _settingsWindow;

    private static readonly Brush HoverZoneBrush = CreateFrozen(Color.FromArgb(1, 0, 0, 0));

    public MainWindow()
    {
        InitializeComponent();
        _settings = DockSettings.Load();

        Items.ItemTemplateSelector = new DockTemplateSelector
        {
            App = (DataTemplate)FindResource("AppTemplate"),
            Separator = (DataTemplate)FindResource("SeparatorTemplate"),
        };
        ApplyLayout();
        Items.ItemsSource = _items;

        _scanTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _scanTimer.Tick += (_, _) => OnScan();

        SourceInitialized += OnSourceInitialized;
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(ApplySettings);
        CompositionTarget.Rendering += OnFrame;

        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
            new RoutedEventHandler((_, _) => _menuOpen = true));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.ClosedEvent,
            new RoutedEventHandler((_, _) => _menuOpen = false));
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;

        // Убираем док из Alt+Tab и не даём ему забирать фокус при клике.
        long style = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        style |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));

        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);

        ApplySettings();
        OnScan();
        _scanTimer.Start();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_appBar.IsCallback(msg) && wParam.ToInt32() == AppBar.ABN_POSCHANGED)
            _appBar.Reposition();
        return IntPtr.Zero;
    }

    // =====================================================================
    //  Настройки
    // =====================================================================

    private bool Vertical => _settings.Position != DockPosition.Bottom;
    private double BaseSize => _settings.IconSize;
    private double MaxSize => BaseSize * (1 + _settings.Magnification * 1.2);
    private double PlateThickness => BaseSize + PlatePadding * 2;

    /// <summary>Применяет все настройки (вызывается и из окна настроек).</summary>
    public void ApplySettings()
    {
        ApplyLayout();
        ApplyTaskbar();
        PositionWindow();
        if (_appliedIconStyle != _settings.IconStyle)
        {
            _appliedIconStyle = _settings.IconStyle;
            foreach (var item in _cache.Values) item.Icon = LoadIcon(item);
        }
        SyncItems();
    }

    private void ApplyLayout()
    {
        var pos = _settings.Position;

        Items.ItemsPanel = (ItemsPanelTemplate)FindResource(Vertical ? "VerticalPanel" : "HorizontalPanel");

        var container = new Style(typeof(ContentPresenter));
        container.Setters.Add(new Setter(MarginProperty, Vertical
            ? new Thickness(0, ItemMargin, 0, ItemMargin)
            : new Thickness(ItemMargin, 0, ItemMargin, 0)));
        switch (pos)
        {
            case DockPosition.Bottom: container.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Bottom)); break;
            case DockPosition.Left: container.Setters.Add(new Setter(HorizontalAlignmentProperty, HorizontalAlignment.Left)); break;
            case DockPosition.Right: container.Setters.Add(new Setter(HorizontalAlignmentProperty, HorizontalAlignment.Right)); break;
        }
        Items.ItemContainerStyle = container;

        // Точка-индикатор и разделитель зависят от стороны экрана.
        double sepLen = BaseSize * 0.72;
        double sepOffset = (BaseSize - sepLen) / 2;
        switch (pos)
        {
            case DockPosition.Bottom:
                Resources["IndicatorH"] = HorizontalAlignment.Center;
                Resources["IndicatorV"] = VerticalAlignment.Bottom;
                Resources["IndicatorMargin"] = new Thickness(0, 0, 0, -6.5);
                Resources["SepW"] = 1.0;
                Resources["SepH"] = sepLen;
                Resources["SepMargin"] = new Thickness(5, 0, 5, sepOffset);
                break;
            case DockPosition.Left:
                Resources["IndicatorH"] = HorizontalAlignment.Left;
                Resources["IndicatorV"] = VerticalAlignment.Center;
                Resources["IndicatorMargin"] = new Thickness(-6.5, 0, 0, 0);
                Resources["SepW"] = sepLen;
                Resources["SepH"] = 1.0;
                Resources["SepMargin"] = new Thickness(sepOffset, 5, 0, 5);
                break;
            case DockPosition.Right:
                Resources["IndicatorH"] = HorizontalAlignment.Right;
                Resources["IndicatorV"] = VerticalAlignment.Center;
                Resources["IndicatorMargin"] = new Thickness(0, 0, -6.5, 0);
                Resources["SepW"] = sepLen;
                Resources["SepH"] = 1.0;
                Resources["SepMargin"] = new Thickness(0, 5, sepOffset, 5);
                break;
        }

        // Подложка и область дока
        Plate.CornerRadius = new CornerRadius(Math.Round(PlateThickness * 0.3));
        Plate.Width = double.NaN;
        Plate.Height = double.NaN;
        switch (pos)
        {
            case DockPosition.Bottom:
                DockArea.HorizontalAlignment = HorizontalAlignment.Center;
                DockArea.VerticalAlignment = VerticalAlignment.Bottom;
                DockArea.Margin = new Thickness(0, 0, 0, Gap);
                Plate.HorizontalAlignment = HorizontalAlignment.Stretch;
                Plate.VerticalAlignment = VerticalAlignment.Bottom;
                Plate.Height = PlateThickness;
                Items.HorizontalAlignment = HorizontalAlignment.Center;
                Items.VerticalAlignment = VerticalAlignment.Bottom;
                Items.Margin = new Thickness(PlatePadding, 0, PlatePadding, PlatePadding);
                break;
            case DockPosition.Left:
                DockArea.HorizontalAlignment = HorizontalAlignment.Left;
                DockArea.VerticalAlignment = VerticalAlignment.Center;
                DockArea.Margin = new Thickness(Gap, 0, 0, 0);
                Plate.HorizontalAlignment = HorizontalAlignment.Left;
                Plate.VerticalAlignment = VerticalAlignment.Stretch;
                Plate.Width = PlateThickness;
                Items.HorizontalAlignment = HorizontalAlignment.Left;
                Items.VerticalAlignment = VerticalAlignment.Center;
                Items.Margin = new Thickness(PlatePadding, PlatePadding, 0, PlatePadding);
                break;
            case DockPosition.Right:
                DockArea.HorizontalAlignment = HorizontalAlignment.Right;
                DockArea.VerticalAlignment = VerticalAlignment.Center;
                DockArea.Margin = new Thickness(0, 0, Gap, 0);
                Plate.HorizontalAlignment = HorizontalAlignment.Right;
                Plate.VerticalAlignment = VerticalAlignment.Stretch;
                Plate.Width = PlateThickness;
                Items.HorizontalAlignment = HorizontalAlignment.Right;
                Items.VerticalAlignment = VerticalAlignment.Center;
                Items.Margin = new Thickness(0, PlatePadding, PlatePadding, PlatePadding);
                break;
        }

        // Тема
        bool dark = _settings.Theme == DockTheme.Dark;
        Plate.Background = CreateFrozen(dark ? Color.FromArgb(0xC0, 0x1C, 0x1C, 0x20) : Color.FromArgb(0xD0, 0xF4, 0xF4, 0xF7));
        Plate.BorderBrush = CreateFrozen(dark ? Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF));
        Label.Background = CreateFrozen(dark ? Color.FromArgb(0xE8, 0x1C, 0x1C, 0x20) : Color.FromArgb(0xF0, 0xF4, 0xF4, 0xF7));
        Label.BorderBrush = Plate.BorderBrush;
        LabelText.Foreground = dark ? Brushes.White : CreateFrozen(Color.FromRgb(0x1C, 0x1C, 0x1E));
        Resources["IndicatorBrush"] = CreateFrozen(dark ? Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xC0, 0, 0, 0));
        Resources["SeparatorBrush"] = CreateFrozen(dark ? Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x40, 0, 0, 0));

        foreach (var item in _items) item.Size = BaseSize;
    }

    /// <summary>Растягиваем прозрачное окно вдоль нужного края экрана.</summary>
    private void PositionWindow()
    {
        Rect area = _settings.ReplaceTaskbar
            ? new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight)
            : SystemParameters.WorkArea;
        double thickness = MaxSize + PlatePadding * 2 + Gap;

        switch (_settings.Position)
        {
            case DockPosition.Bottom:
                Width = area.Width;
                Height = thickness + BottomLabelZone;
                Left = area.Left;
                Top = area.Bottom - Height;
                break;
            case DockPosition.Left:
                Width = thickness + SideLabelZone;
                Height = area.Height;
                Left = area.Left;
                Top = area.Top;
                break;
            case DockPosition.Right:
                Width = thickness + SideLabelZone;
                Height = area.Height;
                Left = area.Right - Width;
                Top = area.Top;
                break;
        }
    }

    private void ApplyTaskbar()
    {
        if (_settings.ReplaceTaskbar)
        {
            if (!_settings.TaskbarHiddenByUs)
            {
                _settings.OriginalTaskbarAutoHide = TaskbarService.IsAutoHide();
                _settings.TaskbarHiddenByUs = true;
                _settings.Save();
            }
            TaskbarService.SetAutoHide(true);
            TaskbarService.SetVisible(false);
        }
        else if (_settings.TaskbarHiddenByUs)
        {
            RestoreTaskbar();
        }

        if (_hwnd == IntPtr.Zero) return;

        // Резервируем место под док, чтобы развёрнутые окна не заезжали под него.
        if (_settings.ReplaceTaskbar && !_settings.AutoHide)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double scale = Vertical ? dpi.DpiScaleX : dpi.DpiScaleY;
            int px = (int)Math.Ceiling((PlateThickness + Gap) * scale);
            uint edge = _settings.Position switch
            {
                DockPosition.Left => AppBar.ABE_LEFT,
                DockPosition.Right => AppBar.ABE_RIGHT,
                _ => AppBar.ABE_BOTTOM,
            };
            _appBar.Set(_hwnd, edge, px);
        }
        else
        {
            _appBar.Remove();
        }
    }

    private void RestoreTaskbar()
    {
        TaskbarService.SetAutoHide(_settings.OriginalTaskbarAutoHide);
        TaskbarService.SetVisible(true);
        _settings.TaskbarHiddenByUs = false;
        _settings.Save();
    }

    /// <summary>Возвращаем системе всё как было. Безопасно вызывать несколько раз.</summary>
    public void Cleanup()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;
        try { _appBar.Remove(); } catch { /* ignore */ }
        try { if (_settings.TaskbarHiddenByUs) RestoreTaskbar(); } catch { /* ignore */ }
    }

    // =====================================================================
    //  Содержимое дока
    // =====================================================================

    private DockItem GetOrCreate(string id, Func<DockItem> factory)
    {
        if (_cache.TryGetValue(id, out var existing)) return existing;
        var item = factory();
        item.Size = BaseSize;
        item.Icon = LoadIcon(item);
        _cache[id] = item;
        return item;
    }

    private static string IconKey(DockItem item) => item.Path.ToLowerInvariant();

    private System.Windows.Media.ImageSource? LoadIcon(DockItem item)
    {
        switch (item.Kind)
        {
            case DockItemKind.Separator:
                return null;
            case DockItemKind.Start:
                return IconStyler.StartIcon(_settings.IconStyle);
        }

        if (_settings.CustomIcons.TryGetValue(IconKey(item), out var custom) && File.Exists(custom))
        {
            var img = IconStyler.LoadFile(custom);
            if (img != null) return img;
        }

        var raw = IconLoader.Load(item.Kind == DockItemKind.Trash ? ShellActions.RecycleBinParsingName : item.Path);
        if (raw == null) return null;
        return _settings.IconStyle == IconStyle.MacOS ? IconStyler.MacTile(raw) : raw;
    }

    /// <summary>
    /// Собирает список иконок: [Пуск] + закреплённые + открытые незакреплённые + | + [Корзина].
    /// Существующие объекты переиспользуются, чтобы анимации не сбрасывались.
    /// </summary>
    private void SyncItems()
    {
        var desired = new List<DockItem>();
        var usedGroups = new HashSet<AppWindowGroup>();

        if (_settings.ShowStartButton)
            desired.Add(GetOrCreate(StartId, () => new DockItem { Id = StartId, Kind = DockItemKind.Start, Name = "Пуск" }));

        foreach (var entry in _settings.Items)
        {
            var item = GetOrCreate("pin:" + entry.Path.ToLowerInvariant(), () => new DockItem
            {
                Id = "pin:" + entry.Path.ToLowerInvariant(),
                Name = entry.Name,
                Path = entry.Path,
                Arguments = entry.Arguments,
                IsPinned = true,
                MatchKeys = AppIdentity.KeysFor(entry.Path),
            });
            item.Name = entry.Name;

            var windows = new List<IntPtr>();
            foreach (var g in _groups)
            {
                if (!g.Keys.Overlaps(item.MatchKeys)) continue;
                usedGroups.Add(g);
                windows.AddRange(g.Windows);
            }
            item.Windows = windows;
            desired.Add(item);
        }

        if (_settings.ShowRunningApps)
        {
            foreach (var g in _groups)
            {
                if (usedGroups.Contains(g)) continue;
                var id = "run:" + g.PrimaryKey;
                var item = GetOrCreate(id, () => new DockItem
                {
                    Id = id,
                    Name = g.Name,
                    Path = g.LaunchPath,
                    MatchKeys = new HashSet<string>(g.Keys),
                });
                item.Windows = g.Windows.ToList();
                desired.Add(item);
            }
        }

        if (_settings.ShowTrash)
        {
            desired.Add(GetOrCreate(SeparatorId, () => new DockItem { Id = SeparatorId, Kind = DockItemKind.Separator }));
            desired.Add(GetOrCreate(TrashId, () => new DockItem
            {
                Id = TrashId,
                Kind = DockItemKind.Trash,
                Name = "Корзина",
                Path = ShellActions.RecycleBinLaunch,
            }));
        }

        foreach (var item in desired)
            item.Indicator = _settings.ShowIndicators && item.Kind == DockItemKind.App && item.Windows.Count > 0;

        // Аккуратно приводим коллекцию к нужному виду (без полной пересборки).
        for (int i = 0; i < desired.Count; i++)
        {
            if (i < _items.Count && ReferenceEquals(_items[i], desired[i])) continue;
            int existing = _items.IndexOf(desired[i]);
            if (existing >= 0) _items.Move(existing, i);
            else _items.Insert(i, desired[i]);
        }
        while (_items.Count > desired.Count) _items.RemoveAt(_items.Count - 1);

        var keep = desired.Select(d => d.Id).ToHashSet();
        foreach (var id in _cache.Keys.Where(k => !keep.Contains(k)).ToList()) _cache.Remove(id);
    }

    private void OnScan()
    {
        _tick++;
        try
        {
            _groups = _tracker.Scan();
        }
        catch
        {
            // В следующий раз получится.
        }

        if (!_dragging) SyncItems();

        // Иконка корзины меняется (пустая/полная).
        if (_tick % 5 == 0 && _cache.TryGetValue(TrashId, out var trash)) trash.Icon = LoadIcon(trash);

        // В полноэкранных играх и видео док не нужен.
        bool fullscreen = WindowTracker.IsForegroundFullscreen(_hwnd);
        var visibility = fullscreen ? Visibility.Hidden : Visibility.Visible;
        if (Visibility != visibility) Visibility = visibility;

        if (_settings.ReplaceTaskbar && _tick % 2 == 0) TaskbarService.EnsureHidden();
    }

    // =====================================================================
    //  Анимация (каждый кадр)
    // =====================================================================

    private double Axis(Point p) => Vertical ? p.Y : p.X;

    private FrameworkElement? ElementAt(int index)
    {
        if (Items.ItemContainerGenerator.ContainerFromIndex(index) is not ContentPresenter cp) return null;
        if (VisualTreeHelper.GetChildrenCount(cp) == 0) return null;
        return VisualTreeHelper.GetChild(cp, 0) as FrameworkElement;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = DateTime.Now;
        double dt = Math.Min(0.05, (now - _lastFrame).TotalSeconds);
        _lastFrame = now;
        if (Visibility != Visibility.Visible) return;

        double range = (BaseSize + ItemMargin * 2) * _settings.MagnifyRange;
        double maxSize = MaxSize;

        DockItem? hovered = null;
        FrameworkElement? hoveredElement = null;
        double best = double.MaxValue;

        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (item.Kind == DockItemKind.Separator) continue;
            double target = BaseSize;

            if (_mouse is Point m && ElementAt(i) is FrameworkElement el && el.IsLoaded)
            {
                var c = el.TranslatePoint(new Point(el.ActualWidth / 2, el.ActualHeight / 2), Items);
                double distance = Math.Abs(Axis(m) - Axis(c));

                // Плавная "волна": косинус от максимума под курсором до обычного размера на краю.
                if (distance < range)
                    target = BaseSize + (maxSize - BaseSize) * (Math.Cos(distance / range * Math.PI) + 1) / 2;

                double half = (Vertical ? el.ActualHeight : el.ActualWidth) / 2 + ItemMargin;
                if (distance < half && distance < best)
                {
                    best = distance;
                    hovered = item;
                    hoveredElement = el;
                }
            }

            item.Size += (target - item.Size) * Math.Min(1, dt * 16);
            UpdateBounce(item, now);
        }

        UpdateAutoHide(now, dt);
        UpdateLabel(_dragging ? null : hovered, hoveredElement, dt);
    }

    private void UpdateBounce(DockItem item, DateTime now)
    {
        if (item.BounceStartedAt is not DateTime started) return;
        double t = (now - started).TotalSeconds;
        double amount = 0;
        if (t > 1.4) item.BounceStartedAt = null;
        else amount = Math.Abs(Math.Sin(t * Math.PI / 0.7)) * BaseSize * 0.4; // два прыжка

        switch (_settings.Position)
        {
            case DockPosition.Bottom: item.BounceX = 0; item.BounceY = -amount; break;
            case DockPosition.Left: item.BounceX = amount; item.BounceY = 0; break;
            case DockPosition.Right: item.BounceX = -amount; item.BounceY = 0; break;
        }
    }

    private void UpdateAutoHide(DateTime now, double dt)
    {
        double target = 0;
        if (_settings.AutoHide)
        {
            bool needVisible = _mouse != null || _dragging || _menuOpen;
            if (!needVisible && NativeMethods.GetCursorPos(out var cp))
            {
                try
                {
                    var p = PointFromScreen(new Point(cp.X, cp.Y));
                    needVisible = _settings.Position switch
                    {
                        DockPosition.Bottom => p.Y >= ActualHeight - 3 && p.X >= 0 && p.X <= ActualWidth,
                        DockPosition.Left => p.X <= 2 && p.Y >= 0 && p.Y <= ActualHeight,
                        _ => p.X >= ActualWidth - 3 && p.Y >= 0 && p.Y <= ActualHeight,
                    };
                }
                catch
                {
                    // Окно ещё не готово.
                }
            }
            if (needVisible) _visibleUntil = now.AddSeconds(0.6);
            target = now < _visibleUntil ? 0 : 1;
        }

        _hide += (target - _hide) * Math.Min(1, dt * 10);
        if (Math.Abs(_hide - target) < 0.001) _hide = target;

        double offset = _hide * (PlateThickness + Gap + 16);
        switch (_settings.Position)
        {
            case DockPosition.Bottom: DockShift.X = 0; DockShift.Y = offset; break;
            case DockPosition.Left: DockShift.X = -offset; DockShift.Y = 0; break;
            case DockPosition.Right: DockShift.X = offset; DockShift.Y = 0; break;
        }
    }

    private void UpdateLabel(DockItem? hovered, FrameworkElement? element, double dt)
    {
        double targetOpacity = hovered != null ? 1 - _hide : 0;
        Label.Opacity += (targetOpacity - Label.Opacity) * Math.Min(1, dt * 20);
        if (hovered == null || element == null) return;

        if (LabelText.Text != hovered.Name) LabelText.Text = hovered.Name;
        Label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = Label.DesiredSize.Width, h = Label.DesiredSize.Height;
        var r = element.TransformToVisual(this).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

        double x, y;
        switch (_settings.Position)
        {
            case DockPosition.Left:
                x = r.Right + 14 + hovered.BounceX;
                y = r.Top + r.Height / 2 - h / 2;
                break;
            case DockPosition.Right:
                x = r.Left - w - 14 + hovered.BounceX;
                y = r.Top + r.Height / 2 - h / 2;
                break;
            default:
                x = r.Left + r.Width / 2 - w / 2;
                y = r.Top + hovered.BounceY - h - 10;
                break;
        }
        Canvas.SetLeft(Label, Math.Max(4, Math.Min(ActualWidth - w - 4, x)));
        Canvas.SetTop(Label, Math.Max(0, y));
    }

    // =====================================================================
    //  Мышь: наведение, клики, перетаскивание
    // =====================================================================

    private void DockArea_MouseMove(object sender, MouseEventArgs e)
    {
        _mouse = e.GetPosition(Items);
        // Пока курсор над доком, вся его область ловит мышь — иначе в щелях
        // между увеличенными иконками курсор "проваливался" бы и док дёргался.
        DockArea.Background = HoverZoneBrush;

        if (_pressItem == null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(DockArea);
        if (!_dragging && _pressItem.IsPinned && (p - _pressPoint).Length > 6)
        {
            _dragging = true;
            DockArea.CaptureMouse();
        }
        if (_dragging) UpdateDrag(_pressItem, p);
    }

    private void DockArea_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_dragging) return;
        _mouse = null;
        DockArea.Background = null;
    }

    private void Item_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DockItem item)
        {
            _pressItem = item;
            _pressPoint = e.GetPosition(DockArea);
        }
    }

    private void Item_MouseUp(object sender, MouseButtonEventArgs e)
    {
        // Средняя кнопка — открыть ещё одно окно программы.
        if (e.ChangedButton == MouseButton.Middle && (sender as FrameworkElement)?.DataContext is DockItem { Kind: DockItemKind.App } item)
            Launch(item);
    }

    private void DockArea_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var item = _pressItem;
        _pressItem = null;

        if (_dragging)
        {
            FinishDrag(item, removeIfFar: true);
            e.Handled = true;
            return;
        }

        if (item != null && ItemFromSource(e.OriginalSource) == item)
            Activate(item);
    }

    private void DockArea_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_dragging) FinishDrag(_pressItem, removeIfFar: false);
    }

    private void UpdateDrag(DockItem item, Point pInDock)
    {
        if (_mouse is not Point m) return;

        // Ищем новое место среди закреплённых иконок.
        var pinned = _items.Where(i => i.IsPinned).ToList();
        int newIndex = 0;
        foreach (var other in pinned)
        {
            if (other == item) continue;
            if (ElementAt(_items.IndexOf(other)) is not FrameworkElement el) continue;
            var c = el.TranslatePoint(new Point(el.ActualWidth / 2, el.ActualHeight / 2), Items);
            if (Axis(c) < Axis(m)) newIndex++;
        }
        int oldIndex = pinned.IndexOf(item);
        if (oldIndex >= 0 && newIndex != oldIndex && oldIndex < _settings.Items.Count)
        {
            var entry = _settings.Items[oldIndex];
            _settings.Items.RemoveAt(oldIndex);
            _settings.Items.Insert(Math.Min(newIndex, _settings.Items.Count), entry);
            SyncItems();
        }

        // Если утащили далеко от дока — подсвечиваем, что иконка будет убрана.
        item.Opacity = IsFarFromDock(pInDock) ? 0.35 : 1;
    }

    private bool IsFarFromDock(Point p)
    {
        const double far = 90;
        return _settings.Position switch
        {
            DockPosition.Bottom => p.Y < DockArea.ActualHeight - Plate.ActualHeight - far,
            DockPosition.Left => p.X > Plate.ActualWidth + far,
            _ => p.X < DockArea.ActualWidth - Plate.ActualWidth - far,
        };
    }

    private void FinishDrag(DockItem? item, bool removeIfFar)
    {
        _dragging = false;
        if (DockArea.IsMouseCaptured) DockArea.ReleaseMouseCapture();
        if (item == null) return;

        bool remove = removeIfFar && item.Opacity < 1;
        item.Opacity = 1;
        if (remove) Unpin(item);
        else _settings.Save();
    }

    private static DockItem? ItemFromSource(object? source) =>
        (source as FrameworkElement)?.DataContext as DockItem;

    // =====================================================================
    //  Действия
    // =====================================================================

    private void Activate(DockItem item)
    {
        switch (item.Kind)
        {
            case DockItemKind.Start:
                ShellActions.OpenStartMenu();
                return;
            case DockItemKind.Trash:
                Launch(item);
                return;
            case DockItemKind.Separator:
                return;
        }

        var windows = item.Windows.Where(NativeMethods.IsWindowVisible).ToList();
        if (windows.Count == 0)
        {
            Launch(item);
            return;
        }

        var fg = NativeMethods.GetForegroundWindow();
        int idx = windows.IndexOf(fg);
        if (idx < 0)
            ShellActions.FocusWindow(windows[0]);                         // переключиться на программу
        else if (windows.Count > 1)
            ShellActions.FocusWindow(windows[(idx + 1) % windows.Count]); // следующее окно этой программы
        else
            ShellActions.Minimize(fg);                                    // уже активна — свернуть
    }

    private void Launch(DockItem item, string? arguments = null)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = item.Path,
                Arguments = arguments ?? item.Arguments ?? "",
                UseShellExecute = true,
            });
            if (_settings.AnimateLaunch && item.Kind == DockItemKind.App && item.Windows.Count == 0)
                item.BounceStartedAt = DateTime.Now;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Не удалось запустить «{item.Name}»:\n{ex.Message}", "WinStyler Dock",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Pin(DockItem item)
    {
        if (_settings.Items.Any(i => string.Equals(i.Path, item.Path, StringComparison.OrdinalIgnoreCase))) return;
        _settings.Items.Add(new DockEntry { Name = item.Name, Path = item.Path, Arguments = item.Arguments });
        _settings.Save();
        SyncItems();
    }

    private void Unpin(DockItem item)
    {
        _settings.Items.RemoveAll(i => string.Equals(i.Path, item.Path, StringComparison.OrdinalIgnoreCase));
        _settings.Save();
        SyncItems();
    }

    private void ChangeIcon(DockItem item)
    {
        var dialog = new OpenFileDialog
        {
            Title = $"Иконка для «{item.Name}»",
            Filter = "Картинки|*.png;*.ico;*.jpg;*.jpeg;*.bmp;*.webp|Все файлы|*.*",
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            string dir = Path.Combine(DockSettings.Dir, "icons");
            Directory.CreateDirectory(dir);
            string dest = Path.Combine(dir, $"{Guid.NewGuid():N}{Path.GetExtension(dialog.FileName)}");
            File.Copy(dialog.FileName, dest, true);
            _settings.CustomIcons[IconKey(item)] = dest;
            _settings.Save();
            item.Icon = LoadIcon(item);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Не удалось поставить иконку:\n{ex.Message}", "WinStyler Dock");
        }
    }

    private void ResetIcon(DockItem item)
    {
        if (_settings.CustomIcons.Remove(IconKey(item)))
        {
            _settings.Save();
            item.Icon = LoadIcon(item);
        }
    }

    // =====================================================================
    //  Перетаскивание файлов из проводника
    // =====================================================================

    private void DockArea_DragOver(object sender, DragEventArgs e)
    {
        _mouse = e.GetPosition(Items);
        DockArea.Background = HoverZoneBrush;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            e.Effects = DragDropEffects.None;
        else
            e.Effects = ItemFromSource(e.OriginalSource)?.Kind == DockItemKind.Trash ? DragDropEffects.Move : DragDropEffects.Link;
        e.Handled = true;
    }

    private void DockArea_DragLeave(object sender, DragEventArgs e)
    {
        _mouse = null;
        DockArea.Background = null;
    }

    private void DockArea_Drop(object sender, DragEventArgs e)
    {
        _mouse = null;
        DockArea.Background = null;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;

        var target = ItemFromSource(e.OriginalSource);

        // Бросили на корзину — удаляем (в корзину, можно восстановить).
        if (target?.Kind == DockItemKind.Trash)
        {
            ShellActions.MoveToRecycleBin(files);
            target.Icon = LoadIcon(target);
            return;
        }

        // Бросили документ на программу — открываем его в ней.
        if (target?.Kind == DockItemKind.App && !files.All(AppIdentity.IsLaunchable))
        {
            Launch(target, string.Join(" ", files.Select(f => $"\"{f}\"")));
            return;
        }

        // Иначе — закрепляем в доке.
        foreach (var file in files)
        {
            if (_settings.Items.Any(i => string.Equals(i.Path, file, StringComparison.OrdinalIgnoreCase))) continue;
            _settings.Items.Add(new DockEntry { Name = Path.GetFileNameWithoutExtension(file), Path = file });
        }
        _settings.Save();
        SyncItems();
    }

    // =====================================================================
    //  Контекстные меню
    // =====================================================================

    private static MenuItem Menu(string header, Action action)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => action();
        return mi;
    }

    private void Item_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var el = (FrameworkElement)sender;
        if (el.DataContext is not DockItem item || el.ContextMenu is not ContextMenu menu || item.Kind == DockItemKind.Separator)
        {
            e.Handled = true;
            return;
        }

        menu.Items.Clear();
        switch (item.Kind)
        {
            case DockItemKind.Start:
                menu.Items.Add(Menu("Открыть «Пуск»", ShellActions.OpenStartMenu));
                menu.Items.Add(Menu("Убрать «Пуск» из Dock", () => { _settings.ShowStartButton = false; _settings.Save(); SyncItems(); }));
                break;

            case DockItemKind.Trash:
                menu.Items.Add(Menu("Открыть", () => Launch(item)));
                menu.Items.Add(Menu("Очистить корзину", () => { ShellActions.EmptyRecycleBin(_hwnd); item.Icon = LoadIcon(item); }));
                break;

            default:
                var windows = item.Windows.Where(NativeMethods.IsWindowVisible).ToList();
                foreach (var w in windows.Take(10))
                {
                    var title = NativeMethods.GetText(w);
                    if (title.Length > 60) title = title[..57] + "…";
                    menu.Items.Add(Menu(title, () => ShellActions.FocusWindow(w)));
                }
                if (windows.Count > 0) menu.Items.Add(new Separator());

                menu.Items.Add(Menu(windows.Count > 0 ? "Новое окно" : "Открыть", () => Launch(item)));
                menu.Items.Add(item.IsPinned
                    ? Menu("Убрать из Dock", () => Unpin(item))
                    : Menu("Оставить в Dock", () => Pin(item)));

                string? file = item.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                    ? AppIdentity.ResolveShortcut(item.Path) ?? item.Path
                    : item.Path;
                if (File.Exists(file))
                    menu.Items.Add(Menu("Показать в проводнике", () => Process.Start("explorer.exe", $"/select,\"{file}\"")));

                menu.Items.Add(new Separator());
                menu.Items.Add(Menu("Сменить иконку…", () => ChangeIcon(item)));
                if (_settings.CustomIcons.ContainsKey(IconKey(item)))
                    menu.Items.Add(Menu("Вернуть стандартную иконку", () => ResetIcon(item)));

                if (windows.Count > 0)
                {
                    menu.Items.Add(new Separator());
                    menu.Items.Add(Menu(windows.Count > 1 ? "Закрыть все окна" : "Закрыть", () => windows.ForEach(ShellActions.Close)));
                }
                break;
        }
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    public void OpenSettings()
    {
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow(this);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        var fresh = DockSettings.Load();
        // Служебные флаги панели задач берём текущие, чтобы не потерять исходное состояние.
        fresh.TaskbarHiddenByUs = _settings.TaskbarHiddenByUs;
        fresh.OriginalTaskbarAutoHide = _settings.OriginalTaskbarAutoHide;
        _settings = fresh;
        _cache.Clear();
        _items.Clear();
        _appliedIconStyle = null;
        ApplySettings();
    }

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        Cleanup();
        Application.Current.Shutdown();
    }

    private static SolidColorBrush CreateFrozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
