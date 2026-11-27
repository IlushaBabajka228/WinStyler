using System.IO;
using System.Windows;
using System.Windows.Interop;
using WinStyler.Core.Settings;

namespace WinStyler.Modules.Finder;

/// <summary>Модуль "Проводник": открывает окна и связывает их с Dock.</summary>
public static class Finder
{
    private static readonly List<FinderWindow> _windows = new();

    public static IReadOnlyList<FinderWindow> Windows => _windows;

    /// <summary>Окна Проводника — для индикатора и переключения окон в Dock.</summary>
    public static IEnumerable<IntPtr> Handles =>
        _windows.Select(w => new WindowInteropHelper(w).Handle).Where(h => h != IntPtr.Zero);

    public static FinderWindow Open(string? path = null)
    {
        bool cascade = _windows.LastOrDefault() is { WindowState: WindowState.Normal };
        var w = new FinderWindow(path, restorePlacement: !cascade);
        // Новое окно — чуть сдвинутым относительно предыдущего, как в macOS; первое — там, где закрыли прошлое.
        if (_windows.LastOrDefault() is { WindowState: WindowState.Normal } last)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = last.Left + 26;
            w.Top = last.Top + 26;
        }
        else if (w.WindowStartupLocation != WindowStartupLocation.Manual) w.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _windows.Add(w);
        w.Closed += (_, _) => _windows.Remove(w);
        w.Show();
        w.Activate();
        return w;
    }

    /// <summary>Переоткрыть окна на тех же местах и папках (сменился режим прозрачности окна).</summary>
    public static void ReopenAll()
    {
        var transparent = SettingsStore.Current.Explorer.Style.Mode == SurfaceMode.Transparent;
        foreach (var old in _windows.Where(w => w.Layered != transparent).ToList())
        {
            var w = new FinderWindow(old.CurrentFolder, restorePlacement: false)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = old.RestoreBounds.Left, Top = old.RestoreBounds.Top,
                Width = old.RestoreBounds.Width, Height = old.RestoreBounds.Height,
            };
            bool max = old.WindowState == WindowState.Maximized;
            _windows.Add(w);
            w.Closed += (_, _) => _windows.Remove(w);
            old.Close();
            w.Show();
            if (max) w.WindowState = WindowState.Maximized;
        }
    }

    /// <summary>Клик по "Проводнику" в Dock: нет окон — открыть, есть — показать (или переключить на следующее).</summary>
    public static void ActivateFromDock()
    {
        if (_windows.Count == 0)
        {
            Open();
            return;
        }
        var active = _windows.FirstOrDefault(w => w.IsActive);
        FinderWindow target;
        if (active == null) target = _windows[^1];
        else if (_windows.Count > 1) target = _windows[(_windows.IndexOf(active) + 1) % _windows.Count];
        else
        {
            active.WindowState = WindowState.Minimized; // как в Dock для других программ: повторный клик сворачивает
            return;
        }
        if (target.WindowState == WindowState.Minimized) target.WindowState = WindowState.Normal;
        target.Activate();
    }

    public static void RefreshAll()
    {
        foreach (var w in _windows) w.Reload();
    }

    /// <summary>Содержимое корзины изменилось — обновить окна, где она открыта.</summary>
    public static void RefreshTrash()
    {
        foreach (var w in _windows) w.ReloadIfTrash();
    }

    /// <summary>Открыть Корзину (из Dock): уже открытое окно с ней — показать, иначе новое.</summary>
    public static void OpenTrash()
    {
        if (_windows.FirstOrDefault(w => w.ShowsTrash) is { } w)
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
            w.ReloadIfTrash();
        }
        else Open(Places.Trash);
    }

    public static void RebuildSidebars()
    {
        foreach (var w in _windows) w.RebuildSidebar();
    }

    public static void CloseAll()
    {
        foreach (var w in _windows.ToList()) w.Close();
    }

    /// <summary>Этот элемент Dock — "Проводник" (explorer.exe), который мы подменяем своим.</summary>
    public static bool HandlesDockPath(string path) =>
        SettingsStore.Current.Explorer.ReplaceInDock &&
        (Path.GetFileName(path).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) || Directory.Exists(path));

    /// <summary>Открыть элемент Dock: папку — в ней, explorer.exe — "как обычно".</summary>
    public static void OpenDockPath(string path)
    {
        if (Directory.Exists(path)) Open(path);
        else ActivateFromDock();
    }
}
