using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using WinStyler.Core.Interop;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Platform;

/// <summary>
/// Операции с файлами через Shell Windows: со стандартными окнами прогресса,
/// вопросами "заменить?" и возможностью отменить (Ctrl+Z в Проводнике).
/// </summary>
public static class FileOperations
{
    private const uint FO_MOVE = 1, FO_COPY = 2;
    private const ushort FOF_ALLOWUNDO = 0x40, FOF_RENAMEONCOLLISION = 0x8;

    /// <summary>Культура для дат и чисел — по языку интерфейса.</summary>
    public static CultureInfo Ru => L.Culture;

    /// <summary>Копировать в папку. Копия в ту же папку получает имя "… (2)".</summary>
    public static Task Copy(IEnumerable<string> files, string targetDir) => Run(FO_COPY, files, targetDir);

    public static Task Move(IEnumerable<string> files, string targetDir) => Run(FO_MOVE, files, targetDir);

    private static Task Run(uint func, IEnumerable<string> files, string targetDir)
    {
        var list = files.Where(f => !string.IsNullOrEmpty(f)).ToList();
        if (list.Count == 0) return Task.CompletedTask;

        // Копия в ту же папку — как "Дублировать" в macOS: новое имя вместо вопроса.
        bool sameFolder = list.All(f => string.Equals(Path.GetDirectoryName(f.TrimEnd('\\')), targetDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        if (func == FO_MOVE && sameFolder) return Task.CompletedTask;

        var op = new NativeMethods.SHFILEOPSTRUCT
        {
            wFunc = func,
            pFrom = string.Join("\0", list) + "\0",
            pTo = targetDir + "\0",
            fFlags = (ushort)(FOF_ALLOWUNDO | (sameFolder ? FOF_RENAMEONCOLLISION : 0)),
        };
        // Окно прогресса Shell блокирует поток, поэтому работаем в отдельном (STA — так надёжнее для Shell).
        return RunSta(() => NativeMethods.SHFileOperation(ref op));
    }

    public static Task RunSta(Action action)
    {
        var tcs = new TaskCompletionSource();
        var t = new Thread(() =>
        {
            try { action(); tcs.SetResult(); }
            catch (Exception ex) { tcs.SetException(ex); }
        }) { IsBackground = true, Name = "ShellFileOperation" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task;
    }

    /// <summary>Переименовать файл или папку. Возвращает новый путь.</summary>
    public static string Rename(string path, string newName)
    {
        string dir = Path.GetDirectoryName(path) ?? throw new IOException(L.T("Нельзя переименовать корень диска"));
        string dest = Path.Combine(dir, newName);
        if (string.Equals(path, dest, StringComparison.Ordinal)) return path;
        if (Directory.Exists(path))
        {
            // Смена только регистра букв: Windows не даёт сделать это одним шагом.
            if (string.Equals(path, dest, StringComparison.OrdinalIgnoreCase))
            {
                string tmp = dest + ".~ren" + Guid.NewGuid().ToString("N")[..6];
                Directory.Move(path, tmp);
                Directory.Move(tmp, dest);
            }
            else Directory.Move(path, dest);
        }
        else File.Move(path, dest);
        return dest;
    }

    /// <summary>Свободное имя в папке: "Новая папка", "Новая папка 2", …</summary>
    public static string UniqueName(string dir, string baseName, string ext = "")
    {
        string name = baseName + ext;
        for (int i = 2; File.Exists(Path.Combine(dir, name)) || Directory.Exists(Path.Combine(dir, name)); i++)
            name = $"{baseName} {i}{ext}";
        return name;
    }

    /// <summary>Стандартное окно "Свойства".</summary>
    /// <summary>Окно «Свойства»; page — название вкладки, которую открыть (например, «Доступ»).</summary>
    public static void ShowProperties(string path, string? page = null) => SHObjectProperties(IntPtr.Zero, 2 /* SHOP_FILEPATH */, path, page);

    /// <summary>Стандартное окно "Открыть с помощью".</summary>
    public static void OpenWith(string path)
    {
        try { Process.Start(new ProcessStartInfo(SystemExe.Rundll32, $"shell32.dll,OpenAs_RunDLL {path}") { UseShellExecute = false }); }
        catch { /* ignore */ }
    }

    /// <summary>Сравнение "как в Проводнике": файл2 раньше файл10.</summary>
    public static int CompareNatural(string a, string b) => StrCmpLogicalW(a, b);

    /// <summary>Размер как в macOS: десятичные единицы, "12 КБ", "3,4 МБ".</summary>
    public static string FormatSize(long bytes)
    {
        if (bytes < 0) return "—";
        if (bytes < 1000) return L.F("{0} байт", bytes);
        string[] units = { L.T("КБ"), L.T("МБ"), L.T("ГБ"), L.T("ТБ") };
        double v = bytes;
        int u = -1;
        do { v /= 1000; u++; } while (v >= 1000 && u < units.Length - 1);
        return (v < 10 && u > 0 ? v.ToString("0.#", Ru) : v.ToString("0", Ru)) + " " + units[u];
    }

    /// <summary>"Сегодня, 14:02", "Вчера, 09:10", "12 нояб. 2026 г., 10:00".</summary>
    public static string FormatDate(DateTime d)
    {
        if (d == default || d.Year < 1980) return "—";
        var today = DateTime.Today;
        if (d.Date == today) return L.F("Сегодня, {0:HH:mm}", d);
        if (d.Date == today.AddDays(-1)) return L.F("Вчера, {0:HH:mm}", d);
        return d.ToString(L.T("d MMM yyyy 'г.', HH:mm"), Ru);
    }

    /// <summary>"1 объект", "2 объекта", "5 объектов".</summary>
    public static string Plural(int n, string one, string few, string many)
    {
        // В английском всё просто: 1 item, 2 items. Слова уже переведены вызывающим кодом.
        if (!L.IsRussian) return $"{n} {(n == 1 ? one : many)}";
        int m100 = n % 100, m10 = n % 10;
        string w = m100 is >= 11 and <= 14 ? many : m10 == 1 ? one : m10 is >= 2 and <= 4 ? few : many;
        return $"{n} {w}";
    }

    private static readonly Dictionary<string, string> TypeNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Тип файла словами — так, как его называет Windows ("Документ Microsoft Word").</summary>
    public static string TypeName(string extension)
    {
        if (string.IsNullOrEmpty(extension)) return L.T("Файл");
        lock (TypeNames)
            if (TypeNames.TryGetValue(extension, out var cached)) return cached;

        string name = extension.TrimStart('.').ToUpperInvariant() + L.T("-файл");
        try
        {
            var info = new SHFILEINFO();
            if (SHGetFileInfo("x" + extension, 0x80 /* FILE_ATTRIBUTE_NORMAL */, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(),
                    0x400 /* SHGFI_TYPENAME */ | 0x10 /* SHGFI_USEFILEATTRIBUTES */) != IntPtr.Zero
                && !string.IsNullOrWhiteSpace(info.szTypeName))
                name = info.szTypeName;
        }
        catch { /* ignore */ }
        lock (TypeNames) TypeNames[extension] = name;
        return name;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SHObjectProperties(IntPtr hwnd, uint type, string name, string? page);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);
}
