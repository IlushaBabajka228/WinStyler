using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinStyler.Core.Platform;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Finder;

/// <summary>
/// Быстрые действия над файлами — то, ради чего в Проводнике Windows приходится ставить сторонние программы:
/// архивы с нормальной кириллицей, поворот и конвертация картинок, обои в один клик.
/// </summary>
public static class QuickActions
{
    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff",
    };

    public static bool IsImage(string path) => ImageExt.Contains(Path.GetExtension(path));
    public static bool IsZip(string path) => Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase);

    static QuickActions() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    // ----- Архивы -----

    /// <summary>Сжать в ZIP рядом с файлами. Одно имя — "Имя.zip", несколько — "Архив.zip".</summary>
    public static Task<string> Compress(IReadOnlyList<string> paths) => Task.Run(() =>
    {
        string dir = Path.GetDirectoryName(paths[0].TrimEnd('\\'))!;
        string baseName = paths.Count == 1 ? Path.GetFileNameWithoutExtension(paths[0].TrimEnd('\\')) : L.T("Архив");
        string zip = Path.Combine(dir, FileOperations.UniqueName(dir, baseName, ".zip"));

        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create, Encoding.UTF8);
        foreach (var p in paths)
        {
            if (File.Exists(p))
                archive.CreateEntryFromFile(p, Path.GetFileName(p), CompressionLevel.Optimal);
            else if (Directory.Exists(p))
            {
                string root = Path.GetFileName(p.TrimEnd('\\'));
                archive.CreateEntry(root + "/");
                foreach (var f in Directory.EnumerateFileSystemEntries(p, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }))
                {
                    string rel = root + "/" + Path.GetRelativePath(p, f).Replace('\\', '/');
                    if (Directory.Exists(f)) archive.CreateEntry(rel + "/");
                    else
                    {
                        try { archive.CreateEntryFromFile(f, rel, CompressionLevel.Optimal); }
                        catch { /* занятый системой файл пропускаем */ }
                    }
                }
            }
        }
        return zip;
    });

    /// <summary>
    /// Распаковать в папку рядом. Имена без флага UTF-8 читаем в кодировке 866 —
    /// так их пишет "Сжатая папка" Windows, и кириллица не превращается в кракозябры.
    /// </summary>
    public static Task<string> Extract(string zip) => Task.Run(() =>
    {
        string dir = Path.GetDirectoryName(zip)!;
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Read, Encoding.GetEncoding(866));

        // В архиве ровно одна папка верхнего уровня (и её ещё нет рядом) — распаковываем как есть, без лишней вложенности.
        var tops = archive.Entries.Select(e => e.FullName.Replace('\\', '/').Split('/')[0]).Distinct().ToList();
        bool single = tops.Count == 1 && tops[0].Length > 0
                      && archive.Entries.Any(e => e.FullName.Replace('\\', '/').StartsWith(tops[0] + "/"))
                      && !Directory.Exists(Path.Combine(dir, tops[0])) && !File.Exists(Path.Combine(dir, tops[0]));
        string target = single ? dir : Path.Combine(dir, FileOperations.UniqueName(dir, Path.GetFileNameWithoutExtension(zip)));
        Directory.CreateDirectory(target);

        string root = Path.GetFullPath(target).TrimEnd('\\') + "\\";
        foreach (var entry in archive.Entries)
        {
            string dest = Path.GetFullPath(Path.Combine(target, entry.FullName.Replace('/', '\\')));
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // защита от "..\" в архиве
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(dest);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            if (!File.Exists(dest)) entry.ExtractToFile(dest);
        }
        return single ? Path.Combine(dir, tops[0]) : target;
    });

    // ----- Картинки -----

    /// <summary>Повернуть картинку на 90° (по часовой или против) и сохранить в тот же файл.</summary>
    public static Task Rotate(string path, bool clockwise) => Task.Run(() =>
    {
        BitmapSource src = LoadFrozen(path);
        var rotated = new TransformedBitmap(src, new RotateTransform(clockwise ? 90 : -90));
        Save(rotated, path, Path.GetExtension(path));
    });

    /// <summary>Сохранить копию картинки в другом формате (".png" или ".jpg"). Возвращает путь к новому файлу.</summary>
    public static Task<string> Convert(string path, string ext) => Task.Run(() =>
    {
        BitmapSource src = LoadFrozen(path);
        string dir = Path.GetDirectoryName(path)!;
        string dest = Path.Combine(dir, FileOperations.UniqueName(dir, Path.GetFileNameWithoutExtension(path), ext));
        Save(src, dest, ext);
        return dest;
    });

    /// <summary>Размер картинки в пикселях, не декодируя её целиком.</summary>
    public static (int W, int H)? PixelSize(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            var f = dec.Frames[0];
            return (f.PixelWidth, f.PixelHeight);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource LoadFrozen(string path)
    {
        // Читаем в память целиком, чтобы файл не оставался открытым и его можно было перезаписать.
        var bytes = File.ReadAllBytes(path);
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        img.StreamSource = new MemoryStream(bytes);
        img.EndInit();
        img.Freeze();
        return img;
    }

    private static void Save(BitmapSource image, string path, string ext)
    {
        BitmapEncoder enc = ext.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = 92 },
            ".bmp" => new BmpBitmapEncoder(),
            ".gif" => new GifBitmapEncoder(),
            ".tif" or ".tiff" => new TiffBitmapEncoder(),
            _ => new PngBitmapEncoder(),
        };
        enc.Frames.Add(BitmapFrame.Create(image));
        string tmp = path + ".tmp";
        using (var fs = File.Create(tmp)) enc.Save(fs);
        File.Move(tmp, path, true);
    }

    /// <summary>Сделать картинку обоями рабочего стола.</summary>
    public static bool SetWallpaper(string path) =>
        SystemParametersInfo(0x0014 /* SPI_SETDESKWALLPAPER */, 0, path, 0x01 | 0x02 /* обновить ini и разослать */);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, string pvParam, uint winIni);

    // ----- Новый файл -----

    public static string NewTextFile(string dir)
    {
        string path = Path.Combine(dir, FileOperations.UniqueName(dir, L.T("Новый документ"), ".txt"));
        File.WriteAllText(path, "");
        return path;
    }
}
