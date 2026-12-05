using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Devices.Radios;
using WinStyler.Core.Controls;
using WinStyler.Core.Interop;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;
using WinStyler.Modules.MenuBar.Flyouts;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.MenuBar;

/// <summary>Строка меню, как в macOS: по умолчанию сверху, но её можно поставить к любому краю экрана.</summary>
public partial class MenuBarWindow : Window
{
    /// <summary>Высота строки сверху / снизу.</summary>
    public const double BarHeight = 28;

    /// <summary>Ширина строки слева / справа: в ней столбиком стоят часы, аккумулятор и т.п.</summary>
    public const double SideWidth = 46;

    private static MenuBarSettings M => SettingsStore.Current.MenuBar;

    /// <summary>У какого края экрана строка.</summary>
    private static DockPosition Edge => M.Position;

    /// <summary>Строка стоит слева или справа (кнопки — столбиком).</summary>
    public static bool IsVertical => Edge is DockPosition.Left or DockPosition.Right;

    /// <summary>Толщина строки поперёк края.</summary>
    public static double BarThickness => IsVertical ? SideWidth : BarHeight;

    private readonly AppBar _appBar = new();
    private readonly DispatcherTimer _clockTimer = new();
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly ForegroundWatcher _foreground = new();
    private IntPtr _hwnd;

    private Window? _flyout;
    private Button? _flyoutAnchor;
    private Button? _lastClosedAnchor;
    private DateTime _lastClosedAt;

    private Radio? _btRadio;
    private bool _btChecked;

    public MenuBarWindow()
    {
        InitializeComponent();

        _clockTimer.Tick += (_, _) => UpdateClock();
        _autoHideTimer.Tick += (_, _) => AutoHideTick();
        _statusTimer.Tick += (_, _) => UpdateStatus();
        _foreground.Changed += _ => { UpdateAppName(); UpdateKeyboardLayout(); };

        // Меню и панели открываются по НАЖАТИЮ (как в macOS), а не по отпусканию.
        // Так клик по соседнему значку сразу переключает панель, а не просто закрывает старую.
        Wire(LogoButton, Logo_Click, switchOnHover: true);
        Wire(AppNameButton, AppName_Click, switchOnHover: true);
        Wire(AppsButton, Apps_Click);
        Wire(LayoutButton, Layout_Click);
        Wire(BluetoothButton, Bluetooth_Click);
        Wire(NetworkButton, Network_Click);
        Wire(VolumeButton, Volume_Click);
        Wire(BatteryButton, Battery_Click);
        Wire(ClockButton, Clock_Click);

        SourceInitialized += OnSourceInitialized;
        WindowWatcher.FullscreenChanged += UpdateVisibility;
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(Position);
        Closed += (_, _) => Cleanup();
    }

    private DateTime _hoverOpenedAt;
    private readonly Dictionary<Button, RoutedEventHandler> _wired = new();

    private void Wire(Button button, RoutedEventHandler handler, bool switchOnHover = false)
    {
        _wired[button] = handler;
        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            // Меню только что открылось наведением (или переключением) — этот же клик его не закрывает.
            if (_flyoutAnchor == button && (DateTime.Now - _hoverOpenedAt).TotalMilliseconds < 700) return;
            handler(button, e);
        };
        // Когда меню слева уже открыто, наведение на соседнее переключает на него (как в macOS).
        if (switchOnHover)
            button.MouseEnter += (_, e) =>
            {
                if (_flyout is MacMenu && _flyoutAnchor != null && _flyoutAnchor != button)
                {
                    handler(button, e);
                    _hoverOpenedAt = DateTime.Now;
                }
            };
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.AddExStyle(_hwnd, NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        Glass.PrepareTransparent(this);
        Glass.SetRoundCorners(_hwnd, false);
        Glass.SetBorderColor(_hwnd, null);
        ApplyGlass();
        Position();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Клик по строке меню никогда не забирает фокус (и не закрывает открытые панели раньше времени).
        if (msg == 0x0021 /* WM_MOUSEACTIVATE */)
        {
            handled = true;
            return new IntPtr(3 /* MA_NOACTIVATE */);
        }
        if (_appBar.IsCallback(msg) && wParam.ToInt32() == AppBar.ABN_POSCHANGED)
        {
            _appBar.Reposition();
            Dispatcher.BeginInvoke(Position);   // могла сдвинуться панель задач Windows
        }
        // Windows сама сообщает об открытии/закрытии полноэкранного окна — реагируем сразу.
        if (_appBar.IsCallback(msg) && wParam.ToInt32() == AppBar.ABN_FULLSCREENAPP) Dispatcher.BeginInvoke(WindowWatcher.RefreshFullscreen);
        return IntPtr.Zero;
    }

