using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinStyler.Dock.Models;

namespace WinStyler.Dock.Services;

/// <summary>Превращает обычные иконки Windows в плитки в стиле macOS.</summary>
internal static class IconStyler
{
    private const int S = 256;

    /// <summary>
    /// "Сквиркл" — суперэллипс, форма иконок macOS (скруглённый квадрат с плавными углами).
    /// </summary>
    public static Geometry Squircle(Rect r, double n = 5)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            const int steps = 200;
            double cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            for (int i = 0; i < steps; i++)
            {
                double t = 2 * Math.PI * i / steps;
                double c = Math.Cos(t), s = Math.Sin(t);
                double x = Math.Sign(c) * Math.Pow(Math.Abs(c), 2 / n);
                double y = Math.Sign(s) * Math.Pow(Math.Abs(s), 2 / n);
                var p = new Point(cx + x * r.Width / 2, cy + y * r.Height / 2);
                if (i == 0) ctx.BeginFigure(p, true, true);
                else ctx.LineTo(p, true, false);
            }
        }
        g.Freeze();
        return g;
    }

    private static readonly Rect TileRect = new(S * 0.05, S * 0.05, S * 0.9, S * 0.9);

    /// <summary>
    /// Если иконка уже квадратная и плотная (как у многих современных приложений) —
    /// просто обрезаем её по форме сквиркла. Иначе кладём её на светлую плитку,
    /// как macOS делает со "старыми" иконками.
    /// </summary>
    public static BitmapSource MacTile(BitmapSource raw)
    {
        BitmapSource src = raw.Format == PixelFormats.Pbgra32
            ? raw
            : new FormatConvertedBitmap(raw, PixelFormats.Pbgra32, null, 0);

        int w = src.PixelWidth, h = src.PixelHeight;
        var px = new byte[w * h * 4];
        src.CopyPixels(px, w * 4, 0);

        int minX = w, minY = h, maxX = -1, maxY = -1;
        long opaque = 0;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (px[(y * w + x) * 4 + 3] <= 40) continue;
            opaque++;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
        }

        var shape = Squircle(TileRect);
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);

        using (var dc = dv.RenderOpen())
        {
            dc.PushClip(shape);
            if (maxX < 0)
            {
                dc.DrawRectangle(TileBrush, null, TileRect);
            }
            else
            {
                var bbox = new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
                double fill = opaque / (double)(bbox.Width * bbox.Height);
                double squareness = Math.Min(bbox.Width, bbox.Height) / (double)Math.Max(bbox.Width, bbox.Height);
                var cropped = new CroppedBitmap(src, bbox);

                if (fill > 0.86 && squareness > 0.9)
                {
                    // Уже плитка — растягиваем на всю форму.
                    var r = TileRect;
                    r.Inflate(2, 2);
                    dc.DrawImage(cropped, r);
                }
                else
                {
                    dc.DrawRectangle(TileBrush, null, TileRect);
                    double box = TileRect.Width * 0.66;
                    double scale = box / Math.Max(bbox.Width, bbox.Height);
                    double dw = bbox.Width * scale, dh = bbox.Height * scale;
                    dc.DrawImage(cropped, new Rect(S / 2.0 - dw / 2, S / 2.0 - dh / 2, dw, dh));
                }
            }
            dc.Pop();
            dc.DrawGeometry(null, EdgePen, shape);
        }

        return Render(dv);
    }

    private static readonly Brush TileBrush = Freeze(new LinearGradientBrush(
        Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xE6, 0xE6, 0xEB), 90));

    private static readonly Pen EdgePen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(38, 0, 0, 0)), 1.5));

    private static readonly Dictionary<IconStyle, BitmapSource> StartCache = new();

    /// <summary>Иконка кнопки "Пуск": в стиле Launchpad или логотип Windows.</summary>
    public static BitmapSource StartIcon(IconStyle style)
    {
        if (StartCache.TryGetValue(style, out var cached)) return cached;

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            if (style == IconStyle.MacOS)
            {
                var shape = Squircle(TileRect);
                dc.DrawGeometry(Freeze(new LinearGradientBrush(
                    Color.FromRgb(0xF5, 0xF5, 0xF8), Color.FromRgb(0xD3, 0xD3, 0xDB), 90)), EdgePen, shape);

                string[] colors = { "#FF5F57", "#FEBC2E", "#28C840", "#0A84FF", "#BF5AF2", "#FF9F0A", "#64D2FF", "#FF375F", "#30D158" };
                double cell = 44, gap = 14, total = cell * 3 + gap * 2, start = S / 2.0 - total / 2;
                for (int i = 0; i < 9; i++)
                {
                    int row = i / 3, col = i % 3;
                    var rect = new Rect(start + col * (cell + gap), start + row * (cell + gap), cell, cell);
                    var color = (Color)ColorConverter.ConvertFromString(colors[i]);
                    dc.DrawRoundedRectangle(Freeze(new SolidColorBrush(color)), null, rect, 12, 12);
                }
            }
            else
            {
                var brush = Freeze(new LinearGradientBrush(
                    Color.FromRgb(0x4C, 0xC2, 0xFF), Color.FromRgb(0x00, 0x67, 0xC0), 45));
                double cell = 92, gap = 8, start = S / 2.0 - (cell * 2 + gap) / 2;
                for (int row = 0; row < 2; row++)
                for (int col = 0; col < 2; col++)
                    dc.DrawRoundedRectangle(brush, null,
                        new Rect(start + col * (cell + gap), start + row * (cell + gap), cell, cell), 6, 6);
            }
        }

        var bmp = Render(dv);
        StartCache[style] = bmp;
        return bmp;
    }

    /// <summary>Загружает свою картинку (PNG/ICO/JPG) для иконки.</summary>
    public static BitmapSource? LoadFile(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path);
            bmp.DecodePixelWidth = S;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource Render(Visual visual)
    {
        var rtb = new RenderTargetBitmap(S, S, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    private static T Freeze<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }
}
