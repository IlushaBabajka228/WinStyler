using Microsoft.Win32;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>
/// Отметки «разрешено / запрещено» для автозагрузки. Выключаем так же, как Диспетчер задач: сама запись остаётся,
/// меняется только отметка, поэтому включить обратно можно всегда.
/// </summary>
public static class StartupMarks
{
    private const string Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    internal const string StoreTasks = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\";

    /// <param name="Mark">Раздел StartupApproved с отметкой.</param>
    internal sealed record Source(string Id, bool Machine, string Place, string Mark)
    {
        public bool IsFolder => Id is "User" or "Common";
    }

    internal static readonly Source[] Sources =
    {
        new("HKCU", false, Run, "Run"),
        new("HKLM", true, Run, "Run"),
        new("HKLM32", true, Run32, "Run32"),
        new("User", false, "", "StartupFolder"),
        new("Common", true, "", "StartupFolder"),
    };

    internal static RegistryKey Hive(bool machine) => RegistryKey.OpenBaseKey(machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);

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

    /// <summary>Есть ли сама запись в общей автозагрузке. Отметки «впрок» помощник не ставит.</summary>
    public static bool Exists(string id)
    {
        if (Parse(id) is not { Run: { Machine: true } src } p) return false;
        if (src.IsFolder)
            return p.Key == System.IO.Path.GetFileName(p.Key) && System.IO.File.Exists(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), p.Key));
        using var hive = Hive(true);
        using var k = hive.OpenSubKey(src.Place);
        return k?.GetValue(p.Key) != null;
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
