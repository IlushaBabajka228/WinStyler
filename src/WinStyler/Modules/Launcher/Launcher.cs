using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using WinStyler.Core.Controls;
using WinStyler.Core.Icons;
using WinStyler.Core.Interop;
using WinStyler.Core.Localization;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;

namespace WinStyler.Modules.Launcher;

/// <summary>«Пуск» и поиск WinStyler: кто что открывает и общие действия.</summary>
public static class Launcher
{
    private static StartMenuWindow? _start;
    private static SpotlightWindow? _spotlight;
    private static bool _hooked;

    private static StartSettings S => SettingsStore.Current.Start;

    public static void Apply()
    {
        if (!_hooked)
        {
            _hooked = true;
            StartKeyHook.StartPressed += ToggleStart;
            StartKeyHook.ExplorerPressed += () => ForceForeground(Finder.Finder.Open());
            AppCatalog.ExtraApps = () => SettingsStore.Current.Dock.Items.Where(i => i.Arguments == null).Select(i => (i.Name, i.Path)).ToList();
            AppCatalog.RefreshAsync();
        }
        StartKeyHook.Apply(S.ReplaceStartMenu, S.CtrlEsc, SettingsStore.Current.Explorer.ReplaceWinE);
    }

    public static void Shutdown()
    {
        StartKeyHook.Stop();
        _start?.Close();
        _spotlight?.Close();
    }

    public static bool StartOpen => _start is { IsVisible: true };

    public static void ToggleStart()
    {
        if (!S.ReplaceStartMenu)
        {
            ShellActions.OpenStartMenu();
            return;
        }
        if (_spotlight is { IsShown: true }) _spotlight.Dismiss();
        _start ??= new StartMenuWindow();
        // Открыт, но не в фокусе (например, полноэкранная игра перехватила его) — второе нажатие поднимает его,
        // а не закрывает. Иначе Win срабатывал «через раз».
        if (_start.IsForeground) _start.Dismiss();
        else if (_start.IsShown) _start.Reactivate();
        else _start.Present();
    }

    public static void ToggleSpotlight()
    {
        if (_start is { IsShown: true }) _start.Dismiss();
        // Сменили форму окна поиска так, что его нужно создать заново.
        if (_spotlight is { IsVisible: false, NeedsRebuild: true }) { _spotlight.Close(); _spotlight = null; }
        _spotlight ??= new SpotlightWindow();
        if (_spotlight.IsForeground) _spotlight.Dismiss();
        else if (_spotlight.IsShown) _spotlight.Reactivate();
        else _spotlight.Present();
    }

    /// <summary>Пересоздать окна (сменилась тема/язык/стекло).</summary>
    public static void Rebuild()
    {
        if (_start is { IsVisible: false }) { _start.Close(); _start = null; }
        if (_spotlight is { IsVisible: false }) { _spotlight.Close(); _spotlight = null; }
    }

    public static void Launch(AppEntry app, bool admin = false)
    {
        S.Launches[app.Id] = S.Launches.GetValueOrDefault(app.Id) + 1;
        SettingsStore.SaveSoon();

        string? file = AppCatalog.FilePath(app);
        bool explorer = app.Id.Equals("Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase)
                        || (file != null && Path.GetFileName(file).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase));
        if (explorer && SettingsStore.Current.Explorer.ReplaceInDock && !admin)
        {
            Finder.Finder.Open();
            return;
        }
        try { AppCatalog.Launch(app, admin); }
        catch (Exception ex) { MacDialog.Alert(null, L.F("Не удалось открыть «{0}»", app.Name), ex.Message); }
    }

    public static void OpenFolder(string path)
    {
        if (SettingsStore.Current.Explorer.ReplaceInDock) Finder.Finder.Open(path);
        else ShellActions.Open(path);
    }

