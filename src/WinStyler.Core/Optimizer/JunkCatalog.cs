using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>
/// Что можно чистить. Общий список для окна «Очистка диска» и раздела «Очистка» оптимизатора.
/// Занятые файлы (их держит открытая программа) пропускаются. Документов, обновлений Windows и системных библиотек здесь нет.
/// </summary>
public static class JunkCatalog
{
    public sealed class Category
    {
        public required string Id { get; init; }
        public required string Title { get; init; }
        public required string Hint { get; init; }
        public required string Glyph { get; init; }
        public required string Color { get; init; }
        /// <summary>Отмечено сразу.</summary>
        public bool Default { get; init; }
        /// <summary>Нужны права администратора.</summary>
        public bool Admin { get; init; }
        /// <summary>Сколько освободится; null — без прав администратора не посчитать.</summary>
        public required Func<CancellationToken, long?> Measure { get; init; }
        /// <summary>Удалить; возвращает, сколько освободилось.</summary>
        public required Func<CancellationToken, long> Clean { get; init; }
    }

    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static string ProgramData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    private static string WinDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    private static readonly Lazy<Category[]> _all = new(Build);
    public static IReadOnlyList<Category> All => _all.Value;
    public static Category? Find(string id) => All.FirstOrDefault(c => c.Id == id);

    private static Category User(string id, string title, string hint, string glyph, string color, bool on, Func<IEnumerable<string>> paths, TimeSpan? olderThan = null) => new()
    {
        Id = id, Title = title, Hint = hint, Glyph = glyph, Color = color, Default = on,
        Measure = ct => Size(paths(), ct, olderThan),
        Clean = ct => Delete(paths(), ct, olderThan),
    };

