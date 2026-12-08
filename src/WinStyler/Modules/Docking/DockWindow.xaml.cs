using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using WinStyler.Core.Animation;
using WinStyler.Core.Controls;
using WinStyler.Core.Icons;
using WinStyler.Core.Interop;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Docking;

public sealed class DockTemplateSelector : DataTemplateSelector
{
    public DataTemplate? App { get; init; }
    public DataTemplate? Separator { get; init; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is DockItem { Kind: DockItemKind.Separator } ? Separator : App;
}

/// <summary>Dock в стиле macOS.</summary>
public partial class DockWindow : Window
{
    private const double ItemMargin = 3;
    private const double PlatePadding = 8;
    private const double Gap = 6;
    private const double SeparatorSlot = 1 + 10;
    private const double BottomLabelZone = 64;
    private const double SideLabelZone = 260;
    private const string StartId = "special:start";
    private const string TrashId = "special:trash";
    private const string SeparatorId = "special:separator";

    private static DockSettings D => SettingsStore.Current.Dock;
    private static AppearanceSettings A => SettingsStore.Current.Appearance;
    private static WindowsSettings W => SettingsStore.Current.Windows;

    private readonly ObservableCollection<DockItem> _items = new();
    private readonly Dictionary<string, DockItem> _cache = new();
    private readonly Dictionary<string, long> _runningOrder = new();
    private long _runningCounter;
    private readonly AppBar _appBar = new();
    private readonly GlassBackdropWindow _glass = new();

    private IntPtr _hwnd;
    private Point? _mouse;                 // курсор в координатах окна; null — не над Dock
    private TimeSpan _lastRender;
    private double _hide, _hideVelocity;   // 0 — Dock виден, 1 — спрятан
    private DateTime _visibleUntil = DateTime.MinValue;
    private double _labelShift;
    private bool _menuOpen;
    private string? _iconKey;
    private int _tick;

    private DockItem? _pressItem;
    private Point _pressPoint;
    private bool _dragging;
    private Vector _grabOffset;

    private static readonly Brush HoverZoneBrush = Frozen(Color.FromArgb(1, 0, 0, 0));

