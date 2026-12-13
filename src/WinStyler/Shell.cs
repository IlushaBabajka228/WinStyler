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

    /// <summary>Показать / спрятать строку меню по сочетанию клавиш.</summary>
    public static void ToggleMenuBar() => _menuBar?.ToggleByHotkey();

    /// <summary>Dock отодвинут от края: сколько места от края экрана до его внутренней стороны (иначе 0).</summary>
    public static double DockFloatingSpace => _dock?.FloatingSpace ?? 0;

    /// <summary>Сколько места у своего края занимает строка меню (DIP); у остальных краёв — 0.</summary>
    public static Thickness MenuBarInset
    {
        get
        {
            var m = SettingsStore.Current.MenuBar;
            if (!m.Enabled || m.AutoHide) return new Thickness(0);
            double t = MenuBarWindow.BarThickness;
            return m.Position switch
            {
                DockPosition.Bottom => new Thickness(0, 0, 0, t),
                DockPosition.Left => new Thickness(t, 0, 0, 0),
                DockPosition.Right => new Thickness(0, 0, t, 0),
                _ => new Thickness(0, t, 0, 0),
            };
        }
    }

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
        Task.Run(Core.Archives.ArchiveTemp.CleanUp); // файлы, открытые из архивов в прошлый раз

        _menuBar = new MenuBarWindow();
        _menuBar.Show();
        _menuBar.ApplySettings();

        _dock = new DockWindow();
        _dock.Show();
        Modules.Actions.HotkeyService.Apply();
        Modules.Launcher.Launcher.Apply();
        Modules.Launcher.Launcher.Raising += () => { _dock?.BringOnTop(); _menuBar?.BringOnTop(); };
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
    private static Thickness _dockInset;

    /// <summary>
    /// Применить настройки. Ползунок шлёт изменения десятки раз в секунду, поэтому применяем только то, что реально поменялось:
    /// тянут размер Dock — не пересобираем тему и строку меню (иначе каждый шаг — пропущенный кадр).
    /// </summary>
    private static void ApplyAll()
    {
        var s = SettingsStore.Current;
        string[] now =
        {
            AppearanceJson(s.Appearance), Json(s.Dock), Json(s.MenuBar), Json(s.Windows), Json(s.Explorer), Json(s.Start),
        };
        var old = _applied;
        _applied = now;
        bool Changed(int i) => old == null || old[i] != now[i];

        bool appearance = Changed(0), windows = Changed(3), explorer = Changed(4);
        bool common = appearance || windows || explorer;

        if (appearance) ThemeManager.Apply();
        if (common || Changed(1) || Changed(2)) TaskbarService.ApplySettings();
        if (common || Changed(2)) _menuBar?.ApplySettings();
        // Dock встаёт рядом со строкой меню — переставляем, если она сменила край или перестала / начала занимать место.
        var inset = MenuBarInset;
        bool insetChanged = inset != _dockInset;
        _dockInset = inset;
        if (common || Changed(1) || insetChanged) _dock?.ApplySettings();
        if (Changed(2) || Changed(5)) Modules.Actions.HotkeyService.Apply();
        if (Changed(4) || Changed(5)) Modules.Launcher.Launcher.Apply();
        if (Changed(4)) Modules.Finder.ExplorerRedirect.Apply();
        if (common) { Modules.Launcher.Launcher.ClearIcons(); Modules.Launcher.Launcher.Rebuild(); }
    }

    private static string Json(object o) => System.Text.Json.JsonSerializer.Serialize(o);

    /// <summary>Оформление без вида кнопок окон: их окна меняют сами, перерисовывать тему, Dock и строку меню незачем.</summary>
    private static string AppearanceJson(AppearanceSettings a)
    {
        var node = System.Text.Json.JsonSerializer.SerializeToNode(a)!.AsObject();
        node.Remove(nameof(AppearanceSettings.WindowButtons));
        return node.ToJsonString();
    }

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
        Modules.Finder.ArchiveJobs.CancelAll();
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