    private static Category[] Build() => new[]
    {
        User("temp", L.T("Временные файлы"), L.T("Папка Temp: всё, что старше 6 часов"), "\uE81C", "#0A84FF", true, () => new[] { Path.GetTempPath() }, TimeSpan.FromHours(6)),
        new Category
        {
            Id = "recycle", Title = L.T("Корзина"), Hint = L.T("Удалённые файлы — восстановить их будет нельзя"), Glyph = "\uE74D", Color = "#8E8E93", Default = true,
            Measure = _ => RecycleBinSize(),
            Clean = _ =>
            {
                long size = RecycleBinSize();
                if (size == 0) return 0;
                SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4 /* без вопросов, без прогресса, без звука */);
                return Math.Max(0, size - RecycleBinSize());
            },
        },
        User("browsers", L.T("Кэш браузеров"), L.T("Chrome, Edge, Яндекс, Opera, Brave, Firefox. Пароли и вкладки не трогаются"), "\uE774", "#FF9F0A", true, BrowserCaches),
        User("apps", L.T("Кэш программ"), L.T("Discord, Steam, Teams, VS Code, pip и другие"), "\uE7B8", "#BF5AF2", true, AppCaches),
        // Spotify хранит в той же папке и скачанную для офлайна музыку — по умолчанию не трогаем.
        User("spotify", L.T("Кэш Spotify"), L.T("Вместе со скачанной музыкой — её придётся скачать заново"), "\uEC4F", "#30D158", false, () => new[] { Path.Combine(Local, @"Spotify\Data") }),
        User("reports", L.T("Отчёты об ошибках"), L.T("Дампы падений программ и отчёты Windows"), "\uE7BA", "#FF3B30", true, ErrorReports),
        User("installers", L.T("Остатки установщиков"), L.T("Распакованные установочные файлы, которые программы не убрали за собой"), "\uE896", "#64D2FF", true, InstallerLeftovers, TimeSpan.FromDays(1)),
        User("thumbs", L.T("Кэш миниатюр"), L.T("Превью картинок в Проводнике — пересоздадутся сами"), "\uE8B9", "#34C759", false, ThumbCaches),
        User("shaders", L.T("Кэш шейдеров"), L.T("DirectX и видеокарта. После очистки игры первый раз могут подтормаживать"), "\uE7FC", "#5E5CE6", false, ShaderCaches),
        new Category
        {
            Id = "system-temp", Title = L.T("Временные файлы Windows"), Hint = L.T("Папка Windows\\Temp: всё, что старше суток"), Glyph = "\uE81C", Color = "#30B0C7", Admin = true,
            Measure = ct => SystemJunk.Measure(SystemJunk.Temp, ct), Clean = ct => SystemJunk.Clean(SystemJunk.Temp, ct),
        },
        new Category
        {
            Id = "system-logs", Title = L.T("Старые журналы Windows"), Hint = L.T("Архивы журнала обновлений старше недели и дампы синих экранов старше месяца"), Glyph = "\uE9F9", Color = "#AC8E68", Admin = true,
            Measure = ct => SystemJunk.Measure(SystemJunk.Logs, ct), Clean = ct => SystemJunk.Clean(SystemJunk.Logs, ct),
        },
    };

    private static IEnumerable<string> BrowserCaches()
    {
        string[] chromium =
        {
            @"Google\Chrome\User Data", @"Microsoft\Edge\User Data", @"Yandex\YandexBrowser\User Data",
            @"BraveSoftware\Brave-Browser\User Data", @"Vivaldi\User Data", @"Chromium\User Data",
        };
        foreach (var rel in chromium)
        {
            string root = Path.Combine(Local, rel);
            foreach (var profile in SafeDirs(root))
                foreach (var c in new[] { "Cache", "Code Cache", "GPUCache", @"Service Worker\CacheStorage", "DawnCache", "DawnGraphiteCache" })
                    yield return Path.Combine(profile, c);
            yield return Path.Combine(root, "ShaderCache");
            yield return Path.Combine(root, "GrShaderCache");
        }
        foreach (var opera in new[] { @"Opera Software\Opera Stable", @"Opera Software\Opera GX Stable" })
            foreach (var c in new[] { "Cache", "Code Cache", "GPUCache" })
            {
                yield return Path.Combine(Local, opera, c);
                yield return Path.Combine(Roaming, opera, c);
            }
        foreach (var profile in SafeDirs(Path.Combine(Local, @"Mozilla\Firefox\Profiles")))
            yield return Path.Combine(profile, "cache2");
    }

    private static IEnumerable<string> AppCaches()
    {
        foreach (var app in new[] { "discord", "discordptb", "discordcanary", "Slack", @"Microsoft\Teams", "Code", "Figma", "Notion", "obsidian" })
            foreach (var c in new[] { "Cache", "Code Cache", "GPUCache" })
                yield return Path.Combine(Roaming, app, c);
        yield return Path.Combine(Local, @"Steam\htmlcache");
        yield return Path.Combine(Local, @"pip\cache");
        yield return Path.Combine(Local, @"Microsoft\Windows\INetCache");
        yield return Path.Combine(Local, @"Packages\Microsoft.WindowsStore_8wekyb3d8bbwe\LocalCache");
    }

    private static IEnumerable<string> ErrorReports()
    {
        yield return Path.Combine(Local, "CrashDumps");
        yield return Path.Combine(Local, @"Microsoft\Windows\WER");
        yield return Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportArchive");
        yield return Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportQueue");
    }

    private static IEnumerable<string> InstallerLeftovers()
    {
        yield return Path.Combine(Local, "SquirrelTemp");
        yield return Path.Combine(Local, "Downloaded Installations");
    }

    private static IEnumerable<string> ThumbCaches()
    {
        string dir = Path.Combine(Local, @"Microsoft\Windows\Explorer");
        try { return Directory.Exists(dir) ? Directory.GetFiles(dir, "thumbcache_*.db") : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    private static IEnumerable<string> ShaderCaches()
    {
        yield return Path.Combine(Local, "D3DSCache");
        yield return Path.Combine(Local, @"NVIDIA\DXCache");
        yield return Path.Combine(Local, @"NVIDIA\GLCache");
        yield return Path.Combine(Local, @"AMD\DxCache");
        yield return Path.Combine(Local, @"AMD\DxcCache");
        yield return Path.Combine(Local, @"AMD\VkCache");
        yield return Path.Combine(Local, @"Intel\ShaderCache");
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    // ---------- Подсчёт и удаление ----------

    private static readonly EnumerationOptions Deep = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
    };

    private static DateTime Limit(TimeSpan? olderThan) => olderThan is { } age ? DateTime.Now - age : DateTime.MaxValue;

    /// <summary>Сколько занимают файлы (путь может быть и папкой, и файлом). Считаем только то, что потом и удалим.</summary>
    public static long Size(IEnumerable<string> paths, CancellationToken ct, TimeSpan? olderThan = null)
    {
        long total = 0;
        var limit = Limit(olderThan);
        foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (File.Exists(p))
                {
                    var one = new FileInfo(p);
                    if (one.LastWriteTime <= limit) total += one.Length;
                    continue;
                }
                if (!Directory.Exists(p)) continue;
                foreach (var f in new DirectoryInfo(p).EnumerateFiles("*", Deep))
                {
                    ct.ThrowIfCancellationRequested();
                    try { if (f.LastWriteTime <= limit) total += f.Length; } catch (IOException) { /* файл только что исчез */ }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { /* нет доступа */ }
        }
        return total;
    }

    /// <summary>Удалить содержимое (саму папку оставляем). Занятые файлы пропускаем. Возвращает, сколько удалили.</summary>
    public static long Delete(IEnumerable<string> paths, CancellationToken ct, TimeSpan? olderThan = null)
    {
        long freed = 0;
        var limit = Limit(olderThan);
        foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (ct.IsCancellationRequested) return freed;
            try
            {
                if (File.Exists(p))
                {
                    freed += TryDelete(new FileInfo(p), limit);
                    continue;
                }
                if (!Directory.Exists(p)) continue;
                var root = new DirectoryInfo(p);
                foreach (var f in root.EnumerateFiles("*", Deep))
                {
                    if (ct.IsCancellationRequested) return freed;
                    freed += TryDelete(f, limit);
                }
                // Пустые подпапки — тоже прочь (снизу вверх). Свежие не трогаем: их могла только что создать программа.
                foreach (var d in root.EnumerateDirectories("*", Deep).OrderByDescending(d => d.FullName.Length).ToList())
                {
                    try { if (d.LastWriteTime <= limit && !d.EnumerateFileSystemInfos().Any()) d.Delete(); } catch { /* занята */ }
                }
            }
            catch { /* нет доступа */ }
        }
        return freed;
    }

    private static long TryDelete(FileInfo f, DateTime limit)
    {
        try
        {
            if (f.LastWriteTime > limit) return 0;
            long len = f.Length;
            if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly;
            f.Delete();
            return len;
        }
        catch { return 0; }
    }

    // ---------- Корзина ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? root, ref SHQUERYRBINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHEmptyRecycleBinW")]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);

    private static long RecycleBinSize()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBinW(null, ref info) == 0 ? info.i64Size : 0;
    }
}

