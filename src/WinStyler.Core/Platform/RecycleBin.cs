using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace WinStyler.Core.Platform;

/// <summary>
/// Корзина без окна Проводника Windows: читаем её прямо с дисков.
/// На каждом диске в «X:\$Recycle.Bin\&lt;SID пользователя&gt;» лежат пары файлов:
/// «$IXXXXXX.ext» — сведения (откуда удалён, когда, размер) и «$RXXXXXX.ext» — сам файл или папка.
/// </summary>
public static class RecycleBin
{
    public sealed record Item(string DataPath, string InfoPath, string OriginalPath, DateTime Deleted, long Size, bool IsFolder)
    {
        public string Name => Path.GetFileName(OriginalPath.TrimEnd('\\'));
        public string OriginalFolder => Path.GetDirectoryName(OriginalPath.TrimEnd('\\')) ?? "";
    }

    private static string? _sid;
    private static string Sid => _sid ??= WindowsIdentity.GetCurrent().User?.Value ?? "";

    /// <summary>Папки корзины текущего пользователя на всех дисках.</summary>
    public static IEnumerable<string> Folders()
    {
        foreach (var d in DriveInfo.GetDrives())
        {
            string? dir = null;
            try
            {
                if (d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady)
                    dir = Path.Combine(d.RootDirectory.FullName, "$Recycle.Bin", Sid);
            }
            catch { /* ignore */ }
            if (dir != null && Directory.Exists(dir)) yield return dir;
        }
    }

    public static List<Item> Enumerate(CancellationToken ct = default)
    {
        var list = new List<Item>();
        foreach (var dir in Folders())
        {
            IEnumerable<string> infos;
            try { infos = Directory.EnumerateFiles(dir, "$I*").ToList(); }
            catch { continue; }
            foreach (var info in infos)
            {
                ct.ThrowIfCancellationRequested();
                var item = Parse(info);
                if (item != null) list.Add(item);
            }
        }
        return list;
    }

    /// <summary>Есть ли в корзине хоть что-то (для значка).</summary>
    public static bool IsEmpty() =>
        !Folders().Any(dir =>
        {
            try { return Directory.EnumerateFiles(dir, "$I*").Any(); }
            catch { return false; }
        });

    private static Item? Parse(string infoPath)
    {
        try
        {
            string name = Path.GetFileName(infoPath);
            string data = Path.Combine(Path.GetDirectoryName(infoPath)!, "$R" + name[2..]);
            bool isDir = Directory.Exists(data);
            if (!isDir && !File.Exists(data)) return null; // сведения остались, а файла уже нет

            byte[] b = File.ReadAllBytes(infoPath);
            if (b.Length < 24) return null;
            long version = BitConverter.ToInt64(b, 0);
            long size = BitConverter.ToInt64(b, 8);
            var deleted = DateTime.FromFileTime(BitConverter.ToInt64(b, 16));
            string original;
            if (version >= 2 && b.Length >= 28)
            {
                int chars = BitConverter.ToInt32(b, 24);
                original = Encoding.Unicode.GetString(b, 28, Math.Min(chars * 2, b.Length - 28));
            }
            else original = Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24)); // Windows Vista/7
            original = original.TrimEnd('\0');
            if (original.Length == 0) return null;
            return new Item(data, infoPath, original, deleted, size, isDir);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Найти запись корзины по пути «$R…».</summary>
    public static Item? FromDataPath(string dataPath)
    {
        string name = Path.GetFileName(dataPath.TrimEnd('\\'));
        if (!name.StartsWith("$R", StringComparison.OrdinalIgnoreCase)) return null;
        return Parse(Path.Combine(Path.GetDirectoryName(dataPath.TrimEnd('\\'))!, "$I" + name[2..]));
    }

    /// <summary>Вернуть на место. Если там уже есть файл с таким именем — «имя (2)». Возвращает новый путь.</summary>
    public static string Restore(Item item)
    {
        string folder = item.OriginalFolder;
        Directory.CreateDirectory(folder);
        string target = item.OriginalPath;
        if (File.Exists(target) || Directory.Exists(target))
        {
            string stem = item.IsFolder ? item.Name : Path.GetFileNameWithoutExtension(item.Name);
            string ext = item.IsFolder ? "" : Path.GetExtension(item.Name);
            for (int i = 2; File.Exists(target) || Directory.Exists(target); i++)
                target = Path.Combine(folder, $"{stem} ({i}){ext}");
        }
        if (item.IsFolder) Directory.Move(item.DataPath, target);
        else File.Move(item.DataPath, target);
        TryDelete(item.InfoPath);
        Changed();
        return target;
    }

    /// <summary>Удалить навсегда.</summary>
    public static void Delete(Item item)
    {
        if (item.IsFolder)
        {
            foreach (var f in Directory.EnumerateFiles(item.DataPath, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal); // иначе файлы «только для чтения» не удалятся
            Directory.Delete(item.DataPath, true);
        }
        else
        {
            File.SetAttributes(item.DataPath, FileAttributes.Normal);
            File.Delete(item.DataPath);
        }
        TryDelete(item.InfoPath);
        Changed();
    }

    /// <summary>Очистить корзину на всех дисках — без системного окна подтверждения.</summary>
    public static void Empty()
    {
        const uint SHERB_NOCONFIRMATION = 0x1, SHERB_NOPROGRESSUI = 0x2, SHERB_NOSOUND = 0x4;
        SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
        Changed();
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* ignore */ }
    }

    /// <summary>Обновить значок корзины (на рабочем столе, в Dock).</summary>
    private static void Changed()
    {
        try { SHUpdateRecycleBinIcon(); } catch { /* ignore */ }
        ItemsChanged?.Invoke();
    }

    /// <summary>Содержимое корзины изменилось через нас.</summary>
    public static event Action? ItemsChanged;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);
    [DllImport("shell32.dll")] private static extern void SHUpdateRecycleBinIcon();
}
