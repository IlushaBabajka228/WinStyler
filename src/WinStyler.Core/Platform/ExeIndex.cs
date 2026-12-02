using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace WinStyler.Core.Platform;

/// <summary>Программа, найденная прямо на диске (а не в меню «Пуск»).</summary>
public sealed record ExeEntry(string Name, string FileName, string Path);

/// <summary>
/// Все программы на компьютере, даже без ярлыка в «Пуске»: команды из PATH (cmd, regedit, services.msc),
/// App Paths реестра и exe из Program Files / AppData\Local\Programs / библиотек Steam.
/// Собирается в фоне, раз в 10 минут.
/// </summary>
public static class ExeIndex
{
    private static List<ExeEntry> _items = new();
    private static Dictionary<string, string> _commands = new(StringComparer.OrdinalIgnoreCase);
    private static DateTime _loadedAt;
    private static Task? _loading;

    public static IReadOnlyList<ExeEntry> Items => _items;

    public static Task RefreshAsync()
    {
        if (_loading is { IsCompleted: false }) return _loading;
        if (_items.Count > 0 && DateTime.Now - _loadedAt < TimeSpan.FromMinutes(10)) return Task.CompletedTask;
        return _loading = Task.Run(() =>
        {
            try
            {
                var commands = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var list = new List<ExeEntry>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                CollectAppPaths(commands);
                CollectPath(commands);
                foreach (var (name, path) in commands)
                {
                    // Внутренности программ из Microsoft Store запускать напрямую нельзя.
                    if (path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) continue;
                    if (seen.Add(path)) list.Add(new ExeEntry(System.IO.Path.GetFileNameWithoutExtension(path), System.IO.Path.GetFileNameWithoutExtension(path), path));
                }
                foreach (var e in CollectInstalled())
                    if (seen.Add(e.Path)) list.Add(e);
                _commands = commands;
                _items = list;
                _loadedAt = DateTime.Now;
            }
            catch { /* оставляем старый список */ }
        });
    }

    /// <summary>Файл команды по имени: "cmd" → C:\Windows\System32\cmd.exe. null — такой нет.</summary>
    public static string? Resolve(string command)
    {
        if (command.Length == 0) return null;
        string c = command.Trim('"');
        if (c.Length > 2 && c[1] == ':' && File.Exists(c)) return c;
        if (_commands.TryGetValue(c, out var p)) return p;
        if (!Path.HasExtension(c))
            foreach (var ext in new[] { ".exe", ".msc", ".cpl", ".bat", ".cmd" })
                if (_commands.TryGetValue(c + ext, out p)) return p;
        return null;
    }

    // ---------- Источники ----------

    private static void CollectAppPaths(Dictionary<string, string> into)
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        foreach (var sub in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths" })
        {
            try
            {
                using var key = root.OpenSubKey(sub);
                if (key == null) continue;
                foreach (var name in key.GetSubKeyNames())
                {
                    try
                    {
                        using var k = key.OpenSubKey(name);
                        string? path = (k?.GetValue(null) as string)?.Trim().Trim('"');
                        if (string.IsNullOrEmpty(path)) continue;
                        path = Environment.ExpandEnvironmentVariables(path);
                        if (!File.Exists(path)) continue;
                        into.TryAdd(name, path);
                        into.TryAdd(Path.GetFileNameWithoutExtension(name), path);
                    }
                    catch { /* ignore */ }
                }
            }
            catch { /* ignore */ }
        }
    }

    private static readonly string[] CommandExts = { ".exe", ".msc", ".cpl" };

