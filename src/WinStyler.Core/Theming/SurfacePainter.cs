using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using WinStyler.Core.Settings;

namespace WinStyler.Core.Theming;

/// <summary>Готовый вид панели: нижний слой (цвет / градиент / картинка), слой поверх, стекло, рамка, цвет текста.</summary>
public sealed record SurfaceLook(
    Brush Base,
    Brush Overlay,
    bool Blur,
    Brush? BorderBrush,
    double BorderWidth,
    Color? TextColor,
    Color? GlowColor);

/// <summary>
/// Превращает <see cref="SurfaceStyle"/> в кисти. Одна логика на Dock, строку меню и Проводник,
/// поэтому все три выглядят согласованно.
/// </summary>
public static class SurfacePainter
{
    private static AppearanceSettings A => SettingsStore.Current.Appearance;

    /// <param name="tint">Цвет подложки темы (без прозрачности).</param>
    /// <param name="alpha">Прозрачность подложки, которую панель использует "как есть".</param>
    public static SurfaceLook Paint(SurfaceStyle s, Color tint, double alpha)
    {
        Brush baseBrush;
        Brush overlay = Brushes.Transparent;
        bool blur = A.Glass;
        Color? text = null;

        switch (s.Mode)
        {
            case SurfaceMode.Glass:
                // "Чистое стекло": подложка почти прозрачная, размытие включено всегда.
                baseBrush = Solid(WithAlpha(tint, Math.Min(alpha, 0.85) * 0.45));
                blur = true;
                break;

            case SurfaceMode.Transparent:
                // Просто прозрачная подложка без размытия — сквозь панель видно всё как есть.
                baseBrush = Solid(WithAlpha(tint, 1 - Math.Clamp(s.Transparency, 0, 1)));
                blur = false;
                break;

            case SurfaceMode.Solid:
            {
                var c = Parse(s.Color1, tint);
                baseBrush = Solid(WithAlpha(c, s.Opacity));
                blur = A.Glass && s.Opacity < 0.99;
                text = ContrastText(Blend(c, tint, s.Opacity));
                break;
            }

            case SurfaceMode.Gradient:
            {
                var c1 = Parse(s.Color1, tint);
                var c2 = Parse(s.Color2, tint);
                baseBrush = Gradient(WithAlpha(c1, s.Opacity), WithAlpha(c2, s.Opacity), s.GradientAngle);
                blur = A.Glass && s.Opacity < 0.99;
                text = ContrastText(Blend(Mix(c1, c2), tint, s.Opacity));
                break;
            }

            case SurfaceMode.Image:
            case SurfaceMode.Wallpaper:
            {
                string? path = s.Mode == SurfaceMode.Wallpaper ? WallpaperPath() : s.ImagePath;
                var bmp = path == null ? null : LoadImage(path, s.ImageBlur);
                if (bmp == null) goto default;
                var ib = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill, Opacity = Math.Clamp(s.ImageOpacity, 0, 1) };
                ib.Freeze();
                baseBrush = ib;
                overlay = Solid(WithAlpha(tint, s.Tint));
                if (AverageColor(path) is Color avg)
                    text = ContrastText(Blend(Blend(avg, tint, s.ImageOpacity), tint, 1 - s.Tint));
                break;
            }

            default:
                baseBrush = Solid(WithAlpha(tint, alpha));
                break;
        }

        Brush? border = null;
        double width = -1;
        switch (s.Border)
        {
            case BorderMode.None:
                border = Brushes.Transparent;
                width = 0;
                break;
            case BorderMode.Accent:
                border = Solid(ThemeManager.Accent);
                width = Math.Max(0.5, s.BorderWidth);
                break;
            case BorderMode.Custom:
                border = Solid(Parse(s.BorderColor, Colors.White));
                width = Math.Max(0.5, s.BorderWidth);
                break;
        }

        // Цвет текста: авто — по контрасту с фоном, либо явно выбранный.
        text = s.TextMode switch
        {
            TextMode.Light => Color.FromRgb(0xF5, 0xF5, 0xF7),
            TextMode.Dark => Color.FromRgb(0x1C, 0x1C, 0x1E),
            TextMode.Custom => Parse(s.TextColor, Colors.White),
            _ => text,
        };

        Color? glow = s.Glow
            ? s.Border == BorderMode.Custom ? Parse(s.BorderColor, ThemeManager.Accent)
            : s.Mode is SurfaceMode.Solid or SurfaceMode.Gradient ? Parse(s.Color1, ThemeManager.Accent)
            : ThemeManager.Accent
            : null;