    public void Cleanup()
    {
        try { _appBar.Remove(); } catch { /* ignore */ }
        _foreground.Dispose();
    }

    // =====================================================================
    //  Настройки
    // =====================================================================

    public void ApplySettings()
    {
        if (!M.Enabled)
        {
            CloseFlyout();
            _appBar.Remove();
            Hide();
            _clockTimer.Stop();
            _statusTimer.Stop();
            _widgetTimer.Stop();
            _widgetKey = "";
            return;
        }

        if (!IsVisible) Show();
        ApplyOrientation();
        ApplyGlass();
        Position();

        AppNameButton.Visibility = Vis(M.ShowAppName);
        ClockButton.Visibility = Vis(M.ShowClock);
        VolumeButton.Visibility = Vis(M.ShowVolume);
        NetworkButton.Visibility = Vis(M.ShowNetwork);
        LayoutButton.Visibility = Vis(M.ShowKeyboardLayout);
        AppsButton.Visibility = Vis(M.ShowAppsPanel);
        // Bluetooth и аккумулятор показываем, только если они реально есть.
        BluetoothButton.Visibility = Vis(M.ShowBluetooth && _btRadio != null);
        BatteryButton.Visibility = Vis(M.ShowBattery && BatteryService.Get() != null);

        BuildWidgets();
        UpdateClock();
        UpdateAppName();
        UpdateStatus();
        _statusTimer.Start();
        if (!_btChecked) _ = CheckBluetoothAsync();
        UpdateVisibility();
    }

    private static Visibility Vis(bool v) => v ? Visibility.Visible : Visibility.Collapsed;

    // ----- Раскладка: строка (сверху / снизу) или столбик (слева / справа) -----

    private bool? _builtVertical;

    /// <summary>
    /// Слева и справа кнопки встают столбиком: логотип и программа — сверху, значки и часы — снизу.
    /// Длинные надписи (название программы, музыка, цифры виджетов) поворачиваются вдоль строки,
    /// короткие (часы, аккумулятор, раскладка) стоят прямо, в несколько строк.
    /// </summary>
    private void ApplyOrientation()
    {
        bool v = IsVertical;
        if (_builtVertical == v) return;
        _builtVertical = v;
        var o = v ? Orientation.Vertical : Orientation.Horizontal;
        BarPanel.Margin = v ? new Thickness(0, 8, 0, 8) : new Thickness(8, 0, 8, 0);
        DockPanel.SetDock(StartGroup, v ? Dock.Top : Dock.Left);
        DockPanel.SetDock(EndGroup, v ? Dock.Bottom : Dock.Right);
        StartGroup.Orientation = EndGroup.Orientation = ActionsPanel.Orientation = WidgetsPanel.Orientation = o;

        AppNameBox.IsSideways = v;
        BatteryPanel.Orientation = o;
        BatteryText.Margin = v ? new Thickness(0, 0, 0, 3) : new Thickness(0, 0, 5, 0);
        ClockText.TextAlignment = v ? TextAlignment.Center : TextAlignment.Right;
        if (v) ClockText.FontSize = 12;
        else ClockText.ClearValue(TextBlock.FontSizeProperty);
        foreach (var b in new[] { LogoButton, AppNameButton, AppsButton, LayoutButton, BluetoothButton, NetworkButton, VolumeButton, BatteryButton, ClockButton })
            Orient(b);
        _widgetKey = "";   // виджеты пересоберутся под новую раскладку
        UpdateClock();
    }


    // Исходные (горизонтальные) отступы кнопок: из них считаются вертикальные.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Button, object> _hPadding = new();

