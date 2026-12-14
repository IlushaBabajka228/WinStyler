using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace WinStyler.Core.Platform;

/// <summary>Программа из списка «Все приложения» Windows (shell:AppsFolder) — и обычная, и из Microsoft Store.</summary>
public sealed record AppEntry(string Name, string Id)
{
    /// <summary>Другое имя для поиска: имя файла программы ("cmd" у «Командной строки», "wt" у Терминала).</summary>
    public string? Alias { get; init; }

    /// <summary>Путь, по которому Shell отдаёт иконку и запускает программу.</summary>
    public string ShellPath => IsFile ? Id : @"shell:AppsFolder\" + Id;

    /// <summary>Программа найдена не в списке Windows, а по ярлыку или файлу (рабочий стол, Dock).</summary>
    public bool IsFile => Id.Length > 2 && Id[1] == ':' && Id[2] == '\\';
}

/// <summary>Список установленных программ. Читается в фоне и обновляется раз в несколько минут.</summary>
public static class AppCatalog
{
    private static List<AppEntry> _apps = new();
    private static DateTime _loadedAt;
    private static Task? _loading;

    public static IReadOnlyList<AppEntry> Apps => _apps;

    public static event Action? Updated;

    /// <summary>Дополнительные программы (например, из Dock): имя и путь к exe или ярлыку.</summary>
    public static Func<IEnumerable<(string Name, string Path)>>? ExtraApps { get; set; }