    /// <summary>Показать файл в папке (в Проводнике WinStyler — с выделением).</summary>
    public static void Reveal(string path)
    {
        if (Directory.Exists(path) && !File.Exists(path))
        {
            string? parent = Path.GetDirectoryName(path.TrimEnd('\\'));
            if (parent == null) { OpenFolder(path); return; }
            if (SettingsStore.Current.Explorer.ReplaceInDock) Finder.Finder.Open(parent).Navigate(parent, select: path);
            else ShellActions.Open("explorer.exe", $"/select,\"{path}\"");
            return;
        }
        string dir = Path.GetDirectoryName(path) ?? path;
        if (SettingsStore.Current.Explorer.ReplaceInDock) Finder.Finder.Open(dir).Navigate(dir, select: path);
        else ShellActions.Open("explorer.exe", $"/select,\"{path}\"");
    }

    public static void ConfirmPower(string question, Action action)
    {
        if (MacDialog.Confirm(null, question, L.T("Несохранённые данные в открытых программах могут пропасть."), L.T("Да"), destructive: true))
            action();
    }

    public static bool IsPinned(AppEntry app) => Pinned().Any(a => a.Id.Equals(app.Id, StringComparison.OrdinalIgnoreCase));

    public static void Pin(AppEntry app, bool pin)
    {
        var ids = Pinned().Select(a => a.Id).ToList();
        ids.RemoveAll(i => i.Equals(app.Id, StringComparison.OrdinalIgnoreCase));
        if (pin) ids.Add(app.Id);
        S.Pinned = ids;
        SettingsStore.SaveSoon();
    }