    /// <summary>
    /// Стиль и отступы кнопки под текущую раскладку (отступы по бокам становятся отступами сверху и снизу).
    /// <paramref name="horizontal"/> — новые «горизонтальные» отступы, если кнопке их поменяли.
    /// </summary>
    private void Orient(Button b, Thickness? horizontal = null)
    {
        if (horizontal is Thickness given) _hPadding.AddOrUpdate(b, given);
        var h = (Thickness)_hPadding.GetValue(b, x => x.Padding);
        bool v = IsVertical;
        b.Style = (Style)FindResource(v ? "MenuBarItemV" : "MenuBarItem");
        b.Padding = v ? new Thickness(0, Math.Max(4, Math.Round(h.Left * 0.6)), 0, Math.Max(4, Math.Round(h.Right * 0.6))) : h;
    }

    private void ApplyGlass()
    {
        var look = SurfacePainter.Paint(M.Style, ThemeManager.BarTint, ThemeManager.BarAlpha);
        Bar.Background = look.Base;
        BarOverlay.Background = look.Overlay;
        if (look.BorderBrush != null)
        {
            Bar.BorderBrush = look.BorderBrush;
            Bar.BorderThickness = InnerSide(look.BorderWidth);
        }
        else
        {
            Bar.SetResourceReference(Border.BorderBrushProperty, "Glass.Separator");
            Bar.BorderThickness = InnerSide(1);
        }
        SurfacePainter.ApplyText(this, look.TextColor);
        SurfacePainter.ApplyFont(this, M.Style, 13.5);
        if (_hwnd != IntPtr.Zero)
        {
            if (M.Style.Mode == SurfaceMode.Transparent) Glass.SetClear(_hwnd, true);
            else Glass.SetBlur(_hwnd, look.Blur);
        }
    }

    /// <summary>Линия только со стороны экрана (у строки сверху — снизу и т.д.).</summary>
    private static Thickness InnerSide(double w) => Edge switch
    {
        DockPosition.Bottom => new Thickness(0, w, 0, 0),
        DockPosition.Left => new Thickness(0, 0, w, 0),
        DockPosition.Right => new Thickness(w, 0, 0, 0),
        _ => new Thickness(0, 0, 0, w),
    };

