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
    public static double TopInset => SettingsStore.Current.MenuBar.Enabled ? MenuBarWindow.BarHeight : 0;

    public static void Start()
    {
        SettingsStore.Load();
        AutoStart.Migrate();
        ThemeManager.Apply();
        TaskbarService.ApplySettings();
        WindowWatcher.Start();

        _menuBar = new MenuBarWindow();
        _menuBar.Show();
        _menuBar.ApplySettings();

        _dock = new DockWindow();
        _dock.Show();
        Modules.Actions.HotkeyService.Apply();

        SettingsStore.Changed += ApplyAll;
        ThemeManager.SystemThemeChanged += SettingsStore.NotifyChanged;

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

    private static void ApplyAll()
    {
        ThemeManager.Apply();
        TaskbarService.ApplySettings();
        _menuBar?.ApplySettings();
        _dock?.ApplySettings();
        Modules.Actions.HotkeyService.Apply();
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
        try { _dock?.Cleanup(); } catch { /* ignore */ }
        try { _menuBar?.Cleanup(); } catch { /* ignore */ }
        try { TaskbarService.Restore(); } catch { /* ignore */ }
    }
}
