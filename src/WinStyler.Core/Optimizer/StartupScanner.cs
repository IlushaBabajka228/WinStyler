using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using WinStyler.Core.Icons;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>
/// Автозагрузка: ключи Run, папки «Автозагрузка» и задачи приложений Store.
/// Выключаем так же, как Диспетчер задач: сама запись остаётся, меняется только отметка «разрешено / запрещено»
/// (раздел StartupApproved, у Store-приложений — State), поэтому включить обратно можно всегда.
/// </summary>
public static class StartupScanner
{
    private static string SourceName(StartupMarks.Source s) => s.Id switch
    {
        "HKCU" => L.T("Реестр, для вас"),
        "User" => L.T("Папка «Автозагрузка»"),
        "Common" => L.T("Папка «Автозагрузка», для всех пользователей"),
        _ => L.T("Реестр, для всех пользователей"),
    };

    private static string Folder(StartupMarks.Source s) => Environment.GetFolderPath(s.Id == "User" ? Environment.SpecialFolder.Startup : Environment.SpecialFolder.CommonStartup);

    // ---------- Чтение ----------

    public static List<StartupItem> Read(IReadOnlyDictionary<string, (string Name, string Publisher, string Icon)> storeApps)
    {
        var result = new List<StartupItem>();
        foreach (var s in StartupMarks.Sources)
        {
            if (s.IsFolder)
            {
                if (!Directory.Exists(Folder(s))) continue;
                foreach (var f in Directory.GetFiles(Folder(s)))
                {
                    if (Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    string target = f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? AppIconSource.LinkTarget(f) ?? "" : f;
                    result.Add(Make(s, Path.GetFileName(f), target.Length > 0 ? target : f, target, f));
                }
                continue;
            }
            using var hive = StartupMarks.Hive(s.Machine);
            using var key = hive.OpenSubKey(s.Place);
            if (key == null) continue;
            foreach (var name in key.GetValueNames())
            {
                if (name.Length == 0 || key.GetValue(name)?.ToString() is not { Length: > 0 } command) continue;
                result.Add(Make(s, name, command, CommandRunner.Split(command).File, null));
            }
        }
        ReadStore(result, storeApps);
        return result.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static StartupItem Make(StartupMarks.Source s, string key, string command, string file, string? shortcut)
    {
        string id = s.Id + "|" + key;
        file = FindFile(file);
        bool exists = file.Length > 0 && File.Exists(file);
        string publisher = "", product = "";
        if (exists)
        {
            try
            {
                var v = FileVersionInfo.GetVersionInfo(file);
                publisher = v.CompanyName?.Trim() ?? "";
                product = (v.FileDescription ?? v.ProductName ?? "").Trim();
            }
            catch { /* файл без сведений */ }
        }
        // «GoogleChromeAutoLaunch_2A7E…» человеку ни о чём не говорит — берём название из файла.
        string name = shortcut != null ? Path.GetFileNameWithoutExtension(key) : key.Contains("AutoLaunch", StringComparison.OrdinalIgnoreCase) && product.Length > 0 ? product : key.Trim();
        return new StartupItem
        {
            Id = id, Name = name, Command = command, FilePath = file, IconPath = shortcut ?? (exists ? file : ""), Publisher = publisher,
            Source = SourceName(s), Enabled = StartupMarks.IsOn(id, StartupMarks.ReadRaw(id)), NeedsAdmin = s.Machine, Locked = StartupMarks.LockReason(id), FileMissing = !exists && file.Contains('\\'),
        };
    }

    private static string FindFile(string file)
    {
        if (file.Length == 0 || file.Contains('\\')) return file;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try { string full = Path.Combine(dir, file); if (File.Exists(full)) return full; }
            catch (ArgumentException) { /* мусор в PATH */ }
        }
        return file;
    }

    private static void ReadStore(List<StartupItem> result, IReadOnlyDictionary<string, (string Name, string Publisher, string Icon)> apps)
    {
        using var root = Registry.CurrentUser.OpenSubKey(StartupMarks.StoreTasks);
        if (root == null) return;
        foreach (var family in root.GetSubKeyNames())
        {
            if (!apps.TryGetValue(family, out var app)) continue; // приложение уже удалено, запись осталась
            using var p = root.OpenSubKey(family);
            if (p == null) continue;
            foreach (var task in p.GetSubKeyNames())
            {
                using var t = p.OpenSubKey(task);
                if (t?.GetValue("State") is not int state) continue;
                string id = $"Store|{family}|{task}";
                bool several = p.GetSubKeyNames().Count(n => { using var x = p.OpenSubKey(n); return x?.GetValue("State") is int; }) > 1;
                result.Add(new StartupItem
                {
                    Id = id, Name = several ? $"{app.Name} — {task}" : app.Name, Command = family, IconPath = app.Icon, Publisher = app.Publisher,
                    Source = L.T("Приложение из Microsoft Store"), Enabled = state is 2 or 4,
                    Locked = state is 3 or 4 ? L.T("Задано организацией") : "",
                });
            }
        }
    }
}
