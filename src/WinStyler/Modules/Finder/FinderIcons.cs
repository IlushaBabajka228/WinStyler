using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using WinStyler.Core.Icons;
using WinStyler.Core.Settings;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Finder;

/// <summary>Стандартные папки пользователя.</summary>
public static class Places
{
    /// <summary>Псевдопуть "Этот компьютер" — список дисков.</summary>
    public const string Computer = "::computer";

    /// <summary>Псевдопуть "Недавние" — файлы, которые недавно открывали.</summary>
    public const string Recent = "::recent";

    /// <summary>Псевдопуть "Корзина" — наша корзина вместо окна Проводника Windows.</summary>
    public const string Trash = "::trash";

    private const string TagPrefix = "::tag:";

    /// <summary>Псевдопапка со всеми файлами с этим цветным тегом.</summary>
    public static string TagPath(TagColor c) => TagPrefix + c;

    public static TagColor? TagOf(string path) =>
        path.StartsWith(TagPrefix) && Enum.TryParse<TagColor>(path[TagPrefix.Length..], out var c) ? c : null;

    /// <summary>Не настоящая папка: в неё нельзя ничего создать или вставить.</summary>
    public static bool IsVirtual(string path) => path.StartsWith("::");

    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    public static string Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    public static string Pictures => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
    public static string Music => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
    public static string Videos => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
    public static string Downloads => Known(new Guid("374DE290-123F-4565-9164-39C4925E467B")) ?? Path.Combine(Home, "Downloads");
    public static string? OneDrive => Environment.GetEnvironmentVariable("OneDrive") is { } p && Directory.Exists(p) ? p : null;

    public static string Resolve(string key) => key switch
    {
        "desktop" => Desktop,
        "downloads" => Downloads,
        "documents" => Documents,
        "computer" => Computer,
        "recent" => Recent,
        _ => Home,
    };

    /// <summary>Название папки для заголовка окна и боковой панели.</summary>
    public static string DisplayName(string path)
    {
        if (path == Computer) return L.T("Этот компьютер");
        if (path == Recent) return L.T("Недавние");
        if (path == Trash) return L.T("Корзина");
        if (TagOf(path) is { } tag) return TagStore.Name(tag);
        if (Same(path, Desktop)) return L.T("Рабочий стол");
        if (Same(path, Downloads)) return L.T("Загрузки");
        if (Same(path, Documents)) return L.T("Документы");
        if (Same(path, Pictures)) return L.T("Изображения");
        if (Same(path, Music)) return L.T("Музыка");
        if (Same(path, Videos)) return L.T("Видео");
        string trimmed = path.TrimEnd('\\');
        if (trimmed.Length <= 2) return DriveLabel(path);
        return Path.GetFileName(trimmed);
    }

    public static string DriveLabel(string root)
    {
        try
        {
            var d = new DriveInfo(root);
            string letter = d.Name.TrimEnd('\\');
            string label = d.IsReady && !string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.VolumeLabel
                : d.DriveType == DriveType.Removable ? L.T("USB-накопитель")
                : d.DriveType == DriveType.Network ? L.T("Сетевой диск")
                : d.DriveType == DriveType.CDRom ? L.T("Дисковод") : L.T("Локальный диск");
            return $"{label} ({letter})";
        }
        catch
        {
            return root;
        }
    }

    /// <summary>Значок (Segoe Fluent Icons) для стандартной папки или null.</summary>
    public static string? GlyphFor(string path)
    {
        if (IsVirtual(path)) return null;
        if (Same(path, Home)) return "";
        if (Same(path, Desktop)) return "";
        if (Same(path, Downloads)) return "";
        if (Same(path, Documents)) return "";
        if (Same(path, Pictures)) return "";
        if (Same(path, Music)) return "";
        if (Same(path, Videos)) return "";
        if (OneDrive is { } od && Same(path, od)) return "";
        if (Same(path, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)) ||
            Same(path, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86))) return "";
        return null;
    }

    public static bool Same(string a, string b) =>
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static string? Known(Guid id)
    {
        try { return SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) == 0 ? p : null; }
        catch { return null; }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out string path);
}