        return new SurfaceLook(baseBrush, overlay, blur, border, width, text, glow);
    }

    /// <summary>Цвет a поверх b с непрозрачностью k.</summary>
    public static Color Blend(Color a, Color b, double k)
    {
        k = Math.Clamp(k, 0, 1);
        return Color.FromRgb((byte)(a.R * k + b.R * (1 - k)), (byte)(a.G * k + b.G * (1 - k)), (byte)(a.B * k + b.B * (1 - k)));
    }

    /// <summary>Применить "свой" цвет текста к окну (через локальные ресурсы) или вернуть цвета темы.</summary>
    public static void ApplyText(FrameworkElement root, Color? text)
    {
        foreach (var key in new[] { "Glass.Text", "Glass.SubText", "Glass.Hover", "Glass.Active", "Glass.TextInverse", "Glass.Separator" })
            root.Resources.Remove(key);
        if (text is not Color t) return;
        bool light = Luminance(t) > 0.5;
        root.Resources["Glass.Text"] = Solid(t);
        root.Resources["Glass.SubText"] = Solid(WithAlpha(t, 0.65));
        root.Resources["Glass.Hover"] = Solid(light ? Color.FromArgb(0x26, 255, 255, 255) : Color.FromArgb(0x16, 0, 0, 0));
        root.Resources["Glass.Active"] = Solid(light ? Color.FromArgb(0x38, 255, 255, 255) : Color.FromArgb(0x26, 0, 0, 0));
        root.Resources["Glass.TextInverse"] = Solid(light ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Color.FromRgb(0xF5, 0xF5, 0xF7));
        root.Resources["Glass.Separator"] = Solid(WithAlpha(t, 0.2));
    }

    /// <summary>Шрифт, размер и жирность текста панели (наследуются всеми надписями внутри).</summary>
    public static void ApplyFont(System.Windows.Controls.Control root, SurfaceStyle s, double baseSize)
    {
        if (string.IsNullOrWhiteSpace(s.FontFamily)) root.SetResourceReference(System.Windows.Controls.Control.FontFamilyProperty, "UiFont");
        else root.FontFamily = new FontFamily(s.FontFamily + ", Segoe UI");
        root.FontSize = Math.Round(baseSize * Math.Clamp(s.FontScale, 0.8, 1.4), 1);
        root.FontWeight = s.FontWeight switch
        {
            "Medium" => FontWeights.Medium,
            "SemiBold" => FontWeights.SemiBold,
            "Bold" => FontWeights.Bold,
            _ => FontWeights.Normal,
        };
    }

    /// <summary>
    /// Палитра обычного окна (Проводник) под фон: светлый фон — тёмный текст и светлые подложки, и наоборот.
    /// null — убрать свои цвета и вернуть цвета темы.
    /// </summary>
    public static void ApplyWindowPalette(FrameworkElement root, bool? light, Color? text)
    {
        string[] keys = { "Theme.Text", "Theme.SubText", "Theme.Separator", "Theme.Hover", "Theme.Field", "Theme.SidebarSelected",
            "Theme.IconSelection", "Theme.RowAlt", "Theme.SelectionInactive", "Theme.TitleBorder", "Theme.SliderTrack", "Theme.ControlBg" };
        foreach (var k in keys) root.Resources.Remove(k);
        if (light is not bool l) return;
        void Set(string k, string hex) => root.Resources[k] = Solid((Color)ColorConverter.ConvertFromString(hex));
        Set("Theme.Text", l ? "#1C1C1E" : "#EDEDED");
        Set("Theme.SubText", l ? "#6E6E73" : "#8E8E93");
        Set("Theme.Separator", l ? "#E5E5EA" : "#3A3A3D");
        Set("Theme.Hover", l ? "#0F000000" : "#18FFFFFF");
        Set("Theme.Field", l ? "#0D000000" : "#14FFFFFF");
        Set("Theme.SidebarSelected", l ? "#1C000000" : "#2AFFFFFF");
        Set("Theme.IconSelection", l ? "#17000000" : "#2EFFFFFF");
        Set("Theme.RowAlt", l ? "#08000000" : "#0AFFFFFF");
        Set("Theme.SelectionInactive", l ? "#DCDCDE" : "#464649");
        Set("Theme.TitleBorder", l ? "#0F000000" : "#0FFFFFFF");
        Set("Theme.SliderTrack", l ? "#D5D5DA" : "#3E3E42");
        Set("Theme.ControlBg", l ? "#E3E3E8" : "#3A3A3E");
        if (text is Color t)
        {
            root.Resources["Theme.Text"] = Solid(t);
            root.Resources["Theme.SubText"] = Solid(WithAlpha(t, 0.62));
        }
    }

    // ----- Кисти -----

    public static LinearGradientBrush Gradient(Color c1, Color c2, double angle)
    {
        double rad = angle * Math.PI / 180;
        double dx = Math.Cos(rad) / 2, dy = Math.Sin(rad) / 2;
        var b = new LinearGradientBrush(c1, c2, new Point(0.5 - dx, 0.5 - dy), new Point(0.5 + dx, 0.5 + dy));
        b.Freeze();
        return b;
    }

    private static SolidColorBrush Solid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static Color Parse(string? hex, Color fallback)
    {
        try { return string.IsNullOrWhiteSpace(hex) ? fallback : (Color)ColorConverter.ConvertFromString(hex.Trim()); }
        catch { return fallback; }
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)Math.Round(Math.Clamp(a, 0, 1) * 255), c.R, c.G, c.B);

    private static Color Mix(Color a, Color b) => Color.FromRgb((byte)((a.R + b.R) / 2), (byte)((a.G + b.G) / 2), (byte)((a.B + b.B) / 2));

    public static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    /// <summary>Белый или тёмный текст — что лучше читается на этом цвете.</summary>
    private static Color ContrastText(Color bg) =>
        Luminance(bg) > 0.6 ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Color.FromRgb(0xF5, 0xF5, 0xF7);

    // ----- Картинки -----

    private static readonly Dictionary<string, BitmapSource> _cache = new();

    /// <summary>Загрузить картинку (уменьшенную) и размыть её. Результат кешируется.</summary>
    public static BitmapSource? LoadImage(string path, double blur)
    {
        try
        {
            if (!File.Exists(path)) return null;
            blur = Math.Clamp(blur, 0, 1);
            string key = $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}|{Math.Round(blur * 20)}";
            if (_cache.TryGetValue(key, out var hit)) return hit;

            var bytes = File.ReadAllBytes(path);
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            img.DecodePixelWidth = blur > 0.02 ? 720 : 1920;
            img.StreamSource = new MemoryStream(bytes);
            img.EndInit();
            img.Freeze();

            BitmapSource result = img;
            if (blur > 0.02)
            {
                int w = img.PixelWidth, h = img.PixelHeight;
                double r = blur * 60;
                // Рисуем картинку чуть больше холста — тогда края после размытия не становятся прозрачными.
                var canvas = new Canvas { Width = w, Height = h, ClipToBounds = true };
                var el = new Image
                {
                    Source = img, Stretch = Stretch.Fill, Width = w + r * 4, Height = h + r * 4,
                    Effect = new BlurEffect { Radius = r, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality },
                };
                Canvas.SetLeft(el, -r * 2);
                Canvas.SetTop(el, -r * 2);
                canvas.Children.Add(el);
                canvas.Measure(new Size(w, h));
                canvas.Arrange(new Rect(0, 0, w, h));
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(canvas);
                rtb.Freeze();
                result = rtb;
            }

            if (_cache.Count > 12) _cache.Clear();
            _cache[key] = result;
            return result;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Текущие обои рабочего стола.</summary>
    public static string? WallpaperPath()
    {
        try
        {
            string transcoded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Themes\TranscodedWallpaper");
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            if (key?.GetValue("WallPaper") is string p && File.Exists(p)) return p;
            return File.Exists(transcoded) ? transcoded : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Средний цвет картинки (например, обоев) — для "цвета как у обоев".</summary>
    public static Color? AverageColor(string? path)
    {
        if (path == null) return null;
        var bmp = LoadImage(path, 0);
        if (bmp == null) return null;
        try
        {
            var small = new TransformedBitmap(bmp, new ScaleTransform(16.0 / bmp.PixelWidth, 16.0 / bmp.PixelHeight));
            var conv = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            int w = conv.PixelWidth, h = conv.PixelHeight;
            var px = new byte[w * h * 4];
            conv.CopyPixels(px, w * 4, 0);
            long r = 0, g = 0, b = 0;
            for (int i = 0; i < px.Length; i += 4) { b += px[i]; g += px[i + 1]; r += px[i + 2]; }
            int n = w * h;
            return Color.FromRgb((byte)(r / n), (byte)(g / n), (byte)(b / n));
        }
        catch
        {
            return null;
        }
    }
}
