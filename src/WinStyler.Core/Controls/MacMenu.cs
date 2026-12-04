using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WinStyler.Core.Interop;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;
using DockPosition = WinStyler.Core.Settings.DockPosition;

namespace WinStyler.Core.Controls;

/// <summary>
/// Меню в стиле macOS: стеклянное окно с размытием, системной тенью и скруглёнными углами.
/// В отличие от стандартного ContextMenu, надёжно закрывается при клике в любом месте экрана.
/// <code>
/// new MacMenu()
///     .Item("Открыть", Open)
///     .Separator()
///     .Item("Выйти", Exit, "Alt+F4")
///     .ShowBelow(button);
/// </code>
/// </summary>
public sealed class MacMenu : Window
{
    /// <summary>Сколько меню открыто прямо сейчас.</summary>
    public static int OpenCount { get; private set; }

    // Открытые меню и окна, из которых их открыли.
    private static readonly Dictionary<MacMenu, Window?> Open = new();

    /// <summary>Открыто ли сейчас меню, вызванное из этого окна (строка меню выезжает только ради своих меню).</summary>
    public static bool IsOpenFrom(Window w) => Open.ContainsValue(w);

    private sealed class Row
    {
        public required Border Box;
        public required TextBlock[] Texts;
        public Action? Action;
        public bool Enabled;
    }

    private readonly StackPanel _panel = new();
    private readonly Border _chrome;
    private readonly List<Row> _rows = new();
    private int _highlight = -1;
    private OutsideClickWatcher? _watcher;
    private bool _closed;

    public MacMenu()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 13;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        _chrome = new Border { Padding = new Thickness(5), MinWidth = 220, Child = _panel };
        _chrome.SetResourceReference(Border.BackgroundProperty, "Glass.MenuTint");
        Content = _chrome;