/// <summary>
/// Иконки для Проводника. Грузятся в фоновых потоках (самые свежие запросы — первыми,
/// поэтому при прокрутке сначала появляются иконки на экране) и кэшируются.
/// </summary>
public static class FinderIcons
{
    public const int LargePx = 160;
    public const int SmallPx = 48;

    private static IReadOnlySet<string> ThumbExt => IconLoader.ThumbnailExtensions;

    /// <summary>У этих файлов своя иконка у каждого (программы, ярлыки) — по расширению не кэшируем.</summary>
    private static readonly HashSet<string> OwnIconExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".lnk", ".url", ".cur", ".ani", ".msc", ".appref-ms", ".scr", ".cpl",
    };

    private sealed record Job(string Key, string Path, Func<string, ImageSource?> Load);

    private static readonly object Gate = new();
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, List<Action<ImageSource?>>> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<Job> Queue = new();
    private static readonly SemaphoreSlim Signal = new(0);
    private static bool _started;

    public static void Request(FileEntry e, bool large, Action<ImageSource?> done)
    {
        int px = large ? LargePx : SmallPx;
        bool mac = SettingsStore.Current.Appearance.IconStyle == IconStyle.MacOS;

        if (e.IsFolder && !e.IsDrive && mac)
        {
            done(FolderArt.For(Places.GlyphFor(e.Path)));
            return;
        }

        string ext = e.Extension;
        Job job;
        if (e.IsArchived)
            // Файла на диске нет: значок — по расширению (или обычной папки).
            job = e.IsFolder
                ? new Job($"folder|{px}", Path.GetTempPath(), p => IconLoader.Load(p, px))
                : new Job($"archived:{ext}|{px}", ext, x => IconLoader.Load(Sample(x), px));
        else if (e.IsDrive)
            job = new Job($"drive:{e.Path}|{px}", e.Path, p => IconLoader.Load(p, px));
        else if (e.IsFolder)
            job = Places.GlyphFor(e.Path) != null
                ? new Job($"{e.Path}|{px}", e.Path, p => IconLoader.Load(p, px))
                : new Job($"folder|{px}", e.Path, p => IconLoader.Load(p, px));
        // Картинки — миниатюрой и в списке: их значок часто «лист бумаги» с логотипом просмотрщика.
        else if (ThumbExt.Contains(ext) && (large || IconLoader.PictureExtensions.Contains(ext)))
            job = new Job($"thumb:{e.Path}|{e.Modified.Ticks}|{px}", e.Path, p => IconLoader.LoadThumbnail(p, px));
        else if (OwnIconExt.Contains(ext) || string.IsNullOrEmpty(ext))
            job = new Job($"{e.Path}|{px}", e.Path, p => IconLoader.Load(p, px));
        else
            job = new Job($"ext:{ext}|{px}", e.Path, p => IconLoader.Load(p, px));

        lock (Gate)
        {
            if (Cache.TryGetValue(job.Key, out var hit))
            {
                done(hit);
                return;
            }
            if (Pending.TryGetValue(job.Key, out var waiting))
            {
                waiting.Add(done);
                return;
            }
            Pending[job.Key] = new List<Action<ImageSource?>> { done };
            Queue.AddLast(job);
            EnsureWorkers();
        }
        Signal.Release();
    }

    /// <summary>Пустой файл с таким расширением — чтобы спросить у Windows значок для файла, которого нет на диске.</summary>
    private static string Sample(string ext)
    {
        string dir = Path.Combine(Path.GetTempPath(), "WinStyler", "Icons");
        string file = Path.Combine(dir, "file" + ext);
        if (!File.Exists(file))
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(file, Array.Empty<byte>());
        }
        return file;
    }

    /// <summary>Большая миниатюра для предпросмотра (в отдельном STA-потоке, без кэша).</summary>
    public static Task<ImageSource?> ThumbnailAsync(string path, int px)
    {
        var tcs = new TaskCompletionSource<ImageSource?>();
        var t = new Thread(() =>
        {
            try { tcs.SetResult(IconLoader.LoadThumbnail(path, px)); }
            catch { tcs.SetResult(null); }
        }) { IsBackground = true, Name = "FinderPreview" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task;
    }

    /// <summary>Сбросить кэш (сменился стиль иконок).</summary>
    public static void Clear()
    {
        lock (Gate) Cache.Clear();
    }

    private static void EnsureWorkers()
    {
        if (_started) return;
        _started = true;
        for (int i = 0; i < 3; i++)
        {
            var t = new Thread(Work) { IsBackground = true, Name = "FinderIcons" + i, Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA); // так требуют обработчики миниатюр Shell
            t.Start();
        }
    }

    private static void Work()
    {
        while (true)
        {
            Signal.Wait();
            Job? job;
            lock (Gate)
            {
                if (Queue.Count == 0) continue;
                job = Queue.Last!.Value; // самые свежие — первыми
                Queue.RemoveLast();
            }

            ImageSource? img = null;
            try { img = job.Load(job.Path); } catch { /* ignore */ }

            List<Action<ImageSource?>>? callbacks;
            lock (Gate)
            {
                // Миниатюры занимают много памяти — не даём кэшу расти бесконечно.
                if (Cache.Count > 4000)
                    foreach (var k in Cache.Keys.Where(k => k.StartsWith("thumb:")).ToList()) Cache.Remove(k);
                Cache[job.Key] = img;
                Pending.Remove(job.Key, out callbacks);
            }
            if (callbacks == null) continue;
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                foreach (var cb in callbacks) cb(img);
            });
        }
    }
}

