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

    private FlyoutWindow? _flyout;
    private Button? _flyoutAnchor;
    private Button? _lastClosedAnchor;
    private DateTime _lastClosedAt;

    private Radio? _btRadio;
    private bool _btChecked;

    public MenuBarWindow()
    {
        InitializeComponent();

        _clockTimer.Tick += (_, _) => UpdateClock();
        _statusTimer.Tick += (_, _) => UpdateStatus();
        _foreground.Changed += _ => UpdateAppName();

        SourceInitialized += OnSourceInitialized;
        WindowWatcher.FullscreenChanged += UpdateVisibility;
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(Position);
        Closed += (_, _) => Cleanup();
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
        if (_appBar.IsCallback(msg) && wParam.ToInt32() == AppBar.ABN_POSCHANGED) _appBar.Reposition();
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
        if (_hwnd != IntPtr.Zero) Glass.SetBlur(_hwnd, SettingsStore.Current.Appearance.Glass);
    }

    private void Position()
    {
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = BarHeight;
        if (_hwnd != IntPtr.Zero && M.Enabled)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            _appBar.Set(_hwnd, AppBar.ABE_TOP, (int)Math.Ceiling(BarHeight * dpi.DpiScaleY));
        }
    }

    private void UpdateVisibility()
    {
        if (!M.Enabled) return;
        var v = WindowWatcher.FullscreenActive ? Visibility.Hidden : Visibility.Visible;
        if (Visibility != v) Visibility = v;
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
        parts.Add(now.ToString(M.ClockShowSeconds ? "HH:mm:ss" : "HH:mm", culture));
        ClockText.Text = string.Join("  ", parts);

        // Следующий тик — ровно в начале следующей секунды.
        _clockTimer.Interval = TimeSpan.FromMilliseconds(1000 - now.Millisecond + 5);
        _clockTimer.Start();

        if (M.ShowKeyboardLayout) LayoutText.Text = KeyboardLayout.Current();
    }

    private void UpdateAppName()
    {
        if (!M.ShowAppName) return;
        var h = _foreground.Current;
        AppNameText.Text = h == IntPtr.Zero ? "Рабочий стол" : WindowWatcher.Tracker.NameForWindow(h);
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

        if (M.ShowKeyboardLayout) LayoutText.Text = KeyboardLayout.Current();
    }

    // =====================================================================
    //  Всплывающие окна
    // =====================================================================

    private void ToggleFlyout(Button anchor, Func<FlyoutWindow> create)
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

        var flyout = create();
        _flyout = flyout;
        _flyoutAnchor = anchor;
        anchor.Tag = "open";
        flyout.Closed += (_, _) =>
        {
            anchor.Tag = null;
            _lastClosedAnchor = anchor;
            _lastClosedAt = DateTime.Now;
            if (_flyout == flyout)
            {
                _flyout = null;
                _flyoutAnchor = null;
            }
            UpdateStatus();
        };

        var bottomRight = anchor.TranslatePoint(new Point(anchor.ActualWidth, anchor.ActualHeight), this);
        double right = Math.Max(bottomRight.X + 4, 330);
        flyout.ShowAt(Math.Min(right, ActualWidth - 6), BarHeight + 5);
    }

    private void CloseFlyout()
    {
        var f = _flyout;
        _flyout = null;
        _flyoutAnchor = null;
        f?.Close();
    }

    private void Volume_Click(object sender, RoutedEventArgs e) => ToggleFlyout(VolumeButton, () => new VolumeFlyout(UpdateStatus));
    private void Network_Click(object sender, RoutedEventArgs e) => ToggleFlyout(NetworkButton, () => new NetworkFlyout());
    private void Bluetooth_Click(object sender, RoutedEventArgs e) => ToggleFlyout(BluetoothButton, () => new BluetoothFlyout(_btRadio));
    private void Clock_Click(object sender, RoutedEventArgs e) => ToggleFlyout(ClockButton, () => new CalendarFlyout());
    private void Apps_Click(object sender, RoutedEventArgs e) => ToggleFlyout(AppsButton, () => new AppsFlyout());
    private void Battery_Click(object sender, RoutedEventArgs e) => ShellActions.Open("ms-settings:batterysaver");

    private void Layout_Click(object sender, RoutedEventArgs e)
    {
        if (_foreground.Current != IntPtr.Zero) KeyboardLayout.Next(_foreground.Current);
        Dispatcher.BeginInvoke(UpdateStatus, DispatcherPriority.Background);
        _ = Task.Delay(150).ContinueWith(_ => Dispatcher.BeginInvoke(UpdateStatus));
    }

    // =====================================================================
    //  Меню слева
    // =====================================================================

    private static MenuItem Item(string header, Action action, string? gesture = null)
    {
        var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "" };
        mi.Click += (_, _) => action();
        return mi;
    }

    private void ShowMenu(Button anchor, ContextMenu menu)
    {
        CloseFlyout();
        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        menu.VerticalOffset = 2;
        anchor.Tag = "open";
        menu.Closed += (_, _) => anchor.Tag = null;
        menu.IsOpen = true;
    }

    private void Logo_Click(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu();
        m.Items.Add(Item("Об этом компьютере", () => ShellActions.Open("ms-settings:about")));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Параметры Windows…", () => ShellActions.Open("ms-settings:"), "Win+I"));
        m.Items.Add(Item("Настройки WinStyler…", () => Shell.OpenSettings()));
        m.Items.Add(Item("Диспетчер задач", () => ShellActions.Open("taskmgr.exe"), "Ctrl+Shift+Esc"));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Режим сна", PowerActions.Sleep));
        m.Items.Add(Item("Перезагрузить…", () => Confirm("Перезагрузить компьютер?", PowerActions.Restart)));
        m.Items.Add(Item("Выключить…", () => Confirm("Выключить компьютер?", PowerActions.ShutDown)));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Заблокировать экран", PowerActions.Lock, "Win+L"));
        m.Items.Add(Item("Выйти из системы…", () => Confirm("Выйти из учётной записи? Несохранённые данные будут потеряны.", PowerActions.SignOut)));
        ShowMenu(LogoButton, m);
    }

    private static void Confirm(string text, Action action)
    {
        if (MessageBox.Show(text, "WinStyler", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            action();
    }

    private void AppName_Click(object sender, RoutedEventArgs e)
    {
        var hwnd = _foreground.Current;
        var group = WindowWatcher.Groups.FirstOrDefault(g => g.Windows.Contains(hwnd));
        string name = AppNameText.Text;

        var m = new ContextMenu();
        if (group == null)
        {
            m.Items.Add(Item("Открыть Проводник", () => ShellActions.Open("explorer.exe")));
            m.Items.Add(Item("Настройки WinStyler…", () => Shell.OpenSettings()));
        }
        else
        {
            m.Items.Add(Item($"Новое окно «{name}»", () => ShellActions.Open(group.LaunchPath)));
            m.Items.Add(new Separator());
            m.Items.Add(Item("Свернуть окно", () => ShellActions.Minimize(hwnd)));
            m.Items.Add(Item($"Скрыть «{name}»", () => group.Windows.ForEach(ShellActions.Minimize)));
            m.Items.Add(Item("Закрыть окно", () => ShellActions.Close(hwnd), "Alt+F4"));
            m.Items.Add(new Separator());
            m.Items.Add(Item($"Завершить «{name}»", () => group.Windows.ForEach(ShellActions.Close)));
            m.Items.Add(Item("Завершить принудительно", () => ShellActions.Kill(group.Pids)));
        }
        ShowMenu(AppNameButton, m);
    }
}