    private static void CollectPath(Dictionary<string, string> into)
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        dirs.Insert(0, Environment.SystemDirectory);
        dirs.Insert(1, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in dirs)
        {
            string dir = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
            if (dir.Length == 0 || !done.Add(dir.TrimEnd('\\')) || !Directory.Exists(dir)) continue;
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    string ext = Path.GetExtension(f);
                    if (!CommandExts.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase))) continue;
                    string file = Path.GetFileName(f);
                    into.TryAdd(file, f);
                    into.TryAdd(Path.GetFileNameWithoutExtension(f), f);
                }
            }
            catch { /* нет доступа */ }
        }
    }

    // Служебные exe, которые человек не запускает сам.
    private static readonly string[] JunkExe =
    {
        "unins", "uninst", "setup", "install", "update", "updater", "crash", "report", "helper", "elevat", "repair",
        "diagnos", "telemetry", "redist", "vcredist", "vc_redist", "dxsetup", "squirrel", "createdump", "subprocess",
        "webengineprocess", "notification", "service", "svc", "daemon", "watchdog", "bootstrap",
        "msedgewebview", "cefsharp", "renderer", "register", "migrat", "cleanup", "crashpad", "broker", "werfault",
        "unitycrashhandler", "dumper", "eac_", "easyanticheat", "be_service", "battleye",
    };

    private static readonly string[] SkipDirs =
    {
        "windowsapps", "common files", "windows kits", "microsoft sdks", "reference assemblies", "dotnet", "windows defender",
        "windows nt", "windows mail", "windows media player", "windows photo viewer", "windows portable devices",
        "windows security", "windowspowershell", "internet explorer", "msbuild", "microsoft.net", "node_modules", "locales",
        "resources", "redist", "_commonredist", "commonredist", "directx", "installer", "drivers", "driver", "packages",
        "modules", "plugins", "lib", "libs", "bin64\\plugins", "jre", "jdk", "python", "site-packages", "cache", "temp",
        "uninstall", "updates", "update", "crashpad", "microsoft", "temp", "crashdumps", "squirrel", "swiftshader", "vulkan", "license", "licenses", "docs", "samples",
    };

    private static IEnumerable<ExeEntry> CollectInstalled()
    {
        var roots = new List<(string Dir, int Depth)>();
        void Add(string? dir, int depth)
        {
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) roots.Add((dir, depth));
        }
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Add(pf, 3);
        if (!pf86.Equals(pf, StringComparison.OrdinalIgnoreCase)) Add(pf86, 3);
        Add(Path.Combine(local, "Programs"), 3);
        // Discord, Telegram, Figma и т.п. ставятся прямо в AppData\Local или Roaming.
        Add(local, 2);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), 2);
        // Игры: библиотеки Steam (во всех местах, куда их поставили), Epic, GOG и папки "Games" на дисках.
        foreach (var lib in SteamLibraries()) Add(Path.Combine(lib, "steamapps", "common"), 3);
        foreach (var drive in SafeDrives())
        {
            foreach (var name in new[] { "Games", "Игры", "Epic Games", "GOG Games", "Program Files\\Epic Games", "SteamLibrary\\steamapps\\common", "Riot Games" })
                Add(Path.Combine(drive, name), 3);
        }

        var result = new List<ExeEntry>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (dir, depth) in roots) Walk(dir, depth, result, visited);
        return result;
    }

    private static IEnumerable<string> SafeDrives()
    {
        foreach (var d in DriveInfo.GetDrives())
        {
            bool ok;
            try { ok = d.DriveType == DriveType.Fixed && d.IsReady; } catch { ok = false; }
            if (ok) yield return d.RootDirectory.FullName;
        }
    }

    private static IEnumerable<string> SteamLibraries()
    {
        var libs = new List<string>();
        try
        {
            string? steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (steam == null) return libs;
            steam = steam.Replace('/', '\\');
            libs.Add(steam);
            string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (var line in File.ReadAllLines(vdf))
                {
                    var t = line.Trim();
                    if (!t.StartsWith("\"path\"", StringComparison.OrdinalIgnoreCase)) continue;
                    var parts = t.Split('"', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 3) libs.Add(parts[^1].Replace(@"\\", @"\"));
                }
        }
        catch { /* ignore */ }
        return libs.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static void Walk(string dir, int depth, List<ExeEntry> into, HashSet<string> visited)
    {
        if (depth < 0 || into.Count > 6000 || !visited.Add(dir)) return;
        string leaf = Path.GetFileName(dir).ToLowerInvariant();
        if (SkipDirs.Contains(leaf)) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.exe"))
            {
                string file = Path.GetFileNameWithoutExtension(f);
                string low = file.ToLowerInvariant();
                if (JunkExe.Any(low.Contains)) continue;
                into.Add(new ExeEntry(Describe(f, file), file, f));
            }
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                try
                {
                    // Точки повторной обработки (ссылки, OneDrive) — пропускаем, чтобы не ходить по кругу.
                    if ((File.GetAttributes(sub) & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
                }
                catch { continue; }
                Walk(sub, depth - 1, into, visited);
            }
        }
        catch { /* нет доступа */ }
    }

    /// <summary>Человеческое имя программы из её описания ("Adobe Photoshop 2024"), иначе — имя файла.</summary>
    private static string Describe(string path, string fallback)
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(path);
            string? d = v.FileDescription?.Trim();
            if (string.IsNullOrWhiteSpace(d) || d.Length > 60 || d.Contains("exe", StringComparison.OrdinalIgnoreCase)) d = v.ProductName?.Trim();
            if (!string.IsNullOrWhiteSpace(d) && d.Length <= 60) return d;
        }
        catch { /* ignore */ }
        return fallback;
    }
}