    public DockWindow()
    {
        InitializeComponent();

        Items.ItemTemplateSelector = new DockTemplateSelector
        {
            App = (DataTemplate)FindResource("AppTemplate"),
            Separator = (DataTemplate)FindResource("SeparatorTemplate"),
        };
        ApplyLayout();
        Items.ItemsSource = _items;

        // Стекло живёт в отдельном окне ПОД Dock: Dock принадлежит ему и всегда выше.
        new WindowInteropHelper(this).Owner = _glass.Handle;
        _glass.Show();

        SourceInitialized += OnSourceInitialized;
        CompositionTarget.Rendering += OnFrame;
        WindowWatcher.Updated += OnWindowsUpdated;
        WindowWatcher.FullscreenChanged += UpdateVisibility;
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(ApplySettings);
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemParameters.WorkArea)) Dispatcher.BeginInvoke(PositionWindow);
        };


        Closed += (_, _) =>
        {
            Cleanup();
            // Стекло — окно-«подчинённый» Dock: при выходе Windows закрывает его вместе с Dock, второй Close — исключение.
            try { _glass.Close(); } catch (InvalidOperationException) { /* уже закрывается */ }
        };
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.AddExStyle(_hwnd, NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        ApplySettings();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Клик по Dock никогда не забирает фокус — иначе открытое меню закрывается
        // в момент нажатия, и Windows теряет сам клик.
        if (msg == 0x0021 /* WM_MOUSEACTIVATE */)
        {
            handled = true;
            return new IntPtr(3 /* MA_NOACTIVATE */);
        }
        if (_appBar.IsCallback(msg) && wParam.ToInt32() == AppBar.ABN_POSCHANGED) _appBar.Reposition();
        // Windows сама сообщает об открытии/закрытии полноэкранного окна — реагируем сразу.
        if (_appBar.IsCallback(msg) && wParam.ToInt32() == AppBar.ABN_FULLSCREENAPP) Dispatcher.BeginInvoke(WindowWatcher.RefreshFullscreen);
        return IntPtr.Zero;
    }

    public void Cleanup()
    {
        try { _appBar.Remove(); } catch { /* ignore */ }
    }

    // =====================================================================
    //  Настройки и раскладка
    // =====================================================================

    private static bool Vertical => D.Position is DockPosition.Left or DockPosition.Right;
    private static double BaseSize => D.IconSize;
    private static double MaxSize => BaseSize * (1 + D.Magnification * 1.2);
    private static double PlateThickness => BaseSize + PlatePadding * 2;

    public void ApplySettings()
    {
        ApplyLayout();
        // Резервацию края экрана меняем с задержкой: пока тянут ползунок размера, Windows не двигает все окна на каждом шаге.
        _appBarTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(350), System.Windows.Threading.DispatcherPriority.Background, (_, _) => { _appBarTimer!.Stop(); ApplyAppBar(); }, Dispatcher);
        _appBarTimer.Stop();
        _appBarTimer.Start();
        PositionWindow();

        string key = $"{A.IconStyle}|{ThemeManager.DarkIcons}";
        if (_iconKey != key)
        {
            _iconKey = key;
            foreach (var item in _cache.Values) item.Icon = LoadIcon(item);
        }
        SyncItems();
        UpdateVisibility();
    }

    private void ApplyLayout()
    {
        var pos = D.Position;
        // Панель и стиль контейнеров меняем только при смене положения или отступов — иначе WPF пересоздаёт все иконки.
        string layoutKey = $"{pos}|{ItemMargin}";
        if (_layoutKey != layoutKey)
        {
            _layoutKey = layoutKey;
            Items.ItemsPanel = (ItemsPanelTemplate)FindResource(Vertical ? "VerticalPanel" : "HorizontalPanel");
            Items.ItemContainerStyle = ContainerStyle(pos);
        }
        ApplyLayoutRest(pos);
    }

    private string _layoutKey = "";

    private Style ContainerStyle(DockPosition pos)
    {
        var container = new Style(typeof(ContentPresenter));
        container.Setters.Add(new Setter(MarginProperty, Vertical
            ? new Thickness(0, ItemMargin, 0, ItemMargin)
            : new Thickness(ItemMargin, 0, ItemMargin, 0)));
        switch (pos)
        {
            case DockPosition.Bottom: container.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Bottom)); break;
            case DockPosition.Top: container.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Top)); break;
            case DockPosition.Left: container.Setters.Add(new Setter(HorizontalAlignmentProperty, HorizontalAlignment.Left)); break;
            case DockPosition.Right: container.Setters.Add(new Setter(HorizontalAlignmentProperty, HorizontalAlignment.Right)); break;
        }
        return container;
    }

    private void ApplyLayoutRest(DockPosition pos)
    {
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
            case DockPosition.Top:
                Resources["IndicatorH"] = HorizontalAlignment.Center;
                Resources["IndicatorV"] = VerticalAlignment.Top;
                Resources["IndicatorMargin"] = new Thickness(0, -6.5, 0, 0);
                Resources["SepW"] = 1.0;
                Resources["SepH"] = sepLen;
                Resources["SepMargin"] = new Thickness(5, sepOffset, 5, 0);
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

        var st = D.Style;
        double radius = Math.Round(st.Corner >= 0 ? PlateThickness * 0.5 * Math.Clamp(st.Corner, 0, 1) : PlateThickness * 0.3);
        Plate.CornerRadius = new CornerRadius(radius);
        PlateShine.CornerRadius = new CornerRadius(Math.Max(0, radius - 1));
        ApplyStyle();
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
            case DockPosition.Top:
                DockArea.HorizontalAlignment = HorizontalAlignment.Center;
                DockArea.VerticalAlignment = VerticalAlignment.Top;
                DockArea.Margin = new Thickness(0, Gap, 0, 0);
                Plate.HorizontalAlignment = HorizontalAlignment.Stretch;
                Plate.VerticalAlignment = VerticalAlignment.Top;
                Plate.Height = PlateThickness;
                Items.HorizontalAlignment = HorizontalAlignment.Center;
                Items.VerticalAlignment = VerticalAlignment.Top;
                Items.Margin = new Thickness(PlatePadding, PlatePadding, PlatePadding, 0);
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
        DockSlot.Vertical = Vertical;
        DockSlot.Along = D.AlongEdge;
    }

    private bool _blur = true;

    /// <summary>Свой стиль подложки: цвет, градиент, картинка, рамка, свечение.</summary>
    private void ApplyStyle()
    {
        var look = SurfacePainter.Paint(D.Style, ThemeManager.DockTint, ThemeManager.DockAlpha);
        _blur = look.Blur;
        Plate.Background = look.Base;
        PlateShine.Background = look.Overlay;
        if (look.BorderBrush != null)
        {
            Plate.BorderBrush = look.BorderBrush;
            Plate.BorderThickness = new Thickness(look.BorderWidth);
            PlateShine.BorderThickness = new Thickness(0);
        }
        else
        {
            Plate.SetResourceReference(Border.BorderBrushProperty, "Glass.Outline");
            Plate.BorderThickness = new Thickness(1);
            PlateShine.BorderThickness = new Thickness(1);
        }
        Plate.Effect = look.GlowColor is Color g
            ? new System.Windows.Media.Effects.DropShadowEffect { Color = g, BlurRadius = 26, ShadowDepth = 0, Opacity = 0.85, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance }
            : null;
        // Подписи над иконками — шрифт и цвет из раздела "Текст".
        var st = D.Style;
        if (string.IsNullOrWhiteSpace(st.FontFamily)) LabelText.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        else LabelText.FontFamily = new FontFamily(st.FontFamily + ", Segoe UI");
        LabelText.FontSize = Math.Round(13 * Math.Clamp(st.FontScale, 0.8, 1.4), 1);
        LabelText.FontWeight = st.FontWeight switch { "Medium" => FontWeights.Medium, "SemiBold" => FontWeights.SemiBold, "Bold" => FontWeights.Bold, _ => FontWeights.Normal };
        if (st.TextMode != TextMode.Auto && look.TextColor is Color tc) LabelText.Foreground = new SolidColorBrush(tc);
        else LabelText.SetResourceReference(TextBlock.ForegroundProperty, "Glass.Text");
        UpdateGlass();
    }

    private void PositionWindow()
    {
        // Своя панель задач: весь экран, кроме места под строку меню (у какого бы края она ни стояла).
        var inset = Shell.MenuBarInset;
        Rect area = W.ReplaceTaskbar
            ? new Rect(inset.Left, inset.Top,
                SystemParameters.PrimaryScreenWidth - inset.Left - inset.Right,
                SystemParameters.PrimaryScreenHeight - inset.Top - inset.Bottom)
            : SystemParameters.WorkArea;
        double thickness = MaxSize + PlatePadding * 2 + Gap;
        double across = thickness + (Vertical ? SideLabelZone : BottomLabelZone);
        // Отступ от края: 1 — Dock у противоположного края экрана.
        _edgeDistance = Math.Round(Math.Clamp(D.FromEdge, 0, 1) * Math.Max(0, (Vertical ? area.Width : area.Height) - across));

        switch (D.Position)
        {
            case DockPosition.Bottom:
                Width = area.Width;
                Height = across;
                Left = area.Left;
                Top = area.Bottom - Height - _edgeDistance;
                break;
            case DockPosition.Top:
                Width = area.Width;
                Height = across;
                Left = area.Left;
                Top = area.Top + _edgeDistance;
                break;
            case DockPosition.Left:
                Width = across;
                Height = area.Height;
                Left = area.Left + _edgeDistance;
                Top = area.Top;
                break;
            case DockPosition.Right:
                Width = across;
                Height = area.Height;
                Left = area.Right - Width - _edgeDistance;
                Top = area.Top;
                break;
        }
    }

    /// <summary>На сколько DIP Dock отодвинут от края экрана.</summary>
    private double _edgeDistance;

    /// <summary>Dock заметно отодвинут от края — «парит» над окнами: место у края не резервируется, прячется он с растворением.</summary>
    private bool Floating => _edgeDistance > MaxReservedDistance;

    private const double MaxReservedDistance = 48;

    /// <summary>Для «Пуска»: от края экрана до внутренней стороны отодвинутого Dock (0 — Dock у края).</summary>
    public double FloatingSpace => Floating ? _edgeDistance + PlateThickness + Gap : 0;

    /// <summary>Резервируем место под Dock, чтобы развёрнутые окна не заезжали под него.</summary>
    private System.Windows.Threading.DispatcherTimer? _appBarTimer;

    private void ApplyAppBar()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (W.ReplaceTaskbar && !D.AutoHide && !Floating)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            int px = (int)Math.Ceiling((PlateThickness + Gap + _edgeDistance) * (Vertical ? dpi.DpiScaleX : dpi.DpiScaleY));
            uint edge = D.Position switch
            {
                DockPosition.Left => AppBar.ABE_LEFT,
                DockPosition.Right => AppBar.ABE_RIGHT,
                DockPosition.Top => AppBar.ABE_TOP,
                _ => AppBar.ABE_BOTTOM,
            };
            _appBar.Set(_hwnd, edge, px);
        }
        else
        {
            _appBar.Remove();
        }
    }

    private bool _fullscreen;

    /// <summary>Полноэкранная программа: Dock уезжает за край и выезжает, только если курсор коснётся края экрана.</summary>
    private static bool FullscreenAutoHide => WindowWatcher.FullscreenActive && D.RevealInFullscreen;

    private void UpdateVisibility()
    {
        bool fs = WindowWatcher.FullscreenActive;
        if (fs && !_fullscreen)
        {
            // Входим в полноэкранный режим — Dock сразу прячется, без «проезда» по видео.
            _visibleUntil = DateTime.MinValue;
            _hide = 1;
            _hideVelocity = 0;
        }
        _fullscreen = fs;
        var v = fs && !D.RevealInFullscreen ? Visibility.Hidden : Visibility.Visible;
        if (Visibility != v) Visibility = v;
        if (v != Visibility.Visible) _glass.SetShown(false);
    }

    private bool _raised;

    /// <summary>Поднять Dock над всеми «поверх всех» окнами (вызывается перед показом «Пуска»).</summary>
    public void BringOnTop()
    {
        if (_hwnd == IntPtr.Zero) return;
        var glass = new WindowInteropHelper(_glass).Handle;
        if (glass != IntPtr.Zero)
            NativeMethods.SetWindowPos(glass, new IntPtr(-1), 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        NativeMethods.SetWindowPos(_hwnd, new IntPtr(-1), 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>Поднять Dock над полноэкранным окном (оно тоже бывает «поверх всех»).</summary>
    private void RaiseAboveFullscreen(bool shown)
    {
        if (shown == _raised || _hwnd == IntPtr.Zero) return;
        _raised = shown;
        if (!shown) return;
        var glass = new WindowInteropHelper(_glass).Handle;
        if (glass != IntPtr.Zero)
            NativeMethods.SetWindowPos(glass, new IntPtr(-1), 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        NativeMethods.SetWindowPos(_hwnd, new IntPtr(-1), 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    // =====================================================================
    //  Содержимое
    // =====================================================================

    private DockItem GetOrCreate(string id, Func<DockItem> factory)
    {
        if (_cache.TryGetValue(id, out var existing)) return existing;
        var item = factory();
        item.Size = 0;          // новая иконка "вырастает"
        item.Appearing = true;
        item.Icon = LoadIcon(item);
        _cache[id] = item;
        return item;
    }

    private static string IconKey(DockItem item) => item.Path.ToLowerInvariant();

    private ImageSource? LoadIcon(DockItem item)
    {
        bool dark = ThemeManager.DarkIcons;
        switch (item.Kind)
        {
            case DockItemKind.Separator: return null;
            case DockItemKind.Start: return IconStyler.StartIcon(A.IconStyle, dark);
        }

        if (D.CustomIcons.TryGetValue(IconKey(item), out var custom) && File.Exists(custom))
        {
            var img = IconStyler.LoadFile(custom);
            if (img != null) return img;
        }

        var raw = IconLoader.Load(item.Kind == DockItemKind.Trash ? ShellActions.RecycleBinParsingName : item.Path);
        return raw == null ? null : IconStyler.Style(raw, A.IconStyle, dark);
    }

    private void OnWindowsUpdated()
    {
        _tick++;
        if (!_dragging) SyncItems();
        if (_tick % 6 == 0 && _cache.TryGetValue(TrashId, out var trash)) trash.Icon = LoadIcon(trash);
    }

    /// <summary>[Пуск] + закреплённые + открытые незакреплённые + | + [Корзина].</summary>
    private void SyncItems()
    {
        var groups = WindowWatcher.Groups;
        var desired = new List<DockItem>();
        var used = new HashSet<AppWindowGroup>();

        if (D.ShowStartButton)
            desired.Add(GetOrCreate(StartId, () => new DockItem { Id = StartId, Kind = DockItemKind.Start, Name = L.T("Пуск") }));

        foreach (var entry in D.Items)
        {
            string id = "pin:" + entry.Path.ToLowerInvariant();
            var item = GetOrCreate(id, () => new DockItem
            {
                Id = id,
                Name = entry.Name,
                Path = entry.Path,
                Arguments = entry.Arguments,
                IsPinned = true,
                MatchKeys = AppIdentity.KeysFor(entry.Path),
            });
            item.Name = entry.Name;
            var windows = new List<IntPtr>();
            var pids = new List<int>();
            foreach (var g in groups)
            {
                if (!g.Keys.Overlaps(item.MatchKeys)) continue;
                used.Add(g);
                windows.AddRange(g.Windows);
                pids.AddRange(g.Pids);
            }
            // Окна нашего Проводника принадлежат WinStyler, но в Dock показываем их на иконке "Проводника".
            if (Finder.Finder.HandlesDockPath(entry.Path) && !Directory.Exists(entry.Path)) windows.AddRange(Finder.Finder.Handles);
            item.Windows = windows;
            item.Pids = pids;
            desired.Add(item);
        }

        if (D.ShowRunningApps)
        {
            // Как в macOS: незакреплённая программа встаёт в конец и держит своё место,
            // а не прыгает вслед за порядком окон на экране.
            var running = new List<(long Order, DockItem Item)>();
            foreach (var g in groups)
            {
                if (used.Contains(g)) continue;
                string id = "run:" + g.PrimaryKey;
                var item = GetOrCreate(id, () => new DockItem { Id = id, Name = g.Name, Path = g.LaunchPath, MatchKeys = new HashSet<string>(g.Keys) });
                item.Windows = g.Windows.ToList();
                item.Pids = g.Pids.ToList();
                if (!_runningOrder.TryGetValue(id, out var order)) _runningOrder[id] = order = ++_runningCounter;
                running.Add((order, item));
            }
            foreach (var r in running.OrderBy(r => r.Order)) desired.Add(r.Item);
            var alive = running.Select(r => r.Item.Id).ToHashSet();
            foreach (var gone in _runningOrder.Keys.Where(k => !alive.Contains(k)).ToList()) _runningOrder.Remove(gone);
        }

        if (D.ShowTrash)
        {
            desired.Add(GetOrCreate(SeparatorId, () => new DockItem { Id = SeparatorId, Kind = DockItemKind.Separator }));
            desired.Add(GetOrCreate(TrashId, () => new DockItem { Id = TrashId, Kind = DockItemKind.Trash, Name = L.T("Корзина"), Path = ShellActions.RecycleBinLaunch }));
        }

        foreach (var item in desired)
        {
            item.Removing = false;
            item.Indicator = D.ShowIndicators && item.Kind == DockItemKind.App && item.Windows.Count > 0;
        }

        // Исчезнувшие иконки не пропадают мгновенно, а плавно "схлопываются".
        var final = new List<DockItem>(desired);
        var desiredSet = new HashSet<DockItem>(desired);
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            if (desiredSet.Contains(it) || it.Kind == DockItemKind.Separator) continue;
            it.Removing = true;
            final.Insert(Math.Min(i, final.Count), it);
        }

        for (int i = 0; i < final.Count; i++)
        {
            if (i < _items.Count && ReferenceEquals(_items[i], final[i])) continue;
            int existing = _items.IndexOf(final[i]);
            if (existing >= 0) _items.Move(existing, i);
            else _items.Insert(i, final[i]);
        }
        while (_items.Count > final.Count) _items.RemoveAt(_items.Count - 1);

        var keep = final.Select(f => f.Id).ToHashSet();
        foreach (var id in _cache.Keys.Where(k => !keep.Contains(k)).ToList()) _cache.Remove(id);
    }

    // =====================================================================
    //  Анимация — каждый кадр
    // =====================================================================

    private static double Axis(Point p) => Vertical ? p.Y : p.X;

    private FrameworkElement? ElementAt(int index)
    {
        if (Items.ItemContainerGenerator.ContainerFromIndex(index) is not ContentPresenter cp) return null;
        if (VisualTreeHelper.GetChildrenCount(cp) == 0) return null;
        return VisualTreeHelper.GetChild(cp, 0) as FrameworkElement;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        // Берём настоящее время кадра — так анимация ровная при любой частоте монитора.
        var renderTime = ((RenderingEventArgs)e).RenderingTime;
        if (renderTime == _lastRender) return;
        double dt = _lastRender == TimeSpan.Zero ? 1 / 60.0 : (renderTime - _lastRender).TotalSeconds;
        _lastRender = renderTime;
        dt = Math.Clamp(dt, 0, 1 / 20.0);
        if (Visibility != Visibility.Visible) return;

        var now = DateTime.Now;
        bool leftDown = (NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0;
        double baseSize = BaseSize, maxSize = MaxSize;
        double range = (baseSize + ItemMargin * 2) * D.MagnifyRange;

        // "Волна" увеличения считается от неподвижной раскладки (как в macOS),
        // поэтому иконки не дрожат, когда соседние растут.
        double total = 0;
        foreach (var item in _items)
            total += item.Kind == DockItemKind.Separator ? SeparatorSlot + ItemMargin * 2 : (item.Removing ? 0 : baseSize + ItemMargin * 2);

        // Курсор — в координатах неподвижной раскладки: от центра «спокойного» Dock (а не окна:
        // Dock может стоять левее или правее центра) и без сдвига, который даёт край экрана.
        // Раньше считалось от центра окна, и у сдвинутого Dock увеличивалась не та иконка.
        double? mouseAxis = null;
        if (_mouse is Point m && D.Magnification > 0)
            mouseAxis = Axis(TranslatePoint(m, DockSlot)) - DockSlot.Shift - DockSlot.StaticCenter;

        double pos = -total / 2;
        var finished = new List<DockItem>();
        foreach (var item in _items)
        {
            if (item.Kind == DockItemKind.Separator)
            {
                pos += SeparatorSlot + ItemMargin * 2;
                continue;
            }

            double slot = item.Removing ? 0 : baseSize + ItemMargin * 2;
            double center = pos + slot / 2;
            pos += slot;

            double target = item.Removing ? 0 : baseSize;
            if (!item.Removing && mouseAxis is double ma)
            {
                double d = Math.Abs(ma - center);
                if (d < range) target = baseSize + (maxSize - baseSize) * (Math.Cos(d / range * Math.PI) + 1) / 2;
            }

            double size = item.Size;
            Spring.Step(ref size, ref item.SizeVelocity, target, dt, stiffness: 520, damping: 0.92);
            item.Size = Math.Max(0, size);

            if (item.Appearing && item.Size >= baseSize * 0.97) item.Appearing = false;
            item.Fade = item.Appearing || item.Removing ? Math.Clamp(item.Size / baseSize, 0, 1) : 1;
            if (item.Removing && item.Size < 0.5) finished.Add(item);

            UpdateBounce(item, now);
            UpdateDragOffset(item, dt);

            // Затемнение при нажатии: быстро темнеет, плавно светлеет.
            if (item.Pressed && !_menuOpen && !leftDown) item.Pressed = false;
            item.PressedOpacity = Spring.Approach(item.PressedOpacity, item.Pressed ? 0.38 : 0, dt, item.Pressed ? 40 : 12);
        }

        foreach (var item in finished)
        {
            _items.Remove(item);
            _cache.Remove(item.Id);
        }

        // На сколько Dock сейчас длиннее «спокойного» — EdgeSlot растит его поровну в обе стороны.
        double growth = 0;
        foreach (var item in _items)
            if (item.Kind != DockItemKind.Separator) growth += item.Size - (item.Removing ? 0 : baseSize);
        DockSlot.Growth = Math.Max(0, growth);

        // Размеры иконок в этом кадре поменялись — сначала раскладка, потом ставим
        // перетаскиваемую иконку под курсор. Иначе она отставала бы на кадр и дрожала.
        if (_dragging && _pressItem != null)
        {
            Items.UpdateLayout();
            UpdateDragOffset(_pressItem, 0);
        }

        UpdateAutoHide(now, dt);
        UpdateLabel(dt);
        UpdateGlass();
    }

    private void UpdateBounce(DockItem item, DateTime now)
    {
        if (item.BounceStartedAt is not DateTime started) return;
        double t = (now - started).TotalSeconds;
        double amount = 0;
        const double hop = 0.5;
        if (t >= hop * 2)
        {
            item.BounceStartedAt = null;
        }
        else
        {
            // Два "прыжка" по параболе: первый выше, второй ниже — как настоящий мячик.
            double phase = (t % hop) / hop;
            double height = t < hop ? 1.0 : 0.55;
            amount = 4 * phase * (1 - phase) * height * BaseSize * 0.42;
        }

        switch (D.Position)
        {
            case DockPosition.Bottom: item.BounceX = 0; item.BounceY = -amount; break;
            case DockPosition.Top: item.BounceX = 0; item.BounceY = amount; break;
            case DockPosition.Left: item.BounceX = amount; item.BounceY = 0; break;
            case DockPosition.Right: item.BounceX = -amount; item.BounceY = 0; break;
        }
    }

    /// <summary>Перетаскиваемая иконка висит под курсором и рисуется поверх соседей; отпущенная — плавно встаёт в своё гнездо.</summary>
    private void UpdateDragOffset(DockItem item, double dt)
    {
        bool held = _dragging && item == _pressItem && _mouse is Point;
        if (Items.ItemContainerGenerator.ContainerFromItem(item) is UIElement cp)
            Panel.SetZIndex(cp, held || Math.Abs(item.DragX) + Math.Abs(item.DragY) > 0.5 ? 1 : 0);

        if (held && SlotCenter(item) is Point c)
        {
            var m = TranslatePoint(_mouse!.Value, Items);
            item.DragX = m.X - c.X - _grabOffset.X;
            item.DragY = m.Y - c.Y - _grabOffset.Y;
            item.DragVelocityX = item.DragVelocityY = 0;
            item.Settling = true;
            return;
        }
        if (item.DragX == 0 && item.DragY == 0 && item.DragVelocityX == 0 && item.DragVelocityY == 0)
        {
            item.Settling = false;
            return;
        }

        // Соседи разъезжаются ровно, без перелёта; отпущенная иконка встаёт на место с лёгкой упругостью.
        double stiffness = item.Settling ? 300 : 420;
        double damping = item.Settling ? 0.78 : 1;
        double x = item.DragX, y = item.DragY;
        Spring.Step(ref x, ref item.DragVelocityX, 0, dt, stiffness, damping);
        Spring.Step(ref y, ref item.DragVelocityY, 0, dt, stiffness, damping);
        if (Math.Abs(x) < 0.05 && Math.Abs(item.DragVelocityX) < 0.5) { x = 0; item.DragVelocityX = 0; }
        if (Math.Abs(y) < 0.05 && Math.Abs(item.DragVelocityY) < 0.5) { y = 0; item.DragVelocityY = 0; }
        item.DragX = x;
        item.DragY = y;
    }

    private void UpdateAutoHide(DateTime now, double dt)
    {
        double target = 0;
        bool fullscreen = FullscreenAutoHide;
        if (D.AutoHide || fullscreen)
        {
            // В полноэкранном режиме Dock выезжает только от самого края, а не от наведения на спрятанный Dock.
            // В игре курсор при обзоре мышью упирается в край — от края Dock там выезжает, только если это включено.
            bool edgeReveal = !fullscreen || D.EdgeRevealInFullscreen;
            bool needVisible = (edgeReveal && _mouse != null && (!fullscreen || _hide < 0.5)) || _dragging || _menuOpen;
            if (!needVisible && edgeReveal && NativeMethods.GetCursorPos(out var cp))
            {
                try
                {
                    var p = PointFromScreen(new Point(cp.X, cp.Y));
                    // Край экрана в пикселях: если Dock стоит над панелью задач, курсор может уйти ниже окна Dock.
                    var screen = NativeMethods.PrimaryMonitorRect();
                    // Отодвинутый от края Dock выезжает только от края экрана: край его окна — посреди экрана.
                    bool atWindowEdge = !Floating;
                    needVisible = D.Position switch
                    {
                        DockPosition.Bottom => ((atWindowEdge && p.Y >= ActualHeight - 3) || cp.Y >= screen.Bottom - 2) && p.X >= 0 && p.X <= ActualWidth,
                        DockPosition.Top => ((atWindowEdge && p.Y <= 2) || cp.Y <= screen.Top + 1) && p.X >= 0 && p.X <= ActualWidth,
                        DockPosition.Left => ((atWindowEdge && p.X <= 2) || cp.X <= screen.Left + 1) && p.Y >= 0 && p.Y <= ActualHeight,
                        _ => ((atWindowEdge && p.X >= ActualWidth - 3) || cp.X >= screen.Right - 2) && p.Y >= 0 && p.Y <= ActualHeight,
                    };
                }
                catch
                {
                    // окно ещё не готово
                }
            }
            if (needVisible) _visibleUntil = now.AddSeconds(fullscreen ? Math.Clamp(D.AutoHideDelay, 0.4, 30) : Math.Clamp(D.AutoHideDelay, 0, 30));
            target = now < _visibleUntil ? 0 : 1;
        }
        RaiseAboveFullscreen(fullscreen && target == 0);

        Spring.Step(ref _hide, ref _hideVelocity, target, dt, stiffness: 180, damping: 1);
        double offset = Math.Clamp(_hide, 0, 1.05) * (PlateThickness + Gap + 18);
        // Отодвинутый Dock не может уехать за край экрана — он растворяется, чуть сдвигаясь к краю.
        double fade = Floating ? Math.Clamp(1 - _hide, 0, 1) : 1;
        if (Math.Abs(DockArea.Opacity - fade) > 0.001) DockArea.Opacity = fade;
        if (Floating) offset *= 0.35;
        switch (D.Position)
        {
            case DockPosition.Bottom: DockShift.X = 0; DockShift.Y = offset; break;
            case DockPosition.Top: DockShift.X = 0; DockShift.Y = -offset; break;
            case DockPosition.Left: DockShift.X = -offset; DockShift.Y = 0; break;
            case DockPosition.Right: DockShift.X = offset; DockShift.Y = 0; break;
        }
    }

    private void UpdateLabel(double dt)
    {
        DockItem? hovered = null;
        Rect bounds = Rect.Empty;
        if (_mouse is Point m && !_dragging)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                if (item.Kind == DockItemKind.Separator || item.Removing) continue;
                if (ElementAt(i) is not FrameworkElement el || !el.IsLoaded) continue;
                var r = el.TransformToAncestor(this).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
                double a = Axis(m);
                double start = Vertical ? r.Top : r.Left, end = Vertical ? r.Bottom : r.Right;
                if (a >= start - ItemMargin && a <= end + ItemMargin)
                {
                    hovered = item;
                    bounds = r;
                    break;
                }
            }
        }

        double targetOpacity = hovered != null ? 1 - _hide : 0;
        Label.Opacity = Spring.Approach(Label.Opacity, targetOpacity, dt, hovered != null ? 22 : 16);
        _labelShift = Spring.Approach(_labelShift, hovered != null ? 0 : 5, dt, 18);
        if (hovered == null) return;

        if (LabelText.Text != hovered.Name) LabelText.Text = hovered.Name;
        Label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = Label.DesiredSize.Width, h = Label.DesiredSize.Height;

        double x, y;
        switch (D.Position)
        {
            case DockPosition.Left:
                x = bounds.Right + 14 + hovered.BounceX - _labelShift;
                y = bounds.Top + bounds.Height / 2 - h / 2;
                break;
            case DockPosition.Right:
                x = bounds.Left - w - 14 + hovered.BounceX + _labelShift;
                y = bounds.Top + bounds.Height / 2 - h / 2;
                break;
            case DockPosition.Top:
                x = bounds.Left + bounds.Width / 2 - w / 2;
                y = bounds.Bottom + hovered.BounceY + 10 - _labelShift;
                break;
            default:
                x = bounds.Left + bounds.Width / 2 - w / 2;
                y = bounds.Top + hovered.BounceY - h - 10 + _labelShift;
                break;
        }
        Canvas.SetLeft(Label, Math.Max(4, Math.Min(ActualWidth - w - 4, x)));
        Canvas.SetTop(Label, Math.Max(0, y));
    }

    /// <summary>Ставим стекло ровно под подложку Dock.</summary>
    private void UpdateGlass()
    {
        // Растворяющийся (отодвинутый от края) Dock: стекло — отдельное окно, его прозрачностью не растворить — убираем сразу.
        if (!_blur || Plate.ActualWidth <= 0 || !IsLoaded || DockArea.Opacity < 0.98)
        {
            _glass.SetShown(false);
            return;
        }
        try
        {
            var tl = Plate.PointToScreen(new Point(0, 0));
            var br = Plate.PointToScreen(new Point(Plate.ActualWidth, Plate.ActualHeight));
            var wtl = PointToScreen(new Point(0, 0));
            var wbr = PointToScreen(new Point(ActualWidth, ActualHeight));

            // Не вылезаем за пределы окна Dock (когда он уезжает при автоскрытии).
            double l = Math.Max(tl.X, wtl.X), t = Math.Max(tl.Y, wtl.Y);
            double r = Math.Min(br.X, wbr.X), b = Math.Min(br.Y, wbr.Y);
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int radius = (int)Math.Round(Plate.CornerRadius.TopLeft * scale);

            _glass.Place((int)Math.Round(l) + 1, (int)Math.Round(t) + 1,
                (int)Math.Round(r - l) - 2, (int)Math.Round(b - t) - 2, radius);
        }
        catch
        {
            _glass.SetShown(false);
        }
    }

    // =====================================================================
    //  Мышь
    // =====================================================================

    private void DockArea_MouseMove(object sender, MouseEventArgs e)
    {
        _mouse = e.GetPosition(this);
        DockArea.Background = HoverZoneBrush;

        if (_pressItem == null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(DockArea);
        // Тащить можно любую программу — и закреплённую, и просто открытую. "Пуск" и Корзина стоят на месте.
        if (!_dragging && _pressItem.Kind == DockItemKind.App && (p - _pressPoint).Length > 6)
        {
            _dragging = true;
            _pressItem.Pressed = false;
            // Запоминаем, за какое место иконки взялись, — она не "прыгает" центром под курсор.
            _grabOffset = SlotCenter(_pressItem) is Point c ? e.GetPosition(Items) - c : new Vector();
            DockArea.CaptureMouse();
        }
        if (_dragging) UpdateDrag(_pressItem, p, e.GetPosition(Items));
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
            item.Pressed = true;
        }
    }

    private void Item_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && (sender as FrameworkElement)?.DataContext is DockItem { Kind: DockItemKind.App } item)
            Launch(item);
    }

    private void DockArea_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var item = _pressItem;
        _pressItem = null;
        if (item != null) item.Pressed = false;
        if (_dragging)
        {
            FinishDrag(item, removeIfFar: true);
            e.Handled = true;
            return;
        }
        if (item != null && ItemFromSource(e.OriginalSource) == item) Activate(item);
    }

    private void DockArea_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_dragging) FinishDrag(_pressItem, removeIfFar: false);
    }

    /// <summary>Иконки программ в Dock по порядку (без "Пуска", разделителя и Корзины).</summary>
    private List<DockItem> AppItems() => _items.Where(i => i.Kind == DockItemKind.App && !i.Removing).ToList();

    /// <summary>Центр "гнезда" иконки в координатах Items — без учёта сдвига при перетаскивании.</summary>
    private Point? SlotCenter(DockItem item)
    {
        if (Items.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement cp || !cp.IsLoaded) return null;
        return cp.TranslatePoint(new Point(cp.ActualWidth / 2, cp.ActualHeight / 2), Items);
    }

    /// <summary>
    /// Пока иконку тащат, меняем порядок только на экране — соседи расступаются.
    /// В настройки порядок записывается, когда иконку отпустят (<see cref="CommitOrder"/>).
    /// </summary>
    private void UpdateDrag(DockItem item, Point pInDock, Point pInItems)
    {
        var apps = AppItems();
        int oldIndex = apps.IndexOf(item);
        if (oldIndex < 0) return;

        // Сравниваем по центру самой иконки (а не по курсору) — тогда место меняется ровно
        // тогда, когда иконка наполовину заехала на соседа, и ничего не "мигает" туда-сюда.
        double probe = Axis(pInItems) - (Vertical ? _grabOffset.Y : _grabOffset.X);
        int newIndex = 0;
        foreach (var other in apps)
        {
            if (other == item || SlotCenter(other) is not Point c) continue;
            if (Axis(c) < probe) newIndex++;
        }
        if (newIndex != oldIndex) MoveSmoothly(item, apps, newIndex);

        // Утащили закреплённую иконку далеко от Dock — отпустите, и она открепится.
        item.Opacity = item.IsPinned && IsFarFromDock(pInDock) ? 0.35 : 1;
    }

    /// <summary>
    /// Переставляем иконку так, чтобы соседи не прыгали, а плавно разъезжались:
    /// запоминаем, где они были, пересчитываем раскладку и сдвигаем их обратно на разницу —
    /// дальше пружина в <see cref="UpdateDragOffset"/> довозит их до новых мест.
    /// </summary>
    private void MoveSmoothly(DockItem item, List<DockItem> apps, int newIndex)
    {
        KeepInPlace(() => _items.Move(_items.IndexOf(item), _items.IndexOf(apps[newIndex])), except: item);
        // Перетаскиваемая иконка остаётся точно под курсором уже в этом кадре.
        UpdateDragOffset(item, 0);
    }

    /// <summary>Меняем порядок иконок так, чтобы на экране они не прыгнули, а потом плавно доехали до новых мест.</summary>
    private void KeepInPlace(Action change, DockItem? except = null)
    {
        var before = new Dictionary<DockItem, Point>();
        foreach (var a in AppItems())
            if (a != except && SlotCenter(a) is Point p) before[a] = new Point(p.X + a.DragX, p.Y + a.DragY);

        change();
        Items.UpdateLayout();

        foreach (var (a, was) in before)
        {
            if (SlotCenter(a) is not Point now) continue;
            a.DragX = was.X - now.X;
            a.DragY = was.Y - now.Y;
        }
    }

    /// <summary>Запоминаем порядок, в который пользователь расставил иконки.</summary>
    private void CommitOrder(DockItem dragged)
    {
        var apps = AppItems();

        // Открытую программу поставили среди закреплённых — значит, её хотят держать тут: закрепляем (как в macOS).
        int at = apps.IndexOf(dragged);
        if (!dragged.IsPinned && at >= 0 && apps.Skip(at + 1).Any(i => i.IsPinned))
            PinInPlace(dragged);

        var entries = new List<DockEntry>();
        foreach (var it in apps.Where(i => i.IsPinned))
        {
            var entry = D.Items.FirstOrDefault(e => string.Equals(e.Path, it.Path, StringComparison.OrdinalIgnoreCase))
                        ?? new DockEntry { Name = it.Name, Path = it.Path, Arguments = it.Arguments };
            if (!entries.Contains(entry)) entries.Add(entry);
        }
        // Закреплённые, которых сейчас нет на экране (на всякий случай), не теряем.
        entries.AddRange(D.Items.Where(e => !entries.Contains(e)));
        D.Items.Clear();
        D.Items.AddRange(entries);

        // Незакреплённые открытые программы тоже держат новый порядок.
        foreach (var it in apps.Where(i => !i.IsPinned)) _runningOrder[it.Id] = ++_runningCounter;

        SettingsStore.SaveSoon();
        KeepInPlace(SyncItems);
    }

    /// <summary>
    /// Превращаем иконку открытой программы в закреплённую, не пересоздавая её —
    /// иначе она бы "схлопнулась" и выросла заново.
    /// </summary>
    private void PinInPlace(DockItem item)
    {
        string newId = "pin:" + item.Path.ToLowerInvariant();
        if (_cache.ContainsKey(newId)) return;
        _cache.Remove(item.Id);
        _runningOrder.Remove(item.Id);
        item.Id = newId;
        item.IsPinned = true;
        item.MatchKeys.UnionWith(AppIdentity.KeysFor(item.Path));
        _cache[newId] = item;
    }

    private bool IsFarFromDock(Point p)
    {
        const double far = 90;
        return D.Position switch
        {
            DockPosition.Bottom => p.Y < DockArea.ActualHeight - Plate.ActualHeight - far,
            DockPosition.Top => p.Y > Plate.ActualHeight + far,
            DockPosition.Left => p.X > Plate.ActualWidth + far,
            _ => p.X < DockArea.ActualWidth - Plate.ActualWidth - far,
        };
    }

    private void FinishDrag(DockItem? item, bool removeIfFar)
    {
        _dragging = false;
        if (DockArea.IsMouseCaptured) DockArea.ReleaseMouseCapture();
        if (item == null) return;
        bool remove = removeIfFar && item.IsPinned && item.Opacity < 1;
        item.Opacity = 1;
        if (remove) Unpin(item);
        else CommitOrder(item);
    }

    private static DockItem? ItemFromSource(object? source) => (source as FrameworkElement)?.DataContext as DockItem;

    // =====================================================================
    //  Действия
    // =====================================================================

    private void Activate(DockItem item)
    {
        switch (item.Kind)
        {
            case DockItemKind.Start: Launcher.Launcher.ToggleStart(); return;
            case DockItemKind.Trash: OpenTrash(item); return;
            case DockItemKind.Separator: return;
        }

        var windows = item.Windows.Where(NativeMethods.IsWindowVisible).ToList();
        if (Finder.Finder.HandlesDockPath(item.Path))
        {
            // Несколько окон Проводника — тоже выбор с миниатюрами, а не переключение по очереди.
            if (Directory.Exists(item.Path) || !TryShowPicker(item, windows)) Finder.Finder.OpenDockPath(item.Path);
            return;
        }

        if (windows.Count == 0)
        {
            Launch(item);
            return;
        }

        // Несколько окон — показываем их миниатюры, пусть человек выберет нужное.
        if (TryShowPicker(item, windows)) return;

        var fg = NativeMethods.GetForegroundWindow();
        int idx = windows.IndexOf(fg);
        if (idx < 0) ShellActions.FocusWindow(windows[0]);
        else if (windows.Count > 1) ShellActions.FocusWindow(windows[(idx + 1) % windows.Count]);
        else ShellActions.Minimize(fg);
    }

    private bool TryShowPicker(DockItem item, List<IntPtr> windows)
    {
        if (windows.Count < 2 || !D.WindowPicker || Items.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement anchor) return false;
        if (WindowPicker.IsOpen) { WindowPicker.CloseCurrent(); return true; }
        _menuOpen = true;
        item.Pressed = true;
        WindowPicker.Open(windows, item.Icon, anchor, D.Position, () =>
        {
            _menuOpen = false;
            item.Pressed = false;
        });
        return true;
    }

    /// <summary>Корзина из Dock: в нашем Проводнике (если он заменяет системный), иначе — как раньше.</summary>
    private void OpenTrash(DockItem item)
    {
        if (SettingsStore.Current.Explorer.ReplaceInDock) Finder.Finder.OpenTrash();
        else Launch(item);
    }

    private void Launch(DockItem item, string? arguments = null)
    {
        if (item.Kind == DockItemKind.App && Finder.Finder.HandlesDockPath(item.Path))
        {
            Finder.Finder.Open(Directory.Exists(item.Path) ? item.Path : null);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo { FileName = item.Path, Arguments = arguments ?? item.Arguments ?? "", UseShellExecute = true });
            if (D.AnimateLaunch && item.Kind == DockItemKind.App && item.Windows.Count == 0)
                item.BounceStartedAt = DateTime.Now;
        }
        catch (Exception ex)
        {
            MessageBox.Show(L.F("Не удалось запустить «{0}»:\n{1}", item.Name, ex.Message), "WinStyler", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Pin(DockItem item)
    {
        if (D.Items.Any(i => string.Equals(i.Path, item.Path, StringComparison.OrdinalIgnoreCase))) return;
        D.Items.Add(new DockEntry { Name = item.Name, Path = item.Path, Arguments = item.Arguments });
        PinInPlace(item);
        SettingsStore.SaveSoon();
        SyncItems();
    }

    private void Unpin(DockItem item)
    {
        D.Items.RemoveAll(i => string.Equals(i.Path, item.Path, StringComparison.OrdinalIgnoreCase));
        SettingsStore.SaveSoon();
        SyncItems();
    }

    private void ChangeIcon(DockItem item)
    {
        var dialog = new OpenFileDialog
        {
            Title = L.F("Иконка для «{0}»", item.Name),
            Filter = L.T("Картинки|*.png;*.ico;*.jpg;*.jpeg;*.bmp|Все файлы|*.*"),
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            string dir = Path.Combine(SettingsStore.Dir, "icons");
            Directory.CreateDirectory(dir);
            string dest = Path.Combine(dir, $"{Guid.NewGuid():N}{Path.GetExtension(dialog.FileName)}");
            File.Copy(dialog.FileName, dest, true);
            D.CustomIcons[IconKey(item)] = dest;
            SettingsStore.SaveSoon();
            item.Icon = LoadIcon(item);
        }
        catch (Exception ex)
        {
            MessageBox.Show(L.F("Не удалось поставить иконку:\n{0}", ex.Message), "WinStyler");
        }
    }

    private void ResetIcon(DockItem item)
    {
        if (!D.CustomIcons.Remove(IconKey(item))) return;
        SettingsStore.SaveSoon();
        item.Icon = LoadIcon(item);
    }

    // =====================================================================
    //  Перетаскивание файлов
    // =====================================================================

    // Файл держат над иконкой запущенной программы — через полсекунды выводим её окно вперёд,
    // как панель задач Windows: дальше файл бросают прямо в окно (Telegram, браузер, редактор).
    private System.Windows.Threading.DispatcherTimer? _dragHoverTimer;
    private DockItem? _dragHoverItem;

    private void TrackDragHover(DockItem? item)
    {
        if (item?.Kind != DockItemKind.App) item = null;
        if (item == _dragHoverItem) return;
        _dragHoverItem = item;
        _dragHoverTimer ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(500), System.Windows.Threading.DispatcherPriority.Input,
            (_, _) => { _dragHoverTimer!.Stop(); if (_dragHoverItem != null) FocusForDrop(_dragHoverItem); }, Dispatcher);
        _dragHoverTimer.Stop();
        if (item != null) _dragHoverTimer.Start();
    }

    /// <summary>Вывести вперёд окно программы, на которую перетаскивают. false — окон нет.</summary>
    private static bool FocusForDrop(DockItem item)
    {
        var window = item.Windows.FirstOrDefault(NativeMethods.IsWindowVisible);
        if (window == IntPtr.Zero) return false;
        if (WindowPicker.IsOpen) WindowPicker.CloseCurrent();
        ShellActions.FocusWindow(window);
        return true;
    }

    private void DockArea_DragOver(object sender, DragEventArgs e)
    {
        _mouse = e.GetPosition(this);
        DockArea.Background = HoverZoneBrush;
        TrackDragHover(ItemFromSource(e.OriginalSource));
        e.Effects = !e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.None
            : ItemFromSource(e.OriginalSource)?.Kind == DockItemKind.Trash ? DragDropEffects.Move : DragDropEffects.Link;
        e.Handled = true;
    }

    private void DockArea_DragLeave(object sender, DragEventArgs e)
    {
        // DragLeave всплывает и при переходе между частями иконки — сбрасываем, только когда курсор ушёл с Dock.
        var p = e.GetPosition(DockArea);
        if (p.X >= 0 && p.Y >= 0 && p.X < DockArea.ActualWidth && p.Y < DockArea.ActualHeight) return;
        TrackDragHover(null);
        _mouse = null;
        DockArea.Background = null;
    }

    private void DockArea_Drop(object sender, DragEventArgs e)
    {
        TrackDragHover(null);
        _mouse = null;
        DockArea.Background = null;
        var target = ItemFromSource(e.OriginalSource);
        // Бросили на запущенную программу — просто открываем её окно (из браузера файла может и не быть).
        if (target?.Kind == DockItemKind.App && FocusForDrop(target)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;

        if (target?.Kind == DockItemKind.Trash)
        {
            ShellActions.MoveToRecycleBin(files);
            target.Icon = LoadIcon(target);
            return;
        }
        if (target?.Kind == DockItemKind.App && !files.All(AppIdentity.IsLaunchable))
        {
            Launch(target, string.Join(" ", files.Select(f => $"\"{f}\"")));
            return;
        }
        foreach (var file in files)
        {
            if (D.Items.Any(i => string.Equals(i.Path, file, StringComparison.OrdinalIgnoreCase))) continue;
            D.Items.Add(new DockEntry { Name = Path.GetFileNameWithoutExtension(file), Path = file });
        }
        SettingsStore.SaveSoon();
        SyncItems();
    }

    // =====================================================================
    //  Контекстные меню
    // =====================================================================

    /// <summary>Показать меню рядом с элементом Dock (сверху, если Dock внизу; сбоку — если слева/справа).</summary>
    private void ShowMenu(MacMenu menu, FrameworkElement anchor, DockItem? item = null)
    {
        if (menu.IsEmpty) return;
        _menuOpen = true;
        if (item != null) item.Pressed = true; // иконка остаётся затемнённой, пока открыто меню
        menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            if (item != null) item.Pressed = false;
        };
        switch (D.Position)
        {
            case DockPosition.Left: menu.ShowBeside(anchor, toRight: true, gap: 12); break;
            case DockPosition.Right: menu.ShowBeside(anchor, toRight: false, gap: 12); break;
            case DockPosition.Top: menu.ShowUnder(anchor, gap: 12); break;
            default: menu.ShowAbove(anchor, gap: 12); break;
        }
    }

    private void Plate_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var menu = new MacMenu()
            .Item(L.T("Настройки Dock…"), () => Shell.OpenSettings("dock"))
            .Item(D.AutoHide ? L.T("Выключить автоскрытие") : L.T("Включить автоскрытие"), () => { D.AutoHide = !D.AutoHide; SettingsStore.NotifyChanged(); })
            .Item(D.Magnification > 0.01 ? L.T("Выключить увеличение") : L.T("Включить увеличение"), () =>
            {
                D.Magnification = D.Magnification > 0.01 ? 0 : 0.5;
                SettingsStore.NotifyChanged();
            })
            .Separator()
            .Item(L.T("Выйти из WinStyler"), Shell.Exit);
        ShowMenu(menu, Plate);
    }

    private void Item_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var el = (FrameworkElement)sender;
        if (el.DataContext is not DockItem item || item.Kind == DockItemKind.Separator) return;

        var menu = new MacMenu();
        switch (item.Kind)
        {
            case DockItemKind.Start:
                menu.Item(L.T("Открыть «Пуск»"), Launcher.Launcher.ToggleStart)
                    .Item(L.T("Поиск"), Launcher.Launcher.ToggleSpotlight)
                    .Item(L.T("«Пуск» Windows"), ShellActions.OpenStartMenu)
                    .Item(L.T("Параметры Windows"), () => ShellActions.Open("ms-settings:"))
                    .Separator()
                    .Item(L.T("Убрать «Пуск» из Dock"), () => { D.ShowStartButton = false; SettingsStore.NotifyChanged(); });
                break;

            case DockItemKind.Trash:
                menu.Item(L.T("Открыть"), () => OpenTrash(item))
                    .Separator()
                    .Item(L.T("Очистить корзину…"), () =>
                    {
                        if (RecycleBin.IsEmpty() || !MacDialog.Confirm(null, L.T("Удалить всё из Корзины навсегда?"), L.T("Это действие нельзя отменить."), L.T("Очистить"), destructive: true)) return;
                        RecycleBin.Empty();
                        item.Icon = LoadIcon(item);
                        Finder.Finder.RefreshTrash();
                    })
                    .Separator()
                    .Item(L.T("Убрать Корзину из Dock"), () => { D.ShowTrash = false; SettingsStore.NotifyChanged(); });
                break;

            default:
                var windows = item.Windows.Where(NativeMethods.IsWindowVisible).ToList();
                var _lastForeground = NativeMethods.GetForegroundWindow();
                if (windows.Count > 0)
                {
                    menu.Header(windows.Count == 1 ? L.T("Окно") : L.F("Окна ({0})", windows.Count));
                    foreach (var w in windows.Take(10))
                    {
                        var title = NativeMethods.GetText(w);
                        if (string.IsNullOrWhiteSpace(title)) title = item.Name;
                        if (title.Length > 60) title = title[..57] + "…";
                        var hwnd = w;
                        menu.Item(title, () => ShellActions.FocusWindow(hwnd), check: hwnd == _lastForeground);
                    }
                    menu.Separator();
                }

                menu.Item(windows.Count > 0 ? L.T("Новое окно") : L.T("Открыть"), () => Launch(item));
                if (Finder.Finder.HandlesDockPath(item.Path))
                    menu.Item(L.T("Проводник Windows"), () => Finder.ExplorerRedirect.OpenSystem(Directory.Exists(item.Path) ? item.Path : "explorer.exe"));
                menu.Item(item.IsPinned ? L.T("Убрать из Dock") : L.T("Оставить в Dock"), () => { if (item.IsPinned) Unpin(item); else Pin(item); });

                string file = item.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                    ? AppIdentity.ResolveShortcut(item.Path) ?? item.Path
                    : item.Path;
                if (File.Exists(file))
                    menu.Item(L.T("Показать в Проводнике"), () => ShellActions.Open("explorer.exe", $"/select,\"{file}\""));

                menu.Separator();
                menu.Item(L.T("Сменить иконку…"), () => ChangeIcon(item));
                if (D.CustomIcons.ContainsKey(IconKey(item)))
                    menu.Item(L.T("Вернуть стандартную иконку"), () => ResetIcon(item));

                if (windows.Count > 0)
                {
                    menu.Separator();
                    menu.Item(L.T("Скрыть"), () => windows.ForEach(ShellActions.Minimize));
                    menu.Item(L.T("Завершить"), () => windows.ForEach(ShellActions.Close));
                    if (item.Pids.Count > 0)
                        menu.Item(L.T("Завершить принудительно"), () => ShellActions.Kill(item.Pids));
                }
                break;
        }
        ShowMenu(menu, el, item);
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
