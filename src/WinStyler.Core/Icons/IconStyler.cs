using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using WinStyler.Core.Settings;

namespace WinStyler.Core.Icons;

/// <summary>
/// Превращает обычные иконки Windows в иконки в стиле macOS:
/// плитка-"сквиркл", светлый или тёмный вариант, мягкая тень (заранее отрисована,
/// чтобы не нагружать анимацию).
/// </summary>
public static class IconStyler
{
    private const int S = 256;
    private static readonly Rect TileRect = new(S * 0.07, S * 0.06, S * 0.86, S * 0.86);

    public static BitmapSource Style(BitmapSource raw, IconStyle style, bool dark)
    {
        if (style == IconStyle.Windows) return WithShadow(Normalize(raw), small: true);
        return WithShadow(MacTile(raw, dark), small: false);
    }

    /// <summary>Где на картинке рисунок и какой он.</summary>
    private readonly record struct Shape(Int32Rect Box, double Fill, double Squareness, bool IsTile);

    private static BitmapSource ToPbgra(BitmapSource raw) =>
        raw.Format == PixelFormats.Pbgra32 ? raw : new FormatConvertedBitmap(raw, PixelFormats.Pbgra32, null, 0);

    private static Shape? Measure(byte[] px, int w, int h)
    {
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
        if (maxX < 0) return null;
        var box = new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
        double fill = opaque / (double)(box.Width * box.Height);
        double squareness = Math.Min(box.Width, box.Height) / (double)Math.Max(box.Width, box.Height);
        return new Shape(box, fill, squareness, fill > 0.86 && squareness > 0.92 && SolidToEdges(px, w, box));
    }

    /// <summary>
    /// Готовая плитка — непрозрачна вдоль всех четырёх сторон (кроме скруглённых углов).
    /// Просто плотный значок (Word, CrystalDiskInfo) у какой-то стороны прозрачен — его растягивать нельзя.
    /// </summary>
    private static bool SolidToEdges(byte[] px, int w, Int32Rect b)
    {
        int inset = Math.Max(1, b.Width / 48);
        bool Side(Func<int, int> alphaAt, int len)
        {
            int ok = 0, n = 0;
            for (int t = len / 5; t < len * 4 / 5; t++, n++)
                if (alphaAt(t) > 200) ok++;
            return n > 0 && ok >= n * 0.95;
        }
        int A(int x, int y) => px[(y * w + x) * 4 + 3];
        return Side(t => A(b.X + t, b.Y + inset), b.Width)
            && Side(t => A(b.X + t, b.Y + b.Height - 1 - inset), b.Width)
            && Side(t => A(b.X + inset, b.Y + t), b.Height)
            && Side(t => A(b.X + b.Width - 1 - inset, b.Y + t), b.Height);
    }

    /// <summary>
    /// Размер рисунка «на глаз»: одинаковая площадь, а не одинаковая длинная сторона — иначе узкие
    /// значки (Калькулятор, Блокнот) выходят мельче круглых, а круглые — мельче квадратных.
    /// Плотные квадраты чуть уменьшаем: они кажутся крупнее.
    /// </summary>
    private static double OpticalScale(Shape shape, double target, double maxSide)
    {
        var b = shape.Box;
        // Площадь с поправкой на заполненность (корень — чтобы «дырявые» значки не раздувало).
        double area = b.Width * (double)b.Height * Math.Sqrt(Math.Clamp(shape.Fill, 0.3, 1));
        double scale = target / Math.Sqrt(area);
        if (shape.Fill > 0.85 && shape.Squareness > 0.9) scale *= 0.95;
        return Math.Min(scale, maxSide / Math.Max(b.Width, b.Height));
    }

    /// <summary>
    /// Стиль Windows: тот же значок, но без пустых полей вокруг и одного видимого размера с остальными.
    /// </summary>
    private static BitmapSource Normalize(BitmapSource raw)
    {
        var src = ToPbgra(raw);
        int w = src.PixelWidth, h = src.PixelHeight;
        var px = new byte[w * h * 4];
        src.CopyPixels(px, w * 4, 0);
        if (Measure(px, w, h) is not { } shape) return raw;

        double scale = OpticalScale(shape, S * 0.94, S);
        double dw = shape.Box.Width * scale, dh = shape.Box.Height * scale;
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        using (var dc = dv.RenderOpen())
            dc.DrawImage(new CroppedBitmap(src, shape.Box), new Rect((S - dw) / 2, (S - dh) / 2, dw, dh));
        return Render(dv);
    }

