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
    private const string Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private const string StoreTasks = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\";

    /// <param name="Mark">Раздел StartupApproved с отметкой.</param>
    private sealed record Source(string Id, bool Machine, string Place, string Mark)
    {
        public bool IsFolder => Id is "User" or "Common";
    }

    private static readonly Source[] Sources =
    {
        new("HKCU", false, Run, "Run"),
        new("HKLM", true, Run, "Run"),
        new("HKLM32", true, Run32, "Run32"),
        new("User", false, "", "StartupFolder"),
        new("Common", true, "", "StartupFolder"),
    };

    private static RegistryKey Hive(bool machine) => RegistryKey.OpenBaseKey(machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);

    private static string SourceName(Source s) => s.Id switch
    {
        "HKCU" => L.T("Реестр, для вас"),
        "User" => L.T("Папка «Автозагрузка»"),
        "Common" => L.T("Папка «Автозагрузка», для всех пользователей"),
        _ => L.T("Реестр, для всех пользователей"),
    };

    private static string Folder(Source s) => Environment.GetFolderPath(s.Id == "User" ? Environment.SpecialFolder.Startup : Environment.SpecialFolder.CommonStartup);

    // ---------- Чтение ----------

    public static List<StartupItem> Read(IReadOnlyDictionary<string, (string Name, string Publisher, string Icon)> storeApps)
    {
        var result = new List<StartupItem>();
        foreach (var s in Sources)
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
            using var hive = Hive(s.Machine);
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

    private static StartupItem Make(Source s, string key, string command, string file, string? shortcut)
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
            Source = SourceName(s), Enabled = IsOn(id, ReadRaw(id)), NeedsAdmin = s.Machine, Locked = LockReason(id), FileMissing = !exists && file.Contains('\\'),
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
        using var root = Registry.CurrentUser.OpenSubKey(StoreTasks);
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

    // ---------- Отметка «разрешено / запрещено» ----------

    /// <summary>Разобрать id. null — источник неизвестен или имя подозрительное.</summary>
    private static (Source? Run, string Key, string Family)? Parse(string id)
    {
        int bar = id.IndexOf('|');
        if (bar <= 0 || bar == id.Length - 1) return null;
        string src = id[..bar], key = id[(bar + 1)..];
        if (src == "Store")
        {
            int b = key.IndexOf('|');
            if (b <= 0 || b == key.Length - 1) return null;
            string family = key[..b], task = key[(b + 1)..];
            return AppRules.IsFamilyName(family) && !task.Contains('\\') ? (null, task, family) : null;
        }
        return Sources.FirstOrDefault(s => s.Id == src) is { } found ? (found, key, "") : null;
    }

    public static bool IsValidId(string id) => Parse(id) != null;

    public static bool NeedsAdmin(string id) => Parse(id)?.Run?.Machine == true;

    /// <summary>Значок Безопасности Windows выключать нельзя: через него приходят предупреждения о вирусах.</summary>
    public static string LockReason(string id) =>
        id.EndsWith("|SecurityHealth", StringComparison.OrdinalIgnoreCase) || id.EndsWith("|WindowsDefender", StringComparison.OrdinalIgnoreCase) ? L.T("Защита Windows") : "";

    /// <summary>Точное значение отметки: «raw:absent», «raw:0300…» или «raw:2» для Store.</summary>
    public static string ReadRaw(string id)
    {
        var (src, key, family) = Parse(id) ?? throw new ArgumentException("bad startup id");
        if (src == null)
        {
            using var t = Registry.CurrentUser.OpenSubKey(StoreTasks + family + "\\" + key);
            return "raw:" + (t?.GetValue("State") is int s ? s.ToString(System.Globalization.CultureInfo.InvariantCulture) : "absent");
        }
        using var hive = Hive(src.Machine);
        using var k = hive.OpenSubKey(Approved + src.Mark);
        return "raw:" + (k?.GetValue(key) is byte[] b ? Convert.ToHexString(b) : "absent");
    }

    /// <summary>Разрешён ли запуск. У Run нечётный первый байт — запрещено; нет отметки — разрешено.</summary>
    public static bool IsOn(string id, string raw)
    {
        string v = raw.StartsWith("raw:", StringComparison.Ordinal) ? raw[4..] : raw;
        if (id.StartsWith("Store|", StringComparison.Ordinal)) return v is "2" or "4" or "on";
        if (v is "absent" or "on") return true;
        return v.Length >= 2 && byte.TryParse(v[..2], System.Globalization.NumberStyles.HexNumber, null, out byte first) && (first & 1) == 0;
    }

    public static bool IsValidValue(string id, string value)
    {
        if (value is "on" or "off") return true;
        if (!value.StartsWith("raw:", StringComparison.Ordinal)) return false;
        string v = value[4..];
        if (id.StartsWith("Store|", StringComparison.Ordinal)) return v is "0" or "1" or "2";
        return v == "absent" || v.Length is >= 2 and <= 48 && v.Length % 2 == 0 && v.All(char.IsAsciiHexDigit);
    }

    public static void Write(string id, string value)
    {
        if (!IsValidValue(id, value)) throw new ArgumentException("bad startup value");
        var (src, key, family) = Parse(id) ?? throw new ArgumentException("bad startup id");
        if (src == null)
        {
            using var t = Registry.CurrentUser.OpenSubKey(StoreTasks + family + "\\" + key, writable: true)
                ?? throw new InvalidOperationException(L.T("Приложение больше не установлено"));
            t.SetValue("State", value switch { "on" => 2, "off" => 1, _ => value[4] - '0' }, RegistryValueKind.DWord);
            return;
        }
        using var hive = Hive(src.Machine);
        using var k = hive.CreateSubKey(Approved + src.Mark, writable: true);
        if (value == "raw:absent") { k.DeleteValue(key, throwOnMissingValue: false); return; }
        byte[] data;
        if (value.StartsWith("raw:", StringComparison.Ordinal)) data = Convert.FromHexString(value[4..]);
        else
        {
            data = new byte[12];
            data[0] = (byte)(value == "on" ? 2 : 3);
            // Диспетчер задач рядом с запретом хранит время, когда его поставили.
            if (value == "off") BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
        }
        k.SetValue(key, data, RegistryValueKind.Binary);
    }
}
