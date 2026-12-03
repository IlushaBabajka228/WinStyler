using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using WinStyler.Core.Localization;
using WinStyler.Core.Settings;

namespace WinStyler.Core.Controls;

/// <summary>
/// Кнопки окна «закрыть / свернуть / развернуть» для окон со своим заголовком
/// (системные кнопки у них убраны через <c>Glass.HideSystemCaptionButtons</c>).
///
/// Два вида — по настройке «Кнопки окон»:
/// • как в macOS — цветные кружки слева сверху (отступ — <see cref="MacMargin"/>);
/// • как в Windows 11 — «— □ ✕» в правом верхнем углу окна.
/// Кладётся поверх всего окна (в корневую сетку, на все колонки) — сама встаёт в нужный угол.
/// Окно, которому нужно освободить место под кнопки справа, слушает <see cref="StyleChanged"/>.
/// </summary>
public sealed class CaptionButtons : StackPanel
{
    private const string CloseGlyph = "M3.75,3.75 L8.25,8.25 M8.25,3.75 L3.75,8.25";
    private const string MinimizeGlyph = "M3.25,6 L8.75,6";
    private const string MaximizeGlyph = "M3.25,6 L8.75,6 M6,3.25 L6,8.75";

    /// <summary>Размер кнопок в стиле Windows.</summary>
    public const double WindowsButtonWidth = 46, WindowsButtonHeight = 32;

    private Window? _window;
    private bool _showMinimize = true, _showMaximize = true;
    private Button? _maximize;
    private bool? _builtWindows;

    /// <summary>Сейчас выбраны кнопки в стиле Windows (справа).</summary>
    public static bool WindowsStyle => SettingsStore.Current.Appearance.WindowButtons == "windows";

    /// <summary>Вид кнопок сменился (true — теперь в стиле Windows).</summary>
    public event Action<bool>? StyleChanged;

    /// <summary>Отступ кружков macOS от левого верхнего угла окна.</summary>
    public Thickness MacMargin { get; set; } = new(20, 20, 0, 0);

    /// <summary>Показывать «свернуть» (у диалогов можно убрать).</summary>
    public bool ShowMinimize { get => _showMinimize; set { _showMinimize = value; Rebuild(); } }

    /// <summary>Показывать «развернуть».</summary>
    public bool ShowMaximize { get => _showMaximize; set { _showMaximize = value; Rebuild(); } }

    /// <summary>Сколько места справа сверху занимают кнопки (0 — кнопки сейчас слева, в стиле macOS).</summary>
    public double ReservedRight => _builtWindows == true ? WindowsButtonWidth * Children.Count : 0;

    public CaptionButtons()
    {
        Orientation = Orientation.Horizontal;
        Background = Brushes.Transparent;   // иначе IsMouseOver панели не ловится между кружками
        VerticalAlignment = VerticalAlignment.Top;
        WindowChrome.SetIsHitTestVisibleInChrome(this, true);
        Panel.SetZIndex(this, 1000);

        Loaded += (_, _) =>
        {
            if (_window == null)
            {
                _window = Window.GetWindow(this);
                if (_window != null) _window.StateChanged += (_, _) => UpdateMaximizeGlyph();
            }
            SettingsStore.Changed -= OnSettingsChanged;
            SettingsStore.Changed += OnSettingsChanged;
            Rebuild();
        };
        Unloaded += (_, _) => SettingsStore.Changed -= OnSettingsChanged;
        Rebuild();
    }

    private void OnSettingsChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnSettingsChanged);
            return;
        }
        if (_builtWindows != WindowsStyle) Rebuild();
    }

    private void Rebuild()
    {
        bool win = WindowsStyle;
        bool changed = _builtWindows != null && _builtWindows != win;
        _builtWindows = win;
        Children.Clear();
        _maximize = null;
        if (win) BuildWindows();
        else BuildMac();
        if (changed) StyleChanged?.Invoke(win);
    }

    // ----- macOS: цветные кружки слева -----

    private void BuildMac()
    {
        HorizontalAlignment = HorizontalAlignment.Left;
        Margin = MacMargin;
        Mac("#FF5F57", CloseGlyph, L.T("Закрыть"), w => w.Close());
        if (_showMinimize) Mac("#FEBC2E", MinimizeGlyph, L.T("Свернуть"), w => w.WindowState = WindowState.Minimized);
        if (_showMaximize) _maximize = Mac("#28C840", MaximizeGlyph, L.T("Развернуть"), ToggleMaximize);
        ((Button)Children[^1]).Margin = new Thickness(0);

        if (_maximize != null && !CanResize)
        {
            // Неактивная зелёная кнопка в macOS — серый кружок без значка.
            _maximize.IsEnabled = false;
            _maximize.SetResourceReference(BackgroundProperty, "Theme.SliderTrack");
            _maximize.Content = null;
            _maximize.ToolTip = null;
        }
    }

    private Button Mac(string color, string glyph, string tip, Action<Window> action)
    {
        var b = new Button
        {
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
            Content = glyph,
            ToolTip = tip,
        };
        b.SetResourceReference(StyleProperty, "TrafficLight");
        Wire(b, action);
        Children.Add(b);
        return b;
    }

    // ----- Windows: «— □ ✕» справа -----

    private void BuildWindows()
    {
        HorizontalAlignment = HorizontalAlignment.Right;
        Margin = new Thickness(0);
        if (_showMinimize) Win("", L.T("Свернуть"), w => w.WindowState = WindowState.Minimized);
        if (_showMaximize)
        {
            _maximize = Win("", L.T("Развернуть"), ToggleMaximize);
            _maximize.IsEnabled = CanResize;
            UpdateMaximizeGlyph();
        }
        Win("", L.T("Закрыть"), w => w.Close()).Tag = "close";
    }

    private Button Win(string glyph, string tip, Action<Window> action)
    {
        var b = new Button { Content = glyph, ToolTip = tip };
        b.SetResourceReference(StyleProperty, "WinCaptionButton");
        Wire(b, action);
        Children.Add(b);
        return b;
    }

    /// <summary>У развёрнутого окна — значок «восстановить».</summary>
    private void UpdateMaximizeGlyph()
    {
        if (_maximize == null || _builtWindows != true) return;
        bool max = _window?.WindowState == WindowState.Maximized;
        _maximize.Content = max ? "" : "";
        _maximize.ToolTip = max ? L.T("Свернуть в окно") : L.T("Развернуть");
    }

    // ----- Общее -----

    private bool CanResize => (_window ?? Window.GetWindow(this)) is null or { ResizeMode: ResizeMode.CanResize or ResizeMode.CanResizeWithGrip };

    private static void ToggleMaximize(Window w) =>
        w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Wire(Button b, Action<Window> action) =>
        b.Click += (_, _) => { if ((_window ?? Window.GetWindow(this)) is { } w) action(w); };
}