/// <summary>
/// Очистка системных папок с правами администратора. В Windows\Temp может писать кто угодно, поэтому удалять «по пути» опасно:
/// подложенная ссылка увела бы удаление в чужую папку. Каждый файл сначала открываем, спрашиваем у Windows его настоящий путь
/// и удаляем именно открытый файл — только если он действительно лежит внутри разрешённой папки.
/// </summary>
public static class SystemJunk
{
    public sealed record Place(string Dir, string Mask, TimeSpan Age, bool Deep);

    private static string WinDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    public static readonly Place[] Temp = { new(Path.Combine(WinDir, "Temp"), "*", TimeSpan.FromDays(1), true) };
    public static readonly Place[] Logs =
    {
        new(Path.Combine(WinDir, @"Logs\CBS"), "CbsPersist_*", TimeSpan.FromDays(7), false),
        new(Path.Combine(WinDir, "Minidump"), "*.dmp", TimeSpan.FromDays(30), false),
        new(Path.Combine(WinDir, "LiveKernelReports"), "*.dmp", TimeSpan.FromDays(30), true),
    };

    private static IEnumerable<FileInfo> Files(Place p) => new DirectoryInfo(p.Dir).EnumerateFiles(p.Mask, new EnumerationOptions
    {
        RecurseSubdirectories = p.Deep, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
    });

    /// <summary>null — хотя бы одну папку без прав администратора не прочитать.</summary>
    public static long? Measure(Place[] places, CancellationToken ct)
    {
        long total = 0;
        foreach (var p in places)
        {
            if (!Directory.Exists(p.Dir)) continue;
            try { using var e = Directory.EnumerateFileSystemEntries(p.Dir).GetEnumerator(); e.MoveNext(); }
            catch (UnauthorizedAccessException) { return null; }
            foreach (var f in Files(p))
            {
                ct.ThrowIfCancellationRequested();
                try { if (f.LastWriteTime <= DateTime.Now - p.Age) total += f.Length; } catch (IOException) { /* исчез */ }
            }
        }
        return total;
    }

    public static long Clean(Place[] places, CancellationToken ct)
    {
        long freed = 0;
        foreach (var p in places)
        {
            if (!Directory.Exists(p.Dir)) continue;
            foreach (var f in Files(p))
            {
                if (ct.IsCancellationRequested) return freed;
                try
                {
                    if (f.LastWriteTime > DateTime.Now - p.Age) continue;
                    long size = f.Length;
                    if (DeleteInside(f.FullName, p.Dir)) freed += size;
                }
                catch (IOException) { /* исчез */ }
            }
        }
        return freed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder path, uint size, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle h, int kind, ref int info, int size);

    /// <summary>Удалить файл, только если он на самом деле лежит в root. Ссылки не раскрываем. Занятый файл — false.</summary>
    public static bool DeleteInside(string file, string root)
    {
        const uint delete = 0x00010000, openReparsePoint = 0x00200000;
        using var h = CreateFileW(file, delete, 7, IntPtr.Zero, 3 /* OPEN_EXISTING */, openReparsePoint, IntPtr.Zero);
        if (h.IsInvalid) return false;
        var sb = new StringBuilder(1024);
        uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
        if (n == 0 || n >= sb.Capacity) return false;
        if (!sb.ToString().StartsWith(@"\\?\" + Path.GetFullPath(root).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        int yes = 1;
        return SetFileInformationByHandle(h, 4 /* FileDispositionInfo */, ref yes, 4);
    }
}
