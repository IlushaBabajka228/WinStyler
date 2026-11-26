using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using WinStyler.Dock.Interop;
using WinStyler.Dock.Models;
using WinStyler.Dock.Services;

namespace WinStyler.Dock;

public partial class SettingsWindow : Window
{
    private const double MinIcon = 32, MaxIcon = 96;

    private readonly MainWindow _dock;
    private readonly DispatcherTimer _saveTimer;
    private bool _loading = true;

    private DockSettings S => _dock.Settings;

    public SettingsWindow(MainWindow dock)
    {
        _dock = dock;
        InitializeComponent();

        // Сохраняем на диск не на каждый сдвиг ползунка, а чуть погодя.
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); S.Save(); };

        SourceInitialized += (_, _) =>
        {
            // Тёмный заголовок окна.
            var hwnd = new WindowInteropHelper(this).Handle;
            int on = 1;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
        };
        Closed += (_, _) => { _saveTimer.Stop(); S.Save(); };

        LoadValues();
        _loading = false;
    }

    private void LoadValues()
    {
        SizeSlider.Value = (S.IconSize - MinIcon) / (MaxIcon - MinIcon);
        MagSlider.Value = S.Magnification;

        PositionPicker.Content = PositionName(S.Position);
        ThemePicker.Content = S.Theme == DockTheme.Dark ? "Тёмное" : "Светлое";
        IconStylePicker.Content = S.IconStyle == IconStyle.MacOS ? "macOS" : "Windows";

        AutoHideToggle.IsChecked = S.AutoHide;
        AnimateToggle.IsChecked = S.AnimateLaunch;
        IndicatorsToggle.IsChecked = S.ShowIndicators;
        RunningToggle.IsChecked = S.ShowRunningApps;
        ReplaceTaskbarToggle.IsChecked = S.ReplaceTaskbar;
        AutoStartToggle.IsChecked = AutoStart.IsEnabled();
        StartButtonToggle.IsChecked = S.ShowStartButton;
        TrashToggle.IsChecked = S.ShowTrash;
    }

    private static string PositionName(DockPosition p) => p switch
    {
        DockPosition.Left => "Слева",
        DockPosition.Right => "Справа",
        _ => "Внизу",
    };

    private void Apply()
    {
        if (_loading) return;
        _dock.ApplySettings();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        S.IconSize = Math.Round(MinIcon + SizeSlider.Value * (MaxIcon - MinIcon));
        S.Magnification = MagSlider.Value < 0.04 ? 0 : MagSlider.Value; // у левого края — "выкл."
        Apply();
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        S.AutoHide = AutoHideToggle.IsChecked == true;
        S.AnimateLaunch = AnimateToggle.IsChecked == true;
        S.ShowIndicators = IndicatorsToggle.IsChecked == true;
        S.ShowRunningApps = RunningToggle.IsChecked == true;
        S.ReplaceTaskbar = ReplaceTaskbarToggle.IsChecked == true;
        S.ShowStartButton = StartButtonToggle.IsChecked == true;
        S.ShowTrash = TrashToggle.IsChecked == true;

        if (sender == AutoStartToggle)
        {
            try
            {
                AutoStart.Set(AutoStartToggle.IsChecked == true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Не удалось изменить автозапуск:\n{ex.Message}", "WinStyler Dock");
                AutoStartToggle.IsChecked = AutoStart.IsEnabled();
            }
        }
        Apply();
    }

    /// <summary>Выпадающий список в стиле macOS (на основе контекстного меню).</summary>
    private void ShowPicker<T>(Button button, (string Label, T Value)[] options, T current, Action<T> set)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = PlacementMode.Bottom,
        };
        foreach (var (label, value) in options)
        {
            var mi = new MenuItem { Header = label, IsChecked = Equals(value, current) };
            mi.Click += (_, _) =>
            {
                set(value);
                button.Content = label;
                Apply();
            };
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    private void PositionPicker_Click(object sender, RoutedEventArgs e) =>
        ShowPicker(PositionPicker,
            new[] { ("Слева", DockPosition.Left), ("Внизу", DockPosition.Bottom), ("Справа", DockPosition.Right) },
            S.Position, v => S.Position = v);

    private void ThemePicker_Click(object sender, RoutedEventArgs e) =>
        ShowPicker(ThemePicker,
            new[] { ("Тёмное", DockTheme.Dark), ("Светлое", DockTheme.Light) },
            S.Theme, v => S.Theme = v);

    private void IconStylePicker_Click(object sender, RoutedEventArgs e) =>
        ShowPicker(IconStylePicker,
            new[] { ("macOS", IconStyle.MacOS), ("Windows", IconStyle.Windows) },
            S.IconStyle, v => S.IconStyle = v);
}
