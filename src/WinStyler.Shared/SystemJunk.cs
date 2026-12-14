using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinStyler.Core.Optimizer;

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

    /// <summary>Папки группы очистки; null — это не системная группа.</summary>
    public static Place[]? Find(string id) => id switch { "system-temp" => Temp, "system-logs" => Logs, _ => null };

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
