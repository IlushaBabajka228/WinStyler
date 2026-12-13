using System.IO;

namespace WinStyler.Core.Archives;

/// <summary>
/// Пути внутри архивов. Папка внутри архива записывается как продолжение пути к нему:
/// <c>C:\Загрузки\Отчёты.zip\2026\Май</c> — поэтому история, «вверх» и строка пути работают как с папками.
/// </summary>
public static class ArchivePath
{
    private static readonly string[] Extensions =
    {
        ".zip", ".7z", ".rar", ".tar", ".tgz", ".tbz2", ".txz", ".tzst", ".tar.gz", ".tar.bz2", ".tar.xz", ".tar.zst",
    };

    /// <summary>По имени это архив, который мы умеем открывать.</summary>
    public static bool IsArchiveName(string path) => Extensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    public static bool IsZipName(string path) => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>Имя архива без расширения: «фото.tar.gz» → «фото».</summary>
    public static string Stem(string path)
    {
        string name = Path.GetFileName(path.TrimEnd('\\'));
        string? ext = Extensions.Where(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase)).MaxBy(e => e.Length);
        string stem = ext == null ? name : name[..^ext.Length];
        return stem.TrimEnd(' ', '.').Length == 0 ? "archive" : stem.TrimEnd(' ', '.');
    }

    /// <summary>
    /// Разобрать путь на файл архива и путь внутри него ("" — корень архива).
    /// false — это обычный путь на диске (в том числе папка с именем «что-то.zip»).
    /// </summary>
    public static bool TrySplit(string path, out string file, out string inner)
    {
        file = inner = "";
        if (path.Length < 4 || path.StartsWith("::")) return false;
        for (int i = path.IndexOf('\\', 1); ; i = path.IndexOf('\\', i + 1))
        {
            string head = i < 0 ? path : path[..i];
            if (IsArchiveName(head) && File.Exists(head))
            {
                file = head;
                inner = i < 0 ? "" : path[(i + 1)..].Trim('\\');
                return true;
            }
            if (i < 0) return false;
        }
    }

    /// <summary>Этот путь — архив или что-то внутри него.</summary>
    public static bool IsInArchive(string path) => TrySplit(path, out _, out _);

    public static string Combine(string file, string inner) => inner.Length == 0 ? file : file + "\\" + inner;

    /// <summary>Родительская папка внутри архива ("" — корень).</summary>
    public static string Parent(string inner)
    {
        int i = inner.LastIndexOf('\\');
        return i < 0 ? "" : inner[..i];
    }

    public static string NameOf(string inner) => inner[(inner.LastIndexOf('\\') + 1)..];

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Имя из архива → безопасный относительный путь для Windows. Именам в архиве верить нельзя:
    /// «..\..\Windows\evil.dll», «C:\evil.exe», «\\server\x» и «file.txt:stream» отбрасываем (null),
    /// а просто непривычные для Windows (с «?», «CON», точкой на конце) — подправляем.
    /// </summary>
    public static string? Sanitize(string name)
    {
        name = name.Replace('/', '\\');
        if (name.StartsWith('\\')) return null;                                        // абсолютный или сетевой путь
        if (name.Length >= 2 && name[1] == ':' && char.IsAsciiLetter(name[0])) return null; // C:\…
        var parts = new List<string>();
        foreach (var raw in name.Split('\\'))
        {
            if (raw.Length == 0 || raw == ".") continue;
            if (raw.Trim(' ') == "..") return null;
            var chars = raw.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
                if (chars[i] < 32 || chars[i] is ':' or '*' or '?' or '"' or '<' or '>' or '|') chars[i] = '_';
            string part = new string(chars);
            string trimmed = part.TrimEnd(' ', '.'); // Windows молча отрезает точки и пробелы в конце — делаем это явно
            if (trimmed.Length == 0) trimmed = "_";
            string device = trimmed.Split('.')[0].TrimEnd(' ');
            if (Reserved.Contains(device)) trimmed = "_" + trimmed;
            parts.Add(trimmed);
        }
        // Тысячи вложенных папок в одном имени — не архив, а попытка «подвесить» программу.
        if (parts.Count is 0 or > 250) return null;
        string result = string.Join('\\', parts);
        return result.Length > 8000 ? null : result;
    }

    /// <summary>Полный путь назначения; исключение, если он вышел бы за пределы папки распаковки.</summary>
    public static string SafeDestination(string targetDir, string relative)
    {
        string root = Path.GetFullPath(targetDir).TrimEnd('\\') + "\\";
        string full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new ArchiveException(Localization.L.F("Опасный путь в архиве: «{0}».", relative));
        return full;
    }
}
