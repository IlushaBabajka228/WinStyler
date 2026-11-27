using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using WinStyler.Core.Settings;

namespace WinStyler.Core.Theming;

/// <summary>
/// Единая палитра для всех окон WinStyler. Цвета кладутся в ресурсы приложения,
/// и все элементы берут их через DynamicResource — смена темы применяется мгновенно.
///
/// Ключи:
///   Theme.*  — обычные окна (настройки и т.п.)
///   Glass.*  — стеклянные панели (Dock, строка меню, всплывающие окна)
/// </summary>
public static class ThemeManager
{
    public static bool IsDark { get; private set; } = true;
    public static Color Accent { get; private set; } = Color.FromRgb(0x0A, 0x84, 0xFF);

    // Подложки панелей "как есть" — от них отталкиваются свои стили (SurfacePainter).
    public static Color BarTint { get; private set; }
    public static double BarAlpha { get; private set; } = 1;
    public static Color DockTint { get; private set; }
    public static double DockAlpha { get; private set; } = 1;
    public static Color SidebarTint { get; private set; }
    public static Color ContentTint { get; private set; }

    /// <summary>Тёмные ли сейчас иконки (с учётом "Авто").</summary>
    public static bool DarkIcons => SettingsStore.Current.Appearance.IconTone switch
    {
        IconTone.Light => false,
        IconTone.Dark => true,
        _ => IsDark,
    };

    /// <summary>Системная тема Windows поменялась (актуально для режима "Авто").</summary>
    public static event Action? SystemThemeChanged;

    private static bool _hooked;