        // Закрываемся не прямо во время смены активного окна, а сразу после неё:
        // уничтожение окна посреди переключения заставляет Windows вывести наверх
        // постороннюю программу (клик по пустому месту Проводника «прятал» Проводник).
        Deactivated += (_, _) => Dispatcher.BeginInvoke(CloseMenu, DispatcherPriority.Input);
        Closed += (_, _) => Account();
        PreviewKeyDown += OnKey;
    }

    // =====================================================================
    //  Наполнение
    // =====================================================================

    public MacMenu Item(string text, Action? action, string? gesture = null, bool check = false, bool enabled = true)
    {
        var row = new Row
        {
            Action = action,
            Enabled = enabled && action != null,
            Box = new RowBox { Text = text },
            Texts = Array.Empty<TextBlock>(),
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var mark = new TextBlock { Text = check ? "✓" : "", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
        var title = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 380 };
        var keys = new TextBlock { Text = gesture ?? "", Margin = new Thickness(28, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.55 };
        Grid.SetColumn(title, 1);
        Grid.SetColumn(keys, 2);
        grid.Children.Add(mark);
        grid.Children.Add(title);
        grid.Children.Add(keys);

        row.Texts = new[] { mark, title, keys };
        foreach (var t in row.Texts) t.SetResourceReference(TextBlock.ForegroundProperty, "Glass.Text");

        row.Box.CornerRadius = new CornerRadius(5);
        row.Box.Padding = new Thickness(6, 3.5, 12, 3.5);
        row.Box.Background = Brushes.Transparent;
        row.Box.Child = grid;
        if (!row.Enabled) row.Box.Opacity = 0.38;

        int index = _rows.Count;
        row.Box.MouseEnter += (_, _) => Highlight(row.Enabled ? index : -1);
        row.Box.MouseLeave += (_, _) => { if (_highlight == index) Highlight(-1); };
        row.Box.MouseLeftButtonUp += (_, _) => Invoke(index);
        row.Box.MouseRightButtonUp += (_, _) => Invoke(index);
        ((RowBox)row.Box).Press = () => { if (row.Enabled) Invoke(index); };

        _rows.Add(row);
        _panel.Children.Add(row.Box);
        return this;
    }

    public MacMenu Separator()
    {
        if (_panel.Children.Count == 0 || _panel.Children[^1] is Border { Tag: "sep" }) return this;
        var b = new Border { Height = 1, Margin = new Thickness(10, 5, 10, 5), Tag = "sep" };
        b.SetResourceReference(Border.BackgroundProperty, "Glass.Separator");
        _panel.Children.Add(b);
        return this;
    }

    public MacMenu Header(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 3, 10, 3) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Glass.SubText");
        _panel.Children.Add(t);
        return this;
    }

    /// <summary>Свой элемент (например, ряд цветных тегов, как в Finder).</summary>
    public MacMenu Custom(FrameworkElement element)
    {
        _panel.Children.Add(element);
        return this;
    }

    public bool IsEmpty => _rows.Count == 0;

    // =====================================================================
    //  Показ
    // =====================================================================

    /// <summary>Под элементом (строка меню, кнопки в настройках).</summary>
    public void ShowBelow(FrameworkElement anchor, double gap = 4, bool alignRight = false)
    {
        var r = ScreenRect(anchor);
        var size = Measure();
        ShowAt(anchor, alignRight ? r.Right - size.Width : r.Left - 4, r.Bottom + gap);
    }

    /// <summary>
    /// Из кнопки строки меню, у какого бы края экрана строка ни стояла: меню открывается внутрь экрана
    /// и выровнено по началу кнопки (сверху / снизу — по левому краю, слева / справа — по верхнему).
    /// </summary>
    public void ShowFromBar(FrameworkElement anchor, DockPosition edge, double gap = 3)
    {
        var r = ScreenRect(anchor);
        var size = Measure();
        switch (edge)
        {
            case DockPosition.Bottom: ShowAt(anchor, r.Left - 4, r.Top - gap - size.Height); break;
            case DockPosition.Left: ShowAt(anchor, r.Right + gap, r.Top - 4); break;
            case DockPosition.Right: ShowAt(anchor, r.Left - gap - size.Width, r.Top - 4); break;
            default: ShowAt(anchor, r.Left - 4, r.Bottom + gap); break;
        }
    }

    /// <summary>Над элементом, по центру (иконка в Dock снизу).</summary>
    public void ShowAbove(FrameworkElement anchor, double gap = 10)
    {
        var r = ScreenRect(anchor);
        var size = Measure();
        ShowAt(anchor, r.Left + r.Width / 2 - size.Width / 2, r.Top - gap - size.Height);
    }

    /// <summary>Под элементом, по центру (иконка в Dock сверху).</summary>
    public void ShowUnder(FrameworkElement anchor, double gap = 10)
    {
        var r = ScreenRect(anchor);
        var size = Measure();
        ShowAt(anchor, r.Left + r.Width / 2 - size.Width / 2, r.Bottom + gap);
    }

    /// <summary>Сбоку от элемента (Dock слева/справа).</summary>
    public void ShowBeside(FrameworkElement anchor, bool toRight, double gap = 10)
    {
        var r = ScreenRect(anchor);
        var size = Measure();
        double x = toRight ? r.Right + gap : r.Left - gap - size.Width;
        ShowAt(anchor, x, r.Top + r.Height / 2 - size.Height / 2);
    }

    /// <summary>У курсора мыши (контекстное меню в окнах).</summary>
    public void ShowAtCursor(FrameworkElement anchor)
    {
        NativeMethods.GetCursorPos(out var p);
        var dpi = VisualTreeHelper.GetDpi(anchor);
        ShowAt(anchor, p.X / dpi.DpiScaleX + 2, p.Y / dpi.DpiScaleY + 2);
    }

    private Size Measure()
    {
        _chrome.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return _chrome.DesiredSize;
    }

    /// <summary>Прямоугольник элемента на экране в DIP.</summary>
    public static Rect ScreenRect(FrameworkElement el)
    {
        var dpi = VisualTreeHelper.GetDpi(el);
        var tl = el.PointToScreen(new Point(0, 0));
        var br = el.PointToScreen(new Point(el.ActualWidth, el.ActualHeight));
        return new Rect(new Point(tl.X / dpi.DpiScaleX, tl.Y / dpi.DpiScaleY), new Point(br.X / dpi.DpiScaleX, br.Y / dpi.DpiScaleY));
    }

    private void ShowAt(FrameworkElement anchor, double x, double y)
    {
        // Пусто — нет ни пунктов, ни своих элементов (например, только палитра цветов — это не пусто).
        if (_rows.Count == 0 && !_panel.Children.OfType<FrameworkElement>().Any(c => c is not Border { Tag: "sep" } && c is not TextBlock)) return;
        while (_panel.Children.Count > 0 && _panel.Children[^1] is Border { Tag: "sep" })
            _panel.Children.RemoveAt(_panel.Children.Count - 1);
        var size = Measure();
        double sw = SystemParameters.PrimaryScreenWidth, sh = SystemParameters.PrimaryScreenHeight;
        Left = Math.Max(4, Math.Min(sw - size.Width - 4, x));
        Top = Math.Max(4, Math.Min(sh - size.Height - 4, y));

        // Если меню открыли из обычного активного окна (настройки) — привязываем к нему,
        // чтобы после закрытия фокус вернулся туда.
        var host = GetWindow(anchor);
        if (host is { IsActive: true } && host != this) Owner = host;

        OpenCount++;
        Open[this] = host;
        Show();
        Activate();
        KeepOwnerLookActive();
        _watcher = new OutsideClickWatcher(this, CloseMenu);

        _panel.Opacity = 0;
        _panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110)));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.AddExStyle(hwnd, NativeMethods.WS_EX_TOOLWINDOW);
        Glass.PrepareTransparent(this);
        Glass.SetBlur(hwnd, SettingsStore.Current.Appearance.Glass);
        Glass.SetRoundCorners(hwnd, true);
        Glass.SetDarkFrame(hwnd, ThemeManager.IsDark);
        Glass.SetBorderColor(hwnd, ThemeManager.IsDark ? Color.FromRgb(0x55, 0x55, 0x5A) : Color.FromRgb(0xC8, 0xC8, 0xCE));
    }

    // =====================================================================
    //  Поведение
    // =====================================================================

    private void Highlight(int index)
    {
        if (_highlight == index) return;
        if (_highlight >= 0) Paint(_rows[_highlight], false);
        _highlight = index;
        if (index >= 0) Paint(_rows[index], true);
    }

    private static void Paint(Row row, bool on)
    {
        if (on)
        {
            row.Box.SetResourceReference(Border.BackgroundProperty, "Theme.Accent");
            foreach (var t in row.Texts) t.SetResourceReference(TextBlock.ForegroundProperty, "Theme.AccentText");
        }
        else
        {
            row.Box.Background = Brushes.Transparent;
            foreach (var t in row.Texts) t.SetResourceReference(TextBlock.ForegroundProperty, "Glass.Text");
        }
    }

    private void Invoke(int index)
    {
        if (index < 0 || index >= _rows.Count || !_rows[index].Enabled || _closed) return;
        var action = _rows[index].Action;
        CloseMenu();
        // Действие — после закрытия: фокус уже вернулся туда, где был.
        if (action != null) Dispatcher.BeginInvoke(action, DispatcherPriority.Background);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                CloseMenu();
                break;
            case Key.Down:
            case Key.Up:
                int step = e.Key == Key.Down ? 1 : -1;
                for (int i = 1; i <= _rows.Count; i++)
                {
                    int idx = ((_highlight < 0 ? (step > 0 ? -1 : 0) : _highlight) + step * i + _rows.Count * 4) % _rows.Count;
                    if (!_rows[idx].Enabled) continue;
                    Highlight(idx);
                    break;
                }
                break;
            case Key.Enter:
            case Key.Space:
                Invoke(_highlight);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    public void CloseMenu()
    {
        if (_closed) return;
        var owner = Owner;
        bool wasActive = IsActive;
        Account();
        Close();
        // Меню из окна (Проводник, настройки): если закрыли пунктом / Esc или кликнули
        // по самому этому окну — оно должно остаться наверху, а не уступить место окну сзади.
        if (owner is { IsVisible: true } && (wasActive || IsUnderCursor(owner)))
            owner.Activate();
        else if (owner != null)
        {
            // Фокус ушёл в другую программу — окно-владелец больше не «активно» и на вид (см. KeepOwnerLookActive).
            var h = new WindowInteropHelper(owner).Handle;
            if (h != IntPtr.Zero && NativeMethods.GetForegroundWindow() != h)
                SendMessage(h, 0x0086 /* WM_NCACTIVATE */, IntPtr.Zero, IntPtr.Zero);
        }
    }

    /// <summary>Курсор сейчас над этим окном (а не над другим, которое его перекрывает).</summary>
    private static bool IsUnderCursor(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero || !NativeMethods.GetCursorPos(out var p)) return false;
        return GetAncestor(WindowFromPoint(p), 2 /* GA_ROOT */) == hwnd;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativeMethods.POINT p);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    private void Account()
    {
        if (_closed) return;
        _closed = true;
        _watcher?.Dispose();
        OpenCount = Math.Max(0, OpenCount - 1);
        Open.Remove(this);
    }

    /// <summary>
    /// Меню забирает фокус у своего окна, и Windows рисует то неактивным: стекло (акрил/Mica) боковой панели
    /// настроек становилось сплошным тёмным, пока меню открыто. Как у настоящих меню Windows —
    /// говорим окну-владельцу, что оно по-прежнему активно (только внешний вид, фокус остаётся у меню).
    /// </summary>
    private void KeepOwnerLookActive()
    {
        if (Owner == null) return;
        var h = new WindowInteropHelper(Owner).Handle;
        if (h != IntPtr.Zero) SendMessage(h, 0x0086 /* WM_NCACTIVATE */, new IntPtr(1), IntPtr.Zero);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    // ----- Доступность: пункт меню виден экранному диктору и UI Automation как настоящий пункт меню -----

    private sealed class RowBox : Border
    {
        public string Text = "";
        public Action? Press;
        protected override AutomationPeer OnCreateAutomationPeer() => new RowPeer(this);
    }

    private sealed class RowPeer : FrameworkElementAutomationPeer, IInvokeProvider
    {
        private readonly RowBox _box;
        public RowPeer(RowBox box) : base(box) => _box = box;
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.MenuItem;
        protected override string GetClassNameCore() => "MacMenuItem";
        protected override string GetNameCore() => _box.Text;
        protected override bool IsEnabledCore() => _box.Opacity > 0.5;
        public override object? GetPattern(PatternInterface p) => p == PatternInterface.Invoke ? this : base.GetPattern(p);
        public void Invoke() => _box.Dispatcher.BeginInvoke(() => _box.Press?.Invoke());
    }
}