    /// <summary>Суперэллипс — форма иконок macOS (скруглённый квадрат с плавными углами).</summary>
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
                var p = new Point(
                    cx + Math.Sign(c) * Math.Pow(Math.Abs(c), 2 / n) * r.Width / 2,
                    cy + Math.Sign(s) * Math.Pow(Math.Abs(s), 2 / n) * r.Height / 2);
                if (i == 0) ctx.BeginFigure(p, true, true);
                else ctx.LineTo(p, true, false);
            }
        }
        g.Freeze();
        return g;
    }

    private static BitmapSource MacTile(BitmapSource raw, bool dark)
    {
        var src = ToPbgra(raw);
        int w = src.PixelWidth, h = src.PixelHeight;
        var px = new byte[w * h * 4];
        src.CopyPixels(px, w * 4, 0);
        var found = Measure(px, w, h);

        var shape = Squircle(TileRect);
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);

        using (var dc = dv.RenderOpen())
        {
            dc.PushClip(shape);
            if (found is not { } info)
            {
                dc.DrawRectangle(TileBrush(dark), null, TileRect);
            }
            else
            {
                var bbox = info.Box;
                BitmapSource cropped = new CroppedBitmap(src, bbox);

                if (info.IsTile)
                {
                    // Иконка уже плитка — растягиваем на всю форму (в тёмном стиле перекрашиваем фон).
                    if (dark) cropped = DarkenTile(cropped);
                    var r = TileRect;
                    r.Inflate(2, 2);
                    dc.DrawImage(cropped, r);
                }
                else
                {
                    // "Старая" иконка — кладём на плитку, как делает macOS.
                    dc.DrawRectangle(TileBrush(dark), null, TileRect);
                    double scale = OpticalScale(info, TileRect.Width * 0.64, TileRect.Width * 0.76);
                    double dw = bbox.Width * scale, dh = bbox.Height * scale;
                    double cx = TileRect.X + TileRect.Width / 2, cy = TileRect.Y + TileRect.Height / 2;
                    dc.DrawImage(cropped, new Rect(cx - dw / 2, cy - dh / 2, dw, dh));
                }
            }
            dc.Pop();
            dc.DrawGeometry(null, dark ? DarkEdge : LightEdge, shape);
        }
        return Render(dv);
    }

    /// <summary>
    /// Тёмный вариант плитки как в macOS: фон становится тёмным, а рисунок сохраняет цвет.
    /// Белые символы на цветном фоне перекрашиваются в цвет фона (как у тёмных иконок macOS).
    /// </summary>
    private static BitmapSource DarkenTile(BitmapSource tile)
    {
        BitmapSource src = tile.Format == PixelFormats.Pbgra32 ? tile : new FormatConvertedBitmap(tile, PixelFormats.Pbgra32, null, 0);
        int w = src.PixelWidth, h = src.PixelHeight;
        var px = new byte[w * h * 4];
        src.CopyPixels(px, w * 4, 0);

        // Цвет фона — средний цвет по краям плитки.
        double br = 0, bg = 0, bb = 0;
        long n = 0;
        int edge = Math.Max(2, (int)(w * 0.1));
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (x >= edge && x < w - edge && y >= edge && y < h - edge) continue;
            int i = (y * w + x) * 4;
            int a = px[i + 3];
            if (a < 200) continue;
            br += px[i + 2] * 255.0 / a;
            bg += px[i + 1] * 255.0 / a;
            bb += px[i] * 255.0 / a;
            n++;
        }
        if (n == 0) return tile;
        br /= n; bg /= n; bb /= n;
        double bgMax = Math.Max(br, Math.Max(bg, bb)), bgMin = Math.Min(br, Math.Min(bg, bb));
        double bgSat = bgMax <= 0 ? 0 : (bgMax - bgMin) / bgMax;

        // Цвет символа, если он был белым на цветном фоне: цвет фона, чуть светлее.
        double gr = br + (255 - br) * 0.15, gg = bg + (255 - bg) * 0.15, gb = bb + (255 - bb) * 0.15;

        var top = Color.FromRgb(0x3A, 0x3A, 0x3E);
        var bottom = Color.FromRgb(0x1C, 0x1C, 0x1E);

        for (int y = 0; y < h; y++)
        {
            double k = (double)y / Math.Max(1, h - 1);
            double dr = top.R + (bottom.R - top.R) * k;
            double dg = top.G + (bottom.G - top.G) * k;
            double db = top.B + (bottom.B - top.B) * k;

            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                int a = px[i + 3];
                if (a == 0) continue;
                double r = px[i + 2] * 255.0 / a, g = px[i + 1] * 255.0 / a, b = px[i] * 255.0 / a;

                double dist = Math.Sqrt((r - br) * (r - br) + (g - bg) * (g - bg) + (b - bb) * (b - bb));
                double t = Math.Clamp((dist - 28) / 60, 0, 1); // 0 — фон, 1 — рисунок

                double cr = r, cg = g, cb = b;
                double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                if (bgSat > 0.25 && min > 190 && max - min < 45) { cr = gr; cg = gg; cb = gb; }

                double orr = dr + (cr - dr) * t, og = dg + (cg - dg) * t, ob = db + (cb - db) * t;
                double af = a / 255.0;
                px[i + 2] = (byte)Math.Clamp(orr * af, 0, 255);
                px[i + 1] = (byte)Math.Clamp(og * af, 0, 255);
                px[i] = (byte)Math.Clamp(ob * af, 0, 255);
            }
        }

        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
        result.Freeze();
        return result;
    }

    private static Brush TileBrush(bool dark) => dark ? DarkTile : LightTile;

    private static readonly Brush LightTile = Freeze(new LinearGradientBrush(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xE6, 0xE6, 0xEB), 90));
    private static readonly Brush DarkTile = Freeze(new LinearGradientBrush(Color.FromRgb(0x3C, 0x3C, 0x40), Color.FromRgb(0x1E, 0x1E, 0x21), 90));
    private static readonly Pen LightEdge = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(38, 0, 0, 0)), 1.5));
    private static readonly Pen DarkEdge = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), 1.5));

    private static readonly Dictionary<string, BitmapSource> StartCache = new();

    /// <summary>Иконка кнопки "Пуск": в стиле Launchpad или логотип Windows.</summary>
    public static BitmapSource StartIcon(IconStyle style, bool dark)
    {
        string key = $"{style}|{dark}";
        if (StartCache.TryGetValue(key, out var cached)) return cached;

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            if (style == IconStyle.MacOS)
            {
                var shape = Squircle(TileRect);
                dc.DrawGeometry(dark
                        ? Freeze(new LinearGradientBrush(Color.FromRgb(0x48, 0x48, 0x4D), Color.FromRgb(0x24, 0x24, 0x28), 90))
                        : Freeze(new LinearGradientBrush(Color.FromRgb(0xF5, 0xF5, 0xF8), Color.FromRgb(0xD3, 0xD3, 0xDB), 90)),
                    dark ? DarkEdge : LightEdge, shape);

                string[] colors = { "#FF5F57", "#FEBC2E", "#28C840", "#0A84FF", "#BF5AF2", "#FF9F0A", "#64D2FF", "#FF375F", "#30D158" };
                double cell = 40, gap = 13, total = cell * 3 + gap * 2;
                double sx = TileRect.X + TileRect.Width / 2 - total / 2, sy = TileRect.Y + TileRect.Height / 2 - total / 2;
                for (int i = 0; i < 9; i++)
                {
                    var rect = new Rect(sx + i % 3 * (cell + gap), sy + i / 3 * (cell + gap), cell, cell);
                    dc.DrawRoundedRectangle(Freeze(new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]))), null, rect, 11, 11);
                }
            }
            else
            {
                var brush = Freeze(new LinearGradientBrush(Color.FromRgb(0x4C, 0xC2, 0xFF), Color.FromRgb(0x00, 0x67, 0xC0), 45));
                double cell = 88, gap = 8, start = S / 2.0 - (cell * 2 + gap) / 2;
                for (int row = 0; row < 2; row++)
                for (int col = 0; col < 2; col++)
                    dc.DrawRoundedRectangle(brush, null, new Rect(start + col * (cell + gap), start + row * (cell + gap), cell, cell), 6, 6);
            }
        }

        var bmp = WithShadow(Render(dv), small: style == IconStyle.Windows);
        StartCache[key] = bmp;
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

    /// <summary>Мягкая тень, отрисованная прямо в картинку.</summary>
    private static BitmapSource WithShadow(BitmapSource image, bool small)
    {
        var img = new Image
        {
            Source = image,
            Width = S,
            Height = S,
            Stretch = Stretch.Uniform,
            Effect = new DropShadowEffect
            {
                BlurRadius = small ? 8 : 14,
                ShadowDepth = small ? 2 : 4,
                Direction = 270,
                Opacity = small ? 0.25 : 0.3,
                Color = Colors.Black,
            },
        };
        if (small)
        {
            // Чтобы тень не обрезалась, чуть уменьшаем картинку.
            img.Width = img.Height = S * 0.9;
            img.Margin = new Thickness(S * 0.05);
        }
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        img.Measure(new Size(S, S));
        img.Arrange(new Rect(0, 0, S, S));
        return Render(img);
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
