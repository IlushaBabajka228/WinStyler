using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinStyler.Core.Interop;

namespace WinStyler.Core.Icons;

/// <summary>Достаёт иконку файла/приложения в высоком разрешении через Shell API.</summary>
public static class IconLoader
{
    private static readonly Guid IID_IShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
    private static readonly Dictionary<string, BitmapSource?> SmallCache = new(StringComparer.OrdinalIgnoreCase);

    public static BitmapSource? Load(string path, int size = 256)
    {
        var icon = Load(path, size, SIIGBF.IconOnly | SIIGBF.BiggerSizeOk);
        // Программа из «Все приложения», а Windows дала плитку (значок на цветной плашке, Windows 10, Office)
        // или крошечный значок — берём настоящую картинку из пакета / иконку exe.
        if (size > 32 && AppIconSource.NeedsReplacement(path, icon, IsFramedSmallIcon)
            && AppIconSource.TryLoad(path, size, Load) is { } real && !AppIconSource.IsPlated(real) && !IsFramedSmallIcon(real))
            return real;
        // У старых программ и игр значок бывает только до 48 px. Крупнее Windows его не растягивает,
        // а рисует крошкой посреди пустого поля в полупрозрачной рамке — в Dock он выходил крошечным.
        // Тогда берём «родной» значок: его плавно увеличит тот, кто рисует.
        if (icon != null && size > 48 && IsFramedSmallIcon(icon)
            && Load(path, 48, SIIGBF.IconOnly | SIIGBF.BiggerSizeOk) is { } native && !IsFramedSmallIcon(native))
            return native;
        return icon;
    }

    /// <summary>
    /// Маленький значок посреди большого пустого поля в тонкой рамке (так Windows показывает значок,
    /// у которого нет нужного размера).
    /// </summary>
    public static bool IsFramedSmallIcon(BitmapSource bmp)
    {
        int w = bmp.PixelWidth, h = bmp.PixelHeight;
        if (w < 64 || h < 64 || bmp.Format != PixelFormats.Pbgra32) return false;
        var px = new byte[w * h * 4];
        bmp.CopyPixels(px, w * 4, 0);
        int A(int x, int y) => px[(y * w + x) * 4 + 3];

        // Рамка: полупрозрачная линия у самого края по всем четырём сторонам.
        int ring = Math.Max(3, w / 64);
        bool Side(Func<int, int, int> alphaAt, int len)
        {
            int hits = 0, n = 0;
            for (int t = len / 5; t < len * 4 / 5; t++)
            {
                n++;
                int best = 0;
                for (int d = 0; d < ring; d++) best = Math.Max(best, alphaAt(t, d));
                if (best > 0 && best < 160) hits++;
            }
            return hits >= n * 0.9;
        }
        if (!Side((t, d) => A(t, d), w) || !Side((t, d) => A(t, h - 1 - d), w)
            || !Side((t, d) => A(d, t), h) || !Side((t, d) => A(w - 1 - d, t), h)) return false;

        // Внутри рамки — рисунок не больше половины поля.
        int m = ring + 2, minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = m; y < h - m; y++)
        for (int x = m; x < w - m; x++)
        {
            if (A(x, y) <= 40) continue;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }
        return maxX >= 0 && maxX - minX < w / 2 && maxY - minY < h / 2;
    }

    /// <summary>Миниатюра содержимого (картинка, кадр видео, страница PDF), а если её нет — иконка.</summary>
    public static BitmapSource? LoadThumbnail(string path, int size) => Load(path, size, SIIGBF.BiggerSizeOk);

    /// <summary>Только миниатюра содержимого; null, если Windows её не умеет строить.</summary>
    public static BitmapSource? TryLoadThumbnail(string path, int size) => Load(path, size, SIIGBF.ThumbnailOnly | SIIGBF.BiggerSizeOk);

    /// <summary>
    /// Типы файлов, у которых вместо значка лучше показывать миниатюру содержимого.
    /// Значок картинки часто — «лист бумаги» с логотипом программы-просмотрщика (например, «Фотографий»),
    /// а миниатюра сразу показывает, что в файле.
    /// </summary>
    public static readonly IReadOnlySet<string> ThumbnailExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jfif", ".png", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".heic", ".heif", ".avif", ".ico",
        ".mp4", ".mov", ".mkv", ".avi", ".wmv", ".webm", ".m4v", ".pdf", ".psd", ".svg",
    };

    /// <summary>Картинки — их миниатюра узнаваема даже размером со значок.</summary>
    public static readonly IReadOnlySet<string> PictureExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jfif", ".png", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".heic", ".heif", ".avif",
    };

    public static bool IsPicture(string path) => PictureExtensions.Contains(System.IO.Path.GetExtension(path));

    private static BitmapSource? Load(string path, int size, SIIGBF flags)
    {
        // Значок, который ещё никто не спрашивал, Windows иногда готовит в фоне и отвечает «пока нет» (E_PENDING).
        // Это не отказ: подождём чуть-чуть, иначе вместо значка запомнится пустое место.
        for (int attempt = 0; ; attempt++)
        {
            var icon = Load(path, size, flags, out bool pending);
            if (!pending || attempt == 10) return icon;
            Thread.Sleep(30);
        }
    }

    private static BitmapSource? Load(string path, int size, SIIGBF flags, out bool pending)
    {
        pending = false;
        IntPtr hBitmap = IntPtr.Zero;
        IShellItemImageFactory? factory = null;
        try
        {
            var iid = IID_IShellItemImageFactory;
            NativeMethods.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);
            factory.GetImage(new NativeMethods.SIZE { cx = size, cy = size }, flags, out hBitmap);
            return ToBitmapSource(hBitmap);
        }
        catch (Exception ex)
        {
            pending = ex.HResult == unchecked((int)0x8000000A);
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) NativeMethods.DeleteObject(hBitmap);
            // Проводник может запросить тысячи иконок — освобождаем COM-объекты сразу, не дожидаясь сборщика мусора.
            if (factory != null) Marshal.ReleaseComObject(factory);
        }
    }

    /// <summary>Маленькая иконка для списков (кэшируется).</summary>
    public static BitmapSource? LoadSmall(string path)
    {
        if (SmallCache.TryGetValue(path, out var cached)) return cached;
        var icon = Load(path, 48);
        SmallCache[path] = icon;
        return icon;
    }

    private static BitmapSource? ToBitmapSource(IntPtr hBitmap)
    {
        if (NativeMethods.GetObject(hBitmap, Marshal.SizeOf<NativeMethods.BITMAP>(), out var bm) == 0) return null;

        int w = bm.bmWidth, h = bm.bmHeight;
        var info = new NativeMethods.BITMAPINFO { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var pixels = new byte[w * h * 4];
        IntPtr hdc = NativeMethods.GetDC(IntPtr.Zero);
        try
        {
            if (NativeMethods.GetDIBits(hdc, hBitmap, 0, (uint)h, pixels, ref info, 0) == 0) return null;
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, hdc);
        }

        bool hasAlpha = false;
        for (int i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != 0) { hasAlpha = true; break; }
        if (!hasAlpha)
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
        bmp.Freeze();
        return bmp;
    }
}