    /// <summary>Обновить список, если он устарел (или ещё не загружен).</summary>
    public static Task RefreshAsync(bool force = false)
    {
        ExeIndex.RefreshAsync();
        if (_loading is { IsCompleted: false }) return _loading;
        if (!force && _apps.Count > 0 && DateTime.Now - _loadedAt < TimeSpan.FromMinutes(5)) return Task.CompletedTask;

        var tcs = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                var list = Enumerate();
                if (list.Count > 0)
                {
                    _apps = list;
                    _loadedAt = DateTime.Now;
                    Updated?.Invoke();
                }
            }
            catch { /* оставляем старый список */ }
            tcs.TrySetResult();
        }) { IsBackground = true, Name = "AppCatalog" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return _loading = tcs.Task;
    }

    private static readonly string[] Junk =
    {
        "uninstall", "удалить", "удаление", "деинстал", "readme", "read me", "help", "справк", "документац", "documentation", "website", "веб-сайт",
        "release notes", "license", "лиценз", "manual", "руководств",
    };

    private static List<AppEntry> Enumerate()
    {
        var type = Type.GetTypeFromProgID("Shell.Application");
        if (type == null) return new();
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic folder = shell.NameSpace("shell:AppsFolder");
        var list = new List<AppEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (dynamic item in folder.Items())
        {
            string name = item.Name ?? "";
            string id = item.Path ?? "";
            if (name.Length == 0 || id.Length == 0) continue;
            string lname = name.ToLowerInvariant(), lid = id.ToLowerInvariant();
            if (Junk.Any(lname.Contains)) continue;
            if (lid.StartsWith("http") || lid.EndsWith(".url") || lid.EndsWith(".chm") || lid.EndsWith(".txt")
                || lid.EndsWith(".pdf") || lid.EndsWith(".htm") || lid.EndsWith(".html") || lid.EndsWith(".ini")) continue;
            if (!seen.Add(name + "|" + id)) continue;
            list.Add(new AppEntry(name, id) { Alias = AliasFor(id) });
        }

        // Программы без ярлыка в меню «Пуск» (portable, Telegram и т.п.) — с рабочего стола и из Dock.
        var names = new HashSet<string>(list.Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<string>(list.Select(FilePath).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        void AddFile(string name, string path)
        {
            if (name.Length == 0 || names.Contains(name)) return;
            string? target = path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? AppIdentity.ResolveShortcut(path) : path;
            if (target == null || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(target) || !targets.Add(target)) return;
            if (Junk.Any(name.ToLowerInvariant().Contains)) return;
            names.Add(name);
            list.Add(new AppEntry(name, path) { Alias = Path.GetFileNameWithoutExtension(target) });
        }
        foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) })
        {
            try
            {
                foreach (var lnk in Directory.EnumerateFiles(dir, "*.lnk"))
                    AddFile(Path.GetFileNameWithoutExtension(lnk), lnk);
            }
            catch { /* ignore */ }
        }
        foreach (var (name, path) in ExtraApps?.Invoke() ?? Enumerable.Empty<(string, string)>())
        {
            try { AddFile(name, path); } catch { /* ignore */ }
        }

        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return list;
    }

    // Программы из Microsoft Store: короткие имена, по которым их ищут.
    private static readonly (string Prefix, string Alias)[] StoreAliases =
    {
        ("Microsoft.WindowsTerminal", "wt terminal"), ("Microsoft.WindowsCalculator", "calc"), ("Microsoft.WindowsNotepad", "notepad"),
        ("Microsoft.Paint", "mspaint paint"), ("windows.immersivecontrolpanel", "settings ms-settings"), ("Microsoft.ScreenSketch", "snip snippingtool"),
        ("Microsoft.WindowsStore", "store"), ("Microsoft.Windows.Photos", "photos"), ("Microsoft.ZuneMusic", "media player"),
        ("Microsoft.WindowsCamera", "camera"), ("Microsoft.Windows.Explorer", "explorer"), ("Microsoft.OutlookForWindows", "outlook"),
    };

    private static string? AliasFor(string id)
    {
        if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || id.EndsWith(".msc", StringComparison.OrdinalIgnoreCase))
            return Path.GetFileNameWithoutExtension(id);
        foreach (var (prefix, alias) in StoreAliases)
            if (id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return alias;
        return null;
    }

    public static AppEntry? Find(string id) => _apps.FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Как <see cref="Find"/>, но программа, которой нет в списке Windows (exe, найденный поиском),
    /// тоже находится — по пути к файлу. Нужна для групп и закреплённых: туда можно добавить любую программу.
    /// </summary>
    public static AppEntry? Resolve(string id)
    {
        if (Find(id) is { } app) return app;
        if (!new AppEntry("", id).IsFile || !File.Exists(id)) return null;
        string name = ExeIndex.Items.FirstOrDefault(e => e.Path.Equals(id, StringComparison.OrdinalIgnoreCase))?.Name
                      ?? Path.GetFileNameWithoutExtension(id);
        return new AppEntry(name, id) { Alias = Path.GetFileNameWithoutExtension(id) };
    }

    public static void Launch(AppEntry app, bool admin = false)
    {
        if (admin)
        {
            try
            {
                Process.Start(new ProcessStartInfo(app.ShellPath) { UseShellExecute = true, Verb = "runas" });
                return;
            }
            catch { /* отменили UAC или программа не умеет — запускаем обычно */ return; }
        }
        if (app.IsFile)
        {
            string? dir = Path.GetDirectoryName(FilePath(app) ?? app.Id);
            Process.Start(new ProcessStartInfo(app.Id) { UseShellExecute = true, WorkingDirectory = dir ?? "" });
            return;
        }
        Process.Start(new ProcessStartInfo(SystemExe.Explorer, "\"" + app.ShellPath + "\"") { UseShellExecute = false });
    }

    /// <summary>Файл программы на диске (для обычных программ), иначе null.</summary>
    public static string? FilePath(AppEntry app)
    {
        string id = app.Id;
        if (app.IsFile && id.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            return AppIdentity.ResolveShortcut(id) is { } t && File.Exists(t) ? t : null;
        if (id.StartsWith('{'))
        {
            int close = id.IndexOf('}');
            if (close > 0 && Guid.TryParse(id[1..close], out var g))
            {
                try
                {
                    string root = KnownFolder(g);
                    id = root + id[(close + 1)..];
                }
                catch { return null; }
            }
        }
        return File.Exists(id) ? id : null;
    }

    private static string KnownFolder(Guid id)
    {
        Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var path));
        return path;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out string path);
}
