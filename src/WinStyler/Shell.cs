using System.Windows;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;
using WinStyler.Modules.Docking;
using WinStyler.Modules.MenuBar;
using WinStyler.SettingsUi;

namespace WinStyler;

/// <summary>
/// Главный "дирижёр": запускает модули (Dock, строка меню, позже — Проводник и т.д.)
/// и раздаёт им изменения настроек.
/// </summary>
public static class Shell
{
    private static DockWindow? _dock;
    private static MenuBarWindow? _menuBar;
    private static SettingsWindow? _settings;
    private static bool _cleaned;

    /// <summary>Сколько места сверху занимает строка меню (DIP).</summary>
    public static double TopInset => SettingsStore.Current.MenuBar is { Enabled: true, AutoHide: false } ? MenuBarWindow.BarHeight : 0;

    /// <summary>Время в формате, выбранном в настройках часов (24 или 12 часов).</summary>
    public static string FormatTime(DateTime t, bool seconds = false) =>
        SettingsStore.Current.MenuBar.Clock12h
            ? t.ToString(seconds ? "h:mm:ss tt" : "h:mm tt", System.Globalization.CultureInfo.InvariantCulture)
            : t.ToString(seconds ? "HH:mm:ss" : "HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    public static void Start()
    {
        SettingsStore.Load();
        AutoStart.Migrate();
        ThemeManager.Apply();
        TaskbarService.ApplySettings();
        WindowWatcher.Start();
        ToastPlacement.Start();
        Core.Controls.AutoScroll.Install();

        _menuBar = new MenuBarWindow();
        _menuBar.Show();
        _menuBar.ApplySettings();

        _dock = new DockWindow();
        _dock.Show();
        Modules.Actions.HotkeyService.Apply();
        Modules.Launcher.Launcher.Apply();
        Modules.Finder.ExplorerRedirect.Apply();

        SettingsStore.Changed += ApplyAll;
        ThemeManager.SystemThemeChanged += () => { _applied = null; SettingsStore.NotifyChanged(); };

        // Windows сама показывает свою панель задач (курсор у края, клавиша Win) —
        // тут же прячем её обратно.
        _taskbarGuard.Tick += (_, _) =>
        {
            var w = SettingsStore.Current.Windows;
            TaskbarService.Guard(w.ReplaceTaskbar && w.TaskbarHiddenByUs);
        };
        _taskbarGuard.Start();
    }

    private static readonly System.Windows.Threading.DispatcherTimer _taskbarGuard = new() { Interval = TimeSpan.FromMilliseconds(100) };

    private static string[]? _applied;

    /// <summary>
    /// Применить настройки. Ползунок шлёт изменения десятки раз в секунду, поэтому применяем только то, что реально поменялось:
    /// тянут размер Dock — не пересобираем тему и строку меню (иначе каждый шаг — пропущенный кадр).
    /// </summary>
    private static void ApplyAll()
    {
        var s = SettingsStore.Current;
        string[] now =
        {
            Json(s.Appearance), Json(s.Dock), Json(s.MenuBar), Json(s.Windows), Json(s.Explorer), Json(s.Start),
        };
        var old = _applied;
        _applied = now;
        bool Changed(int i) => old == null || old[i] != now[i];

        bool appearance = Changed(0), windows = Changed(3), explorer = Changed(4);
        bool common = appearance || windows || explorer;

        if (appearance) ThemeManager.Apply();
        if (common || Changed(1) || Changed(2)) TaskbarService.ApplySettings();
        if (common || Changed(2)) _menuBar?.ApplySettings();
        if (common || Changed(1)) _dock?.ApplySettings();
        if (Changed(2) || Changed(5)) Modules.Actions.HotkeyService.Apply();
        if (Changed(4) || Changed(5)) Modules.Launcher.Launcher.Apply();
        if (Changed(4)) Modules.Finder.ExplorerRedirect.Apply();
        if (common) { Modules.Launcher.Launcher.ClearIcons(); Modules.Launcher.Launcher.Rebuild(); }
    }

    private static string Json(object o) => System.Text.Json.JsonSerializer.Serialize(o);

    public static void OpenSettings(string? page = null)
    {
        if (_settings == null)
        {
            _settings = new SettingsWindow();
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
        _settings.Activate();
        if (page != null) _settings.Navigate(page);
    }

    public static void Exit()
    {
        EmergencyCleanup();
        Modules.Finder.Finder.CloseAll();
        _settings?.Close();
        _dock?.Close();
        _menuBar?.Close();
        Application.Current.Shutdown();
    }

    /// <summary>Возвращаем Windows в исходный вид. Безопасно вызывать много раз.</summary>
    public static void EmergencyCleanup()
    {
        if (_cleaned) return;
        _cleaned = true;
        try { SettingsStore.Save(); } catch { /* ignore */ }
        try { Modules.Launcher.Launcher.Shutdown(); } catch { /* ignore */ }
        try { Modules.Finder.ExplorerRedirect.Stop(); } catch { /* ignore */ }
        try { _dock?.Cleanup(); } catch { /* ignore */ }
        try { _menuBar?.Cleanup(); } catch { /* ignore */ }
        try { ToastPlacement.Stop(); } catch { /* ignore */ }
        try { TaskbarService.Restore(); } catch { /* ignore */ }
    }
}
