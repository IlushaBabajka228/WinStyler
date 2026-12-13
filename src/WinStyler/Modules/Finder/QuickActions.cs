using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinStyler.Core.Platform;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Finder;

/// <summary>
/// Быстрые действия над файлами — то, ради чего в Проводнике Windows приходится ставить сторонние программы:
/// поворот и конвертация картинок, обои в один клик.
/// </summary>
public static class QuickActions
{
    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff",
    };

    public static bool IsImage(string path) => ImageExt.Contains(Path.GetExtension(path));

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