    public static void MovePinned(string id, int index)
    {
        var ids = Pinned().Select(a => a.Id).ToList();
        int from = ids.FindIndex(i => i.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (from < 0) return;
        ids.RemoveAt(from);
        ids.Insert(Math.Clamp(index, 0, ids.Count), id);
        S.Pinned = ids;
        SettingsStore.SaveSoon();
    }

    public static bool CanAddToDock(AppEntry app) => AppCatalog.FilePath(app) != null;

    public static void AddToDock(AppEntry app)
    {
        if (AppCatalog.FilePath(app) is not { } path) return;
        var items = SettingsStore.Current.Dock.Items;
        if (items.Any(i => i.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) return;
        items.Add(new DockEntry { Name = app.Name, Path = path });
        SettingsStore.NotifyChanged();
        SettingsStore.SaveSoon();
    }

    /// <summary>Закреплённые программы. Пока пользователь ничего не закреплял — подбираем популярные из установленных.</summary>
    public static List<AppEntry> Pinned()
    {
        var apps = AppCatalog.Apps;
        if (S.Pinned != null)
            return S.Pinned.Select(AppCatalog.Resolve).Where(a => a != null).Select(a => a!).ToList();

        var result = new List<AppEntry>();
        foreach (var names in Suggested)
        {
            var app = apps.FirstOrDefault(a => names.Any(n => a.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
                      ?? apps.FirstOrDefault(a => names.Any(n => a.Name.StartsWith(n + " ", StringComparison.OrdinalIgnoreCase)));
            if (app != null && !result.Contains(app)) result.Add(app);
            if (result.Count >= 18) break;
        }
        return result;
    }

    private static readonly string[][] Suggested =
    {
        new[] { "Google Chrome", "Microsoft Edge", "Firefox", "Yandex", "Opera GX", "Opera", "Brave" },
        new[] { "Проводник", "File Explorer" },
        new[] { "Telegram Desktop", "Telegram", "AyuGram Desktop" },
        new[] { "Discord" },
        new[] { "Spotify", "Яндекс Музыка" },
        new[] { "Steam" },
        new[] { "Параметры", "Settings" },
        new[] { "Microsoft Store" },
        new[] { "Visual Studio Code", "Visual Studio 2022", "Rider", "PhpStorm" },
        new[] { "Терминал", "Terminal", "Windows Terminal" },
        new[] { "Word" },
        new[] { "Excel" },
        new[] { "PowerPoint" },
        new[] { "Фотографии", "Photos" },
        new[] { "Блокнот", "Notepad" },
        new[] { "Калькулятор", "Calculator" },
        new[] { "Paint" },
        new[] { "Ножницы", "Snipping Tool" },
        new[] { "OBS Studio" },
        new[] { "Epic Games Launcher" },
    };

    // ---------- Иконки ----------

    private static readonly Dictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, List<Action<ImageSource?>>> Waiting = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.BlockingCollection<(string Key, string Path, bool Styled, int Size, bool Thumbnail)> Queue = new();
    private static bool _workers;

    /// <summary>Иконка (в стиле macOS для программ) — из кэша сразу или позже через callback.</summary>
    public static void Icon(string path, bool styled, int size, Action<ImageSource?> done)
    {
        string key = $"{path}|{styled}|{size}|{SettingsStore.Current.Appearance.IconStyle}|{ThemeManager.DarkIcons}";
        if (Icons.TryGetValue(key, out var img)) { done(img); return; }
        if (Waiting.TryGetValue(key, out var list)) { list.Add(done); return; }
        Waiting[key] = new List<Action<ImageSource?>> { done };
        EnsureWorkers();
        Queue.Add((key, path, styled, size, false));
    }

    /// <summary>
    /// Миниатюра содержимого файла (картинка, кадр видео); null — если Windows её не строит.
    /// В ключе — время изменения: файл перезаписали — миниатюра новая.
    /// </summary>
    public static void Thumbnail(string path, int size, Action<ImageSource?> done)
    {
        long ticks = 0;
        try { ticks = File.GetLastWriteTimeUtc(path).Ticks; } catch { /* ignore */ }
        string key = $"thumb:{path}|{size}|{ticks}";
        if (Icons.TryGetValue(key, out var img)) { done(img); return; }
        if (Waiting.TryGetValue(key, out var list)) { list.Add(done); return; }
        Waiting[key] = new List<Action<ImageSource?>> { done };
        EnsureWorkers();
        Queue.Add((key, path, false, size, true));
    }

    public static void ClearIcons() => Icons.Clear();

    private static void EnsureWorkers()
    {
        if (_workers) return;
        _workers = true;
        var dispatcher = Application.Current.Dispatcher;
        for (int i = 0; i < 3; i++)
        {
            var t = new Thread(() =>
            {
                foreach (var job in Queue.GetConsumingEnumerable())
                {
                    ImageSource? img = null;
                    try
                    {
                        var raw = job.Thumbnail ? IconLoader.TryLoadThumbnail(job.Path, job.Size) : IconLoader.Load(job.Path, job.Size);
                        if (raw != null)
                            img = job.Styled ? IconStyler.Style(raw, SettingsStore.Current.Appearance.IconStyle, ThemeManager.DarkIcons) : raw;
                    }
                    catch { /* ignore */ }
                    dispatcher.BeginInvoke(() =>
                    {
                        Icons[job.Key] = img;
                        if (Waiting.Remove(job.Key, out var callbacks))
                            foreach (var cb in callbacks) cb(img);
                    });
                }
            }) { IsBackground = true, Name = "LauncherIcons" + i, Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
    }

    // ---------- Окна ----------

    /// <summary>
    /// Перед тем как «Пуск» или поиск встанут на передний план: Shell поднимает Dock и строку меню
    /// над полноэкранной игрой (она бывает «поверх всех»), иначе по Win они остаются под ней.
    /// </summary>
    public static event Action? Raising;

    /// <summary>Вывести окно на передний план, даже если фокус сейчас у другой программы.</summary>
    public static void ForceForeground(Window w)
    {
        try { Raising?.Invoke(); } catch { /* не мешаем открыть «Пуск» */ }
        var hwnd = new WindowInteropHelper(w).Handle;
        var fg = GetForegroundWindow();
        uint fgThread = GetWindowThreadProcessId(fg, out _);
        uint me = GetCurrentThreadId();
        bool attached = fgThread != me && AttachThreadInput(me, fgThread, true);
        try
        {
            // Поверх всех «поверх всех» окон (полноэкранные видео и игры тоже бывают Topmost).
            NativeMethods.SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE);
            SetForegroundWindow(hwnd);
            BringWindowToTop(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(me, fgThread, false);
        }
        w.Activate();
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