    private void Position()
    {
        Place(AutoHiding ? HiddenAmount() : 0);
        if (_hwnd != IntPtr.Zero && M.Enabled)
        {
            // Спрятанная строка меню место у края не занимает — окна разворачиваются до самого края.
            if (M.AutoHide) _appBar.Remove();
            else
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                uint edge = Edge switch
                {
                    DockPosition.Bottom => AppBar.ABE_BOTTOM,
                    DockPosition.Left => AppBar.ABE_LEFT,
                    DockPosition.Right => AppBar.ABE_RIGHT,
                    _ => AppBar.ABE_TOP,
                };
                _appBar.Set(_hwnd, edge, (int)Math.Ceiling(BarThickness * (IsVertical ? dpi.DpiScaleX : dpi.DpiScaleY)));
            }
        }
    }

    /// <summary>
    /// Прямоугольник (DIP), у края которого стоит строка: основной экран, а если строка не прячется —
    /// без видимой панели задач Windows (иначе строка снизу или сбоку залезла бы на неё).
    /// </summary>
    private Rect BaseRect()
    {
        var r = NativeMethods.PrimaryMonitorRect();
        if (!AutoHiding) r = WithoutTaskbar(r);
        var dpi = VisualTreeHelper.GetDpi(this);
        return new Rect(r.Left / dpi.DpiScaleX, r.Top / dpi.DpiScaleY, (r.Right - r.Left) / dpi.DpiScaleX, (r.Bottom - r.Top) / dpi.DpiScaleY);
    }

    private static NativeMethods.RECT WithoutTaskbar(NativeMethods.RECT r)
    {
        if (SettingsStore.Current.Windows.ReplaceTaskbar) return r;   // свою панель задач Windows мы прячем
        var tray = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero || !NativeMethods.IsWindowVisible(tray) || TaskbarService.IsAutoHide()
            || !NativeMethods.GetWindowRect(tray, out var t)) return r;
        if (t.Right <= r.Left || t.Left >= r.Right || t.Bottom <= r.Top || t.Top >= r.Bottom) return r;
        if (t.Right - t.Left >= t.Bottom - t.Top)
        {
            if (t.Top <= r.Top) r.Top = Math.Min(r.Bottom, t.Bottom);
            else r.Bottom = Math.Max(r.Top, t.Top);
        }
        else
        {
            if (t.Left <= r.Left) r.Left = Math.Min(r.Right, t.Right);
            else r.Right = Math.Max(r.Left, t.Left);
        }
        return r;
    }

    /// <summary>Поставить строку у её края; <paramref name="hidden"/> — на сколько DIP она уехала за край.</summary>
    private void Place(double hidden)
    {
        var b = BaseRect();
        double t = BarThickness;
        // Целые DIP: дробный сдвиг Windows всё равно округлит, а лишний SetWindowPos — лишняя перерисовка стекла.
        hidden = Math.Round(Math.Clamp(hidden, 0, t));
        double x = b.Left, y = b.Top, w = b.Width, h = b.Height;
        switch (Edge)
        {
            case DockPosition.Bottom: y = b.Bottom - t + hidden; h = t; break;
            case DockPosition.Left: x = b.Left - hidden; w = t; break;
            case DockPosition.Right: x = b.Right - t + hidden; w = t; break;
            default: y = b.Top - hidden; h = t; break;
        }
        if (Width != w) Width = w;
        if (Height != h) Height = h;
        if (Left != x) Left = x;
        if (Top != y) Top = y;
    }

    /// <summary>На сколько строка уехала за край при текущем <see cref="_shown"/>.</summary>
    private double HiddenAmount() => (1 - (1 - Math.Pow(1 - _shown, 3))) * BarThickness;

    private void UpdateVisibility()
    {
        if (!M.Enabled) return;
        bool revealInFs = SettingsStore.Current.Dock.RevealInFullscreen;
        if (WindowWatcher.FullscreenActive && !_wasFullscreen) _pinned = false;   // игра началась — строку не держим
        if (!AutoHiding) _pinned = _hoverSuppressed = false;
        if (WindowWatcher.FullscreenActive && !_wasFullscreen && !NeedBar())
        {
            // В полноэкранный режим строка меню уходит сразу, без анимации
            // (но не из-под курсора и не с открытым меню — иначе она «подпрыгивает»).
            _shown = 0;
            _keepUntil = 0;
            Place(BarThickness);
        }
        _wasFullscreen = WindowWatcher.FullscreenActive;
        var v = WindowWatcher.FullscreenActive && !revealInFs ? Visibility.Hidden : Visibility.Visible;
        if (Visibility != v) Visibility = v;
        if (AutoHiding) { _autoHideTimer.Start(); AutoHideTick(); }
        else { _shown = 1; Place(0); _autoHideTimer.Stop(); SetAnimating(false); }
    }

    // ----- Автоскрытие -----

    // Только проверка курсора (дёшево); Render — чтобы фоновые дела не задерживали её на сотни миллисекунд.
    private readonly DispatcherTimer _autoHideTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private double _shown = 1;            // 1 — строка видна, 0 — уехала за край
    private double _keepUntil;            // секунды по _clock: до этого момента строка держится
    private double _lastTick = -1;
    private bool _wasFullscreen;

    private static bool AutoHiding => M.AutoHide || (WindowWatcher.FullscreenActive && SettingsStore.Current.Dock.RevealInFullscreen);

    /// <summary>
    /// Строка нужна: открыто меню или панель, курсор у верхнего края экрана или над её видимой частью.
    /// Держится, пока видна хоть частично: если она начала уезжать, а курсор вернулся на неё, — выезжает обратно,
    /// а не уходит целиком (раньше удержание работало, только пока она выехала больше чем на 60%).
    /// </summary>
    private bool NeedBar()
    {
        if (_flyout != null || MacMenu.IsOpenFrom(this) || _pinned) return true;   // меню из других окон (настройки, Dock) строку не трогают
        if (M.RevealMode == "hotkey") return false;   // только по сочетанию клавиш
        // В игре курсор при обзоре мышью упирается в край — строка не выезжает (появится по Win или сочетанию).
        if (WindowWatcher.FullscreenActive && !SettingsStore.Current.Dock.EdgeRevealInFullscreen) return false;
        bool over = CursorOverBar();
        // Спрятали сочетанием, а курсор ещё на строке — не выезжаем снова, пока он не уйдёт.
        if (_hoverSuppressed)
        {
            if (!over) _hoverSuppressed = false;
            return false;
        }
        return over;
    }

    private bool CursorOverBar()
    {
        if (!NativeMethods.GetCursorPos(out var cp)) return false;
        var m = NativeMethods.PrimaryMonitorRect();
        if (cp.X < m.Left || cp.X >= m.Right || cp.Y < m.Top || cp.Y >= m.Bottom) return false;
        bool atEdge = Edge switch
        {
            DockPosition.Bottom => cp.Y >= m.Bottom - 2,
            DockPosition.Left => cp.X <= m.Left + 1,
            DockPosition.Right => cp.X >= m.Right - 2,
            _ => cp.Y <= m.Top + 1,
        };
        if (atEdge) return true;
        // Курсор над видимой частью строки (с небольшим запасом) — держим её.
        if (_shown <= 0 || _hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(_hwnd, out var r)) return false;
        int pad = (int)Math.Round(6 * VisualTreeHelper.GetDpi(this).DpiScaleX);
        return cp.X >= Math.Max(m.Left, r.Left - pad) && cp.X < Math.Min(m.Right, r.Right + pad)
            && cp.Y >= Math.Max(m.Top, r.Top - pad) && cp.Y < Math.Min(m.Bottom, r.Bottom + pad);
    }

    /// <summary>Поднять строку над всеми «поверх всех» окнами (вызывается перед показом «Пуска»).</summary>
    public void BringOnTop()
    {
        if (_hwnd != IntPtr.Zero)
            NativeMethods.SetWindowPos(_hwnd, new IntPtr(-1), 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>Строку показали сочетанием клавиш — она держится, пока его не нажмут снова.</summary>
    private bool _pinned;
    private bool _hoverSuppressed;

    /// <summary>Сочетание клавиш: спрятанная строка выезжает и остаётся, повторное нажатие — уезжает.</summary>
    public void ToggleByHotkey()
    {
        if (!M.Enabled || !AutoHiding) return;
        if (_pinned || _shown > 0.5)
        {
            _pinned = false;
            _keepUntil = 0;
            _hoverSuppressed = CursorOverBar();
            CloseFlyout();
        }
        else _pinned = true;
        _autoHideTimer.Start();
        AutoHideTick();
    }

    /// <summary>
    /// Автоскрытие. Курсор проверяется лёгким таймером, а сама анимация идёт по кадрам отрисовки
    /// (<see cref="CompositionTarget.Rendering"/>), как у Dock: таймер низкого приоритета приходил
    /// раз в 100–300 мс, и строка выезжала рывками.
    /// </summary>
    private void AutoHideTick()
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = _lastTick < 0 ? 0.016 : Math.Clamp(now - _lastTick, 0, 0.025);
        _lastTick = now;
        if (!M.Enabled || !AutoHiding)
        {
            _autoHideTimer.Stop();
            SetAnimating(false);
            if (_shown != 1) { _shown = 1; Place(0); }
            return;
        }
        if (NeedBar()) _keepUntil = now + 0.45;
        bool show = now < _keepUntil;
        double was = _shown;
        _shown = show ? Math.Min(1, _shown + dt * 5.5) : Math.Max(0, _shown - dt * 4.5);
        Place(HiddenAmount());
        if (was == 0 && _shown > 0 && _hwnd != IntPtr.Zero)
            NativeMethods.SetWindowPos(_hwnd, new IntPtr(-1), 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        // Кадры отрисовки нужны только пока строка едет; стоит — хватает таймера.
        SetAnimating(show ? _shown < 1 : _shown > 0);
    }

    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private bool _animating;

    private void SetAnimating(bool on)
    {
        if (on == _animating) return;
        _animating = on;
        if (on) CompositionTarget.Rendering += OnRenderFrame;
        else CompositionTarget.Rendering -= OnRenderFrame;
    }

    private void OnRenderFrame(object? sender, EventArgs e) => AutoHideTick();

    private async Task CheckBluetoothAsync()
    {
        _btChecked = true;
        _btRadio = await NetworkService.GetRadioAsync(RadioKind.Bluetooth);
        if (_btRadio != null) _btRadio.StateChanged += (_, _) => Dispatcher.BeginInvoke(UpdateStatus);
        BluetoothButton.Visibility = Vis(M.ShowBluetooth && _btRadio != null);
        UpdateStatus();
    }

    // =====================================================================
    //  Обновление значков
    // =====================================================================

    private void UpdateClock()
    {
        var now = DateTime.Now;
        var culture = CultureInfo.CurrentCulture;
        var parts = new List<string>();
        if (M.ClockShowWeekday) parts.Add(culture.TextInfo.ToTitleCase(now.ToString("ddd", culture)));
        if (M.ClockShowDate) parts.Add(now.ToString("d MMM", culture));
        if (IsVertical)
        {
            // В узкой строке — столбиком: день, дата, часы:минуты, секунды / AM-PM отдельной строкой.
            parts.Add(Shell.FormatTime(now));
            if (M.ClockShowSeconds) parts.Add(now.ToString(":ss", CultureInfo.InvariantCulture));
            ClockText.Text = string.Join("\n", parts).Replace(" AM", "\nAM").Replace(" PM", "\nPM");
        }
        else
        {
            parts.Add(Shell.FormatTime(now, M.ClockShowSeconds));
            ClockText.Text = string.Join("  ", parts);
        }

        // Следующий тик — ровно в начале следующей секунды.
        _clockTimer.Interval = TimeSpan.FromMilliseconds(1000 - now.Millisecond + 5);
        _clockTimer.Start();

        UpdateKeyboardLayout();
    }

    private void UpdateAppName()
    {
        if (!M.ShowAppName) return;
        var h = _foreground.Current;
        AppNameText.Text = h == IntPtr.Zero ? L.T("Рабочий стол") : WindowWatcher.Tracker.NameForWindow(h);
    }

    public void UpdateStatus()
    {
        if (M.ShowVolume)
        {
            var a = AudioService.Get();
            VolumeGlyph.Text = a == null || a.Muted || a.Volume < 0.01 ? ""
                : a.Volume < 0.34 ? "" : a.Volume < 0.67 ? "" : "";
        }

        if (M.ShowNetwork)
        {
            var n = NetworkService.GetStatus();
            NetworkGlyph.Text = n.Kind switch
            {
                NetKind.Wifi => n.Bars <= 1 ? "" : n.Bars == 2 ? "" : n.Bars == 3 ? "" : "",
                NetKind.Ethernet => "",
                NetKind.Other => "",
                _ => "",
            };
            NetworkGlyph.Opacity = n.Kind == NetKind.None ? 0.35 : n.Internet ? 1 : 0.6;
        }

        if (M.ShowBluetooth && _btRadio != null)
            BluetoothGlyph.Opacity = _btRadio.State == RadioState.On ? 1 : 0.4;

        if (M.ShowBattery && BatteryService.Get() is BatteryState b)
        {
            BatteryText.Text = $"{b.Percent}%";
            BatteryFill.Width = Math.Max(1.5, 19 * b.Percent / 100.0);
            BatteryBolt.Visibility = b.Charging ? Visibility.Visible : Visibility.Collapsed;
            BatteryFill.Opacity = b.Charging ? 0.35 : 1;
        }

        UpdateKeyboardLayout();
    }


    // =====================================================================
    //  Всплывающие окна и меню
    // =====================================================================

    /// <summary>
    /// Открыть/закрыть панель или меню у кнопки. Повторный клик по той же кнопке закрывает,
    /// клик по соседней — переключает (как в macOS).
    /// </summary>
    /// <summary>
    /// Панель закрылась из-за нажатия мыши. Если нажали по другому значку строки меню —
    /// открываем его панель сразу (само нажатие Windows "съедает" при смене активного окна).
    /// </summary>
    private void OpenUnderCursor(Button closedAnchor)
    {
        if (_flyout != null || !NativeMethods.GetCursorPos(out var cp)) return;
        Point p;
        try { p = PointFromScreen(new Point(cp.X, cp.Y)); }
        catch { return; }
        if (p.X < 0 || p.Y < 0 || p.X > ActualWidth || p.Y > ActualHeight) return;

        for (var d = InputHitTest(p) as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is not Button b || !_wired.TryGetValue(b, out var handler)) continue;
            if (b == closedAnchor) return; // клик по тому же значку — просто закрыть
            handler(b, new RoutedEventArgs());
            _hoverOpenedAt = DateTime.Now;
            return;
        }
    }

    private void TogglePopup(Button anchor, Func<Window> create, Action<Window> show)
    {
        if (_flyout != null)
        {
            bool same = _flyoutAnchor == anchor;
            CloseFlyout();
            if (same) return;
        }
        // Клик по той же кнопке только что закрыл окно (через потерю фокуса) — не открываем снова.
        else if (_lastClosedAnchor == anchor && (DateTime.Now - _lastClosedAt).TotalMilliseconds < 300)
        {
            return;
        }

        var popup = create();
        _flyout = popup;
        _flyoutAnchor = anchor;
        anchor.Tag = "open";
        popup.Closed += (_, _) =>
        {
            bool pressed = (NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0;
            if (pressed && _flyout == popup)
                Dispatcher.BeginInvoke(() => OpenUnderCursor(anchor), DispatcherPriority.Input);
            anchor.Tag = null;
            _lastClosedAnchor = anchor;
            _lastClosedAt = DateTime.Now;
            if (_flyout == popup)
            {
                _flyout = null;
                _flyoutAnchor = null;
            }
            UpdateStatus();
        };
        show(popup);
    }

    private void ToggleFlyout(Button anchor, Func<FlyoutWindow> create) =>
        TogglePopup(anchor, create, w => ShowFlyout((FlyoutWindow)w, anchor));

    /// <summary>
    /// Панель — со стороны экрана, вплотную к строке. Сверху / снизу — правым краем к кнопке (как в macOS),
    /// слева / справа — на уровне кнопки: у кнопок в нижней половине панель растёт вверх.
    /// </summary>
    private void ShowFlyout(FlyoutWindow f, Button anchor)
    {
        var r = MacMenu.ScreenRect(anchor);
        var b = BaseRect();
        double t = BarThickness, gap = 5;
        bool lowHalf = r.Top + r.Height / 2 > b.Top + b.Height / 2;
        switch (Edge)
        {
            case DockPosition.Bottom:
                f.ShowFrom(right: Math.Max(r.Right + 4, b.Left + 330), bottom: b.Bottom - t - gap, slide: new Vector(0, 6));
                break;
            case DockPosition.Left:
                if (lowHalf) f.ShowFrom(left: b.Left + t + gap, bottom: r.Bottom + 4, slide: new Vector(-6, 0));
                else f.ShowFrom(left: b.Left + t + gap, top: r.Top - 4, slide: new Vector(-6, 0));
                break;
            case DockPosition.Right:
                if (lowHalf) f.ShowFrom(right: b.Right - t - gap, bottom: r.Bottom + 4, slide: new Vector(6, 0));
                else f.ShowFrom(right: b.Right - t - gap, top: r.Top - 4, slide: new Vector(6, 0));
                break;
            default:
                f.ShowFrom(right: Math.Max(r.Right + 4, b.Left + 330), top: b.Top + t + gap);
                break;
        }
    }

    private void ToggleMenu(Button anchor, Func<MacMenu> create) =>
        TogglePopup(anchor, create, w => ((MacMenu)w).ShowFromBar(anchor, Edge, 3));

    private void CloseFlyout()
    {
        var f = _flyout;
        _flyout = null;
        _flyoutAnchor = null;
        if (f is MacMenu m) m.CloseMenu();
        else if (f is FlyoutWindow fw) fw.SafeClose();
        else f?.Close();
    }

    private void Volume_Click(object sender, RoutedEventArgs e) => ToggleFlyout(VolumeButton, () => new VolumeFlyout(UpdateStatus));
    private void Network_Click(object sender, RoutedEventArgs e) => ToggleFlyout(NetworkButton, () => new NetworkFlyout());
    private void Bluetooth_Click(object sender, RoutedEventArgs e) => ToggleFlyout(BluetoothButton, () => new BluetoothFlyout(_btRadio));
    private void Clock_Click(object sender, RoutedEventArgs e) => ToggleFlyout(ClockButton, () => new CalendarFlyout());
    private void Apps_Click(object sender, RoutedEventArgs e) => ToggleFlyout(AppsButton, () => new AppsFlyout());
    private void Battery_Click(object sender, RoutedEventArgs e) => ShellActions.Open("ms-settings:batterysaver");

    private DateTime _layoutPinnedUntil;

    /// <summary>Окно, раскладку которого показываем и переключаем: последнее активное "чужое" окно.</summary>
    private IntPtr LayoutTarget()
    {
        var h = _foreground.Current;
        return h != IntPtr.Zero ? h : NativeMethods.GetForegroundWindow();
    }

    private void UpdateKeyboardLayout()
    {
        if (!M.ShowKeyboardLayout || DateTime.Now < _layoutPinnedUntil) return;
        var name = KeyboardLayout.Current(LayoutTarget());
        if (LayoutText.Text != name) LayoutText.Text = name;
    }

    private void Layout_Click(object sender, RoutedEventArgs e)
    {
        // Сразу показываем новую раскладку и не даём таймеру "откатить" надпись,
        // пока программа применяет переключение.
        LayoutText.Text = KeyboardLayout.Next(LayoutTarget());
        _layoutPinnedUntil = DateTime.Now.AddMilliseconds(900);
        _ = Task.Delay(950).ContinueWith(_ => Dispatcher.BeginInvoke(UpdateKeyboardLayout));
    }

    // =====================================================================
    //  Меню слева
    // =====================================================================

    private void Logo_Click(object sender, RoutedEventArgs e) => ToggleMenu(LogoButton, () => new MacMenu()
        .Item(L.T("Об этом компьютере"), () => ShellActions.Open("ms-settings:about"))
        .Separator()
        .Item(L.T("Параметры Windows…"), () => ShellActions.Open("ms-settings:"), "Win+I")
        .Item(L.T("Настройки WinStyler…"), () => Shell.OpenSettings())
        .Item(L.T("Диспетчер задач"), () => ShellActions.Open("taskmgr.exe"), "Ctrl+Shift+Esc")
        .Item(L.T("Очистка диска…"), () => Cleaner.CleanerWindow.ShowSingle())
        .Separator()
        .Item(M.AutoHide ? L.T("Всегда показывать строку меню") : L.T("Автоматически скрывать строку меню"), () =>
        {
            M.AutoHide = !M.AutoHide;
            SettingsStore.NotifyChanged();
        })
        .Separator()
        .Item(L.T("Режим сна"), PowerActions.Sleep)
        .Item(L.T("Перезагрузить…"), () => Confirm(L.T("Перезагрузить компьютер?"), PowerActions.Restart))
        .Item(L.T("Выключить…"), () => Confirm(L.T("Выключить компьютер?"), PowerActions.ShutDown))
        .Separator()
        .Item(L.T("Заблокировать экран"), PowerActions.Lock, "Win+L")
        .Item(L.T("Выйти из системы…"), () => Confirm(L.T("Выйти из учётной записи? Несохранённые данные будут потеряны."), PowerActions.SignOut)));

    private static void Confirm(string text, Action action)
    {
        if (MessageBox.Show(text, "WinStyler", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            action();
    }

    private void AppName_Click(object sender, RoutedEventArgs e) => ToggleMenu(AppNameButton, () =>
    {
        var hwnd = _foreground.Current;
        var group = WindowWatcher.Groups.FirstOrDefault(g => g.Windows.Contains(hwnd));
        string name = AppNameText.Text;

        var m = new MacMenu();
        if (group == null)
        {
            m.Item(L.T("Открыть Проводник"), () => ShellActions.Open("explorer.exe"))
             .Item(L.T("Настройки WinStyler…"), () => Shell.OpenSettings());
        }
        else
        {
            m.Item(L.F("Новое окно «{0}»", name), () => ShellActions.Open(group.LaunchPath))
             .Separator()
             .Item(L.T("Свернуть окно"), () => ShellActions.Minimize(hwnd))
             .Item(L.F("Скрыть «{0}»", name), () => group.Windows.ForEach(ShellActions.Minimize))
             .Item(L.T("Закрыть окно"), () => ShellActions.Close(hwnd), "Alt+F4")
             .Separator()
             .Item(L.F("Завершить «{0}»", name), () => group.Windows.ForEach(ShellActions.Close))
             .Item(L.T("Завершить принудительно"), () => ShellActions.Kill(group.Pids));
        }
        return m;
    });
}