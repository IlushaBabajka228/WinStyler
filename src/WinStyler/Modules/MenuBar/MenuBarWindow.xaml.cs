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

/// <summary>Строка меню сверху экрана, как в macOS.</summary>
public partial class MenuBarWindow : Window
{
    public const double BarHeight = 28;

    private static MenuBarSettings M => SettingsStore.Current.MenuBar;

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
        if (_appBar.IsCallback(msg) && wParam.ToInt32() == AppBar.ABN_POSCHANGED) _appBar.Reposition();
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

    private void ApplyGlass()
    {
        var look = SurfacePainter.Paint(M.Style, ThemeManager.BarTint, ThemeManager.BarAlpha);
        Bar.Background = look.Base;
        BarOverlay.Background = look.Overlay;
        if (look.BorderBrush != null)
        {
            Bar.BorderBrush = look.BorderBrush;
            Bar.BorderThickness = new Thickness(0, 0, 0, look.BorderWidth);
        }
        else
        {
            Bar.SetResourceReference(Border.BorderBrushProperty, "Glass.Separator");
            Bar.BorderThickness = new Thickness(0, 0, 0, 1);
        }
        SurfacePainter.ApplyText(this, look.TextColor);
        SurfacePainter.ApplyFont(this, M.Style, 13.5);
        if (_hwnd != IntPtr.Zero)
        {
            if (M.Style.Mode == SurfaceMode.Transparent) Glass.SetClear(_hwnd, true);
            else Glass.SetBlur(_hwnd, look.Blur);
        }
    }

    private void Position()
    {
        Left = 0;
        Top = AutoHiding ? -(1 - _shown) * BarHeight : 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = BarHeight;
        if (_hwnd != IntPtr.Zero && M.Enabled)
        {
            // Спрятанная строка меню место сверху не занимает — окна разворачиваются до самого края.
            if (M.AutoHide) _appBar.Remove();
            else
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                _appBar.Set(_hwnd, AppBar.ABE_TOP, (int)Math.Ceiling(BarHeight * dpi.DpiScaleY));
            }
        }
    }

    private void UpdateVisibility()
    {
        if (!M.Enabled) return;
        bool revealInFs = SettingsStore.Current.Dock.RevealInFullscreen;
        if (WindowWatcher.FullscreenActive && !_wasFullscreen)
        {
            // В полноэкранный режим строка меню уходит сразу, без анимации.
            _shown = 0;
            _keepUntil = DateTime.MinValue;
            Top = -BarHeight;
        }
        _wasFullscreen = WindowWatcher.FullscreenActive;
        var v = WindowWatcher.FullscreenActive && !revealInFs ? Visibility.Hidden : Visibility.Visible;
        if (Visibility != v) Visibility = v;
        if (AutoHiding) { _autoHideTimer.Start(); AutoHideTick(); }
        else if (_shown < 1 || Top != 0) { _shown = 1; Top = 0; _autoHideTimer.Stop(); }
    }

    // ----- Автоскрытие -----

    private readonly DispatcherTimer _autoHideTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private double _shown = 1;            // 1 — строка видна, 0 — уехала за верхний край
    private DateTime _keepUntil;
    private DateTime _lastTick;
    private bool _wasFullscreen;

    private static bool AutoHiding => M.AutoHide || (WindowWatcher.FullscreenActive && SettingsStore.Current.Dock.RevealInFullscreen);

    private void AutoHideTick()
    {
        var now = DateTime.Now;
        double dt = _lastTick == default ? 0.016 : Math.Clamp((now - _lastTick).TotalSeconds, 0, 0.1);
        _lastTick = now;
        if (!M.Enabled || !AutoHiding)
        {
            _autoHideTimer.Stop();
            if (_shown != 1) { _shown = 1; Top = 0; }
            return;
        }
        bool need = _flyout != null || MacMenu.OpenCount > 0;
        if (!need && NativeMethods.GetCursorPos(out var cp))
        {
            var screen = NativeMethods.PrimaryMonitorRect();
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
            bool inX = cp.X >= screen.Left && cp.X < screen.Right;
            // Выезжает от самого края, а уже выехавшая держится, пока курсор над ней.
            need = inX && (cp.Y <= screen.Top + 1 || (_shown > 0.6 && cp.Y <= screen.Top + (BarHeight + 6) * scale));
        }
        if (need) _keepUntil = now.AddMilliseconds(450);
        double target = now < _keepUntil ? 1 : 0;
        double was = _shown;
        _shown = target > _shown ? Math.Min(1, _shown + dt * 7) : Math.Max(0, _shown - dt * 5);
        double eased = 1 - Math.Pow(1 - _shown, 3);
        double top = -(1 - eased) * BarHeight;
        if (Math.Abs(Top - top) > 0.01) Top = top;
        if (was == 0 && _shown > 0 && _hwnd != IntPtr.Zero)
            NativeMethods.SetWindowPos(_hwnd, new IntPtr(-1), 0, 0, 0, 0, NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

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
        parts.Add(Shell.FormatTime(now, M.ClockShowSeconds));
        ClockText.Text = string.Join("  ", parts);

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
        TogglePopup(anchor, create, w =>
        {
            var bottomRight = anchor.TranslatePoint(new Point(anchor.ActualWidth, anchor.ActualHeight), this);
            double right = Math.Max(bottomRight.X + 4, 330);
            ((FlyoutWindow)w).ShowAt(Math.Min(right, ActualWidth - 6), BarHeight + 5);
        });

    private void ToggleMenu(Button anchor, Func<MacMenu> create) =>
        TogglePopup(anchor, create, w => ((MacMenu)w).ShowBelow(anchor, 3));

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