    public static void Apply()
    {
        var a = SettingsStore.Current.Appearance;
        IsDark = a.Theme switch
        {
            ThemeMode.Light => false,
            ThemeMode.Dark => true,
            _ => SystemUsesDarkTheme(),
        };
        Accent = AccentFor(a.Accent, IsDark);

        var r = Application.Current.Resources;
        bool d = IsDark;

        // ----- Обычные окна -----
        Set(r, "Theme.WindowBg", d ? "#1E1E20" : "#F2F2F7");
        Set(r, "Theme.SidebarBg", d ? "#252527" : "#E9E9EE");
        Set(r, "Theme.CardBg", d ? "#2C2C2F" : "#FFFFFF");
        Set(r, "Theme.Text", d ? "#EDEDED" : "#1C1C1E");
        Set(r, "Theme.SubText", d ? "#8E8E93" : "#6E6E73");
        Set(r, "Theme.Separator", d ? "#3A3A3D" : "#E5E5EA");
        Set(r, "Theme.ControlBg", d ? "#3A3A3E" : "#E3E3E8");
        Set(r, "Theme.ToggleOff", d ? "#4A4A4E" : "#D1D1D6");
        Set(r, "Theme.SliderTrack", d ? "#3E3E42" : "#D5D5DA");
        Set(r, "Theme.Hover", d ? "#18FFFFFF" : "#0F000000");
        Set(r, "Theme.MenuBg", d ? "#F2262629" : "#F5F7F7F9");
        Set(r, "Theme.MenuBorder", d ? "#40FFFFFF" : "#26000000");
        Set(r, "Theme.Accent", Accent);
        Set(r, "Theme.AccentText", Colors.White);

        // ----- Стекло -----
        double t = Math.Clamp(a.Transparency, 0, 1);
        // С размытием фон можно делать прозрачнее — текст всё равно читается.
        double barAlpha = a.Glass ? 0.88 - 0.6 * t : 1.0;
        double flyoutAlpha = a.Glass ? 0.92 - 0.45 * t : 1.0;
        double dockAlpha = a.Glass ? 0.85 - 0.6 * t : 0.97 - 0.55 * t;

        var tintBase = d ? Color.FromRgb(0x24, 0x24, 0x28) : Color.FromRgb(0xF4, 0xF4, 0xF7);
        BarTint = tintBase; BarAlpha = barAlpha;
        DockTint = d ? Color.FromRgb(0x1E, 0x1E, 0x22) : Color.FromRgb(0xF2, 0xF2, 0xF6); DockAlpha = dockAlpha;
        SidebarTint = d ? Color.FromRgb(0x1C, 0x1C, 0x1F) : Color.FromRgb(0xEC, 0xEC, 0xF0);
        ContentTint = d ? Color.FromRgb(0x1E, 0x1E, 0x20) : Colors.White;
        Set(r, "Glass.BarTint", WithAlpha(tintBase, barAlpha));
        Set(r, "Glass.FlyoutTint", WithAlpha(d ? Color.FromRgb(0x2A, 0x2A, 0x2E) : Color.FromRgb(0xF6, 0xF6, 0xF8), flyoutAlpha));
        Set(r, "Glass.DockTint", WithAlpha(d ? Color.FromRgb(0x1E, 0x1E, 0x22) : Color.FromRgb(0xF2, 0xF2, 0xF6), dockAlpha));
        Set(r, "Glass.LabelBg", d ? "#EE1E1E22" : "#F5F4F4F7");
        Set(r, "Glass.Text", d ? "#F5F5F7" : "#1C1C1E");
        Set(r, "Glass.SubText", d ? "#A0A0A8" : "#6E6E73");
        Set(r, "Glass.Hover", d ? "#22FFFFFF" : "#14000000");
        Set(r, "Glass.Active", d ? "#33FFFFFF" : "#22000000");
        Set(r, "Glass.Separator", d ? "#33FFFFFF" : "#22000000");
        Set(r, "Glass.Border", d ? "#40FFFFFF" : "#80FFFFFF");
        Set(r, "Glass.Indicator", d ? "#E6FFFFFF" : "#B3000000");
        Set(r, "Glass.Control", d ? "#38FFFFFF" : "#1A000000");
        Set(r, "Glass.MenuTint", WithAlpha(d ? Color.FromRgb(0x28, 0x28, 0x2C) : Color.FromRgb(0xF4, 0xF4, 0xF6),
            a.Glass ? Math.Min(1, flyoutAlpha + 0.04) : 1.0));
        Set(r, "Glass.Module", d ? "#1CFFFFFF" : "#B3FFFFFF");
        // Контур и блик стекла, как у Dock в macOS: тёмная внешняя линия и светлая внутренняя сверху.
        Set(r, "Glass.Outline", d ? "#73000000" : "#1F000000");
        SetBrush(r, "Glass.Shine", Shine(d ? 0.26 : 0.75, d ? 0.07 : 0.25));
        Set(r, "Glass.LabelBorder", d ? "#26FFFFFF" : "#14000000");
        Set(r, "Glass.TextInverse", d ? "#1C1C1E" : "#F5F5F7");

        // ----- Окно настроек: полупрозрачная боковая панель поверх системного акрила -----
        Set(r, "Theme.SidebarGlass", WithAlpha(d ? Color.FromRgb(0x1C, 0x1C, 0x1F) : Color.FromRgb(0xEC, 0xEC, 0xF0), a.Glass ? 0.55 : 1.0));
        Set(r, "Theme.CardBorder", d ? "#12FFFFFF" : "#0D000000");

        // ----- Проводник (Finder) -----
        Set(r, "Theme.ContentBg", d ? "#1E1E20" : "#FFFFFF");
        Set(r, "Theme.RowAlt", d ? "#0AFFFFFF" : "#F4F4F6");
        Set(r, "Theme.SelectionInactive", d ? "#464649" : "#DCDCDE");
        Set(r, "Theme.IconSelection", d ? "#2EFFFFFF" : "#17000000");
        Set(r, "Theme.SidebarSelected", d ? "#2AFFFFFF" : "#1C000000");
        Set(r, "Theme.Field", d ? "#14FFFFFF" : "#0D000000");
        Set(r, "Theme.TitleBorder", d ? "#0FFFFFFF" : "#0F000000");

        if (!_hooked)
        {
            _hooked = true;
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (e.Category == UserPreferenceCategory.General &&
                    SettingsStore.Current.Appearance.Theme == ThemeMode.Auto &&
                    SystemUsesDarkTheme() != IsDark)
                {
                    Application.Current.Dispatcher.BeginInvoke(() => SystemThemeChanged?.Invoke());
                }
            };
        }
    }

    public static bool SystemUsesDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>Акцентные цвета как в macOS.</summary>
    public static Color AccentFor(AccentColor c, bool dark) => c switch
    {
        AccentColor.Purple => dark ? Hex("#BF5AF2") : Hex("#AF52DE"),
        AccentColor.Pink => dark ? Hex("#FF375F") : Hex("#FF2D55"),
        AccentColor.Red => dark ? Hex("#FF453A") : Hex("#FF3B30"),
        AccentColor.Orange => dark ? Hex("#FF9F0A") : Hex("#FF9500"),
        AccentColor.Yellow => dark ? Hex("#FFD60A") : Hex("#FFCC00"),
        AccentColor.Green => dark ? Hex("#30D158") : Hex("#34C759"),
        AccentColor.Graphite => dark ? Hex("#98989D") : Hex("#8E8E93"),
        _ => dark ? Hex("#0A84FF") : Hex("#007AFF"),
    };

    public static Color Hex(string s) => (Color)ColorConverter.ConvertFromString(s);

    private static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)Math.Round(Math.Clamp(a, 0, 1) * 255), c.R, c.G, c.B);

    private static LinearGradientBrush Shine(double top, double bottom)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        b.GradientStops.Add(new GradientStop(WithAlpha(Colors.White, top), 0));
        b.GradientStops.Add(new GradientStop(WithAlpha(Colors.White, bottom), 0.45));
        b.GradientStops.Add(new GradientStop(WithAlpha(Colors.White, bottom * 0.6), 1));
        return b;
    }

    private static void SetBrush(ResourceDictionary r, string key, Brush brush)
    {
        brush.Freeze();
        r[key] = brush;
    }

    private static void Set(ResourceDictionary r, string key, string hex) => Set(r, key, Hex(hex));

    private static void Set(ResourceDictionary r, string key, Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        r[key] = brush;
        r[key + ".Color"] = c;
    }
}