/// <summary>Синие папки в стиле macOS, со значком для стандартных папок (Загрузки, Документы…).</summary>
public static class FolderArt
{
    private static readonly Dictionary<string, ImageSource> Cache = new();

    public static ImageSource For(string? glyph)
    {
        string key = glyph ?? "";
        if (Cache.TryGetValue(key, out var img)) return img;

        var g = new DrawingGroup();
        // Задняя стенка с "ушком"
        var back = Geometry.Parse("M4,15 Q4,11 8,11 L23,11 Q26,11 28,13.5 L30,16 L56,16 Q60,16 60,20 L60,51 Q60,55 56,55 L8,55 Q4,55 4,51 Z");
        g.Children.Add(new GeometryDrawing(Brush("#4BA3EA"), null, back));

        // Передняя стенка — светлее, с вертикальным градиентом
        var front = new RectangleGeometry(new Rect(4, 21, 56, 34), 4, 4);
        var grad = new LinearGradientBrush(Color("#A6D9FE"), Color("#71BDF7"), 90);
        grad.Freeze();
        g.Children.Add(new GeometryDrawing(grad, null, front));
        // Блик по верхнему краю
        g.Children.Add(new GeometryDrawing(null, new Pen(Brush("#B3FFFFFF"), 0.8), new LineGeometry(new Point(7, 21.6), new Point(57, 21.6))));

        if (glyph != null)
        {
            var text = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface((FontFamily)Application.Current.FindResource("IconFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                15, Brushes.Black, 1);
            var geo = text.BuildGeometry(new Point(32 - text.Width / 2, 38.5 - text.Height / 2));
            g.Children.Add(new GeometryDrawing(Brush("#B02F82D0"), null, geo));
        }
        // Фиксируем рамку 64×64, чтобы все папки были одного размера.
        g.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 64, 64))));
        g.Freeze();

        var image = new DrawingImage(g);
        image.Freeze();
        Cache[key] = image;
        return image;
    }

    private static Color Color(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush(Color(hex));
        b.Freeze();
        return b;
    }
}
