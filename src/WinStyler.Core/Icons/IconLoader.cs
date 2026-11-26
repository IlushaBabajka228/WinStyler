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
        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            var iid = IID_IShellItemImageFactory;
            NativeMethods.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory);
            factory.GetImage(new NativeMethods.SIZE { cx = size, cy = size }, SIIGBF.IconOnly | SIIGBF.BiggerSizeOk, out hBitmap);
            return ToBitmapSource(hBitmap);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) NativeMethods.DeleteObject(hBitmap);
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
