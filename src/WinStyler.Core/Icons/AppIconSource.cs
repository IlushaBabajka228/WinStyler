using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using WinStyler.Core.Interop;

namespace WinStyler.Core.Icons;

/// <summary>
/// Настоящая картинка программы из shell:AppsFolder, когда Windows отдаёт «плитку».
/// В Windows 10 (и у части программ в 11) значок приложения из Microsoft Store рисуется на цветной плашке
/// (маленький значок посреди синего / серого квадрата), а у Office с VisualElementsManifest — плиткой
/// с крошечным логотипом или иконкой малого размера, которую потом растягивают (размыто).
/// Тогда берём картинку сами: у Store-приложения — из его пакета (вариант без плашки),
/// у обычной программы — иконку exe, на который указывает ярлык.
/// </summary>
public static class AppIconSource
{
    private const string Prefix = @"shell:AppsFolder\";

    public static bool IsAppsFolder(string path) => path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Лучшая картинка для программы из AppsFolder или null (тогда остаётся то, что дала Windows).</summary>
    public static BitmapSource? TryLoad(string path, int size, Func<string, int, BitmapSource?> loadFile)
    {
        if (!IsAppsFolder(path)) return null;
        string id = path[Prefix.Length..];
        try
        {
            if (id.Contains('!')) return FromPackage(id, size);
            var target = LinkTarget(path);
            if (target != null) return loadFile(target, size);
        }
        catch { /* нет пакета / манифеста — оставим значок Windows */ }
        return null;
    }

    /// <summary>
    /// Сама программа Office (Word, Excel, PowerPoint…), у которой Windows рисует плитку вместо значка:
    /// рядом с exe лежит «имя.VisualElementsManifest.xml», а ID — вида Microsoft.Office.WINWORD.EXE.15.
    /// В Windows 10 такая плитка — значок на цветной плашке или растянутый маленький логотип.
    /// Ярлыки-«дополнения» с тем же exe (OneNote Memory Preview и т.п.) не трогаем: у них своя картинка.
    /// </summary>
    public static bool IsTileApp(string path)
    {
        if (!IsAppsFolder(path) || path.Contains('!')) return false;
        try
        {
            var target = LinkTarget(path);
            return target != null
                && path.Contains(Path.GetFileName(target), StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.ChangeExtension(target, ".VisualElementsManifest.xml"));
        }
        catch { return false; }
    }

    /// <summary>
    /// Нужна ли своя картинка вместо той, что дала Windows (<paramref name="shell"/>).
    /// Store-приложение — если дали плитку на плашке или крошечный значок (картинка из пакета «родная»).
    /// Обычная программа — только плитка на плашке или программа Office: у остальных ярлыков бывает
    /// своя иконка, отличная от иконки exe (иначе гаечный ключ со стрелкой стал бы просто ключом).
    /// </summary>
    public static bool NeedsReplacement(string path, BitmapSource? shell, Func<BitmapSource, bool> isFramedSmall)
    {
        if (!IsAppsFolder(path)) return false;
        if (path.Contains('!')) return shell == null || IsPlated(shell) || isFramedSmall(shell);
        return (shell != null && IsPlated(shell)) || IsTileApp(path);
    }

    // ----- Store-приложение: картинка из пакета -----

    private static readonly Dictionary<string, string?> PackageRoots = new(StringComparer.OrdinalIgnoreCase);

    private static BitmapSource? FromPackage(string aumid, int size)
    {
        int bang = aumid.IndexOf('!');
        string family = aumid[..bang], appId = aumid[(bang + 1)..];
        var root = PackageRoot(family);
        if (root == null) return null;
        var manifest = Path.Combine(root, "AppxManifest.xml");
        if (!File.Exists(manifest)) return null;

        var doc = XDocument.Load(manifest);
        var app = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Application"
            && string.Equals((string?)e.Attribute("Id"), appId, StringComparison.OrdinalIgnoreCase));
        var visual = app?.Elements().FirstOrDefault(e => e.Name.LocalName == "VisualElements");
        if (visual == null) return null;
        foreach (var attr in new[] { "Square44x44Logo", "Square150x150Logo", "Logo" })
        {
            var logo = (string?)visual.Attribute(attr);
            if (string.IsNullOrEmpty(logo)) continue;
            var file = BestAsset(root, logo, size);
            if (file != null && LoadPng(file) is { } bmp && bmp.PixelWidth >= Math.Min(size, 64)) return bmp;
        }
        return null;
    }

    private static string? PackageRoot(string family)
    {
        lock (PackageRoots)
            if (PackageRoots.TryGetValue(family, out var cached)) return cached;
        string? root = null;
        try
        {
            var pm = new Windows.Management.Deployment.PackageManager();
            var pkg = pm.FindPackagesForUser(string.Empty, family).FirstOrDefault();
            root = pkg?.InstalledLocation?.Path;
        }
        catch { /* нет доступа к списку пакетов */ }
        lock (PackageRoots) PackageRoots[family] = root;
        return root;
    }

    /// <summary>
    /// Файл картинки с нужными «квалификаторами»: Assets\Logo.png лежит на диске как
    /// Logo.targetsize-256_altform-unplated.png, Logo.scale-200.png и т.д.
    /// Лучше всего — без плашки (altform-unplated) нужного размера, потом — самый крупный.
    /// </summary>
    private static string? BestAsset(string root, string logo, int size)
    {
        var full = Path.Combine(root, logo.Replace('/', '\\'));
        var dir = Path.GetDirectoryName(full);
        if (dir == null || !Directory.Exists(dir)) return null;
        string name = Path.GetFileNameWithoutExtension(full), ext = Path.GetExtension(full);

        string? best = null;
        double bestScore = double.MinValue;
        foreach (var f in Directory.EnumerateFiles(dir, name + "*" + ext))
        {
            var q = Path.GetFileNameWithoutExtension(f);
            if (q.Length > name.Length && q[name.Length] != '.') continue;   // Logo2.png — другая картинка
            var quals = q.Length > name.Length ? q[(name.Length + 1)..].ToLowerInvariant() : "";
            if (quals.Contains("contrast-")) continue;   // для режима высокой контрастности

            double score;
            int target = Qualifier(quals, "targetsize-");
            int scale = Qualifier(quals, "scale-");
            bool unplated = quals.Contains("altform-unplated");
            bool light = quals.Contains("altform-lightunplated");
            if (target > 0)
            {
                // Нужный размер или ближайший крупнее; меньше — хуже.
                score = target >= size ? 1000 - (target - size) * 0.5 : target;
                if (unplated) score += 2000;
                else if (light) score += 1500;
            }
            else if (scale > 0) score = 500 + scale;   // Square44x44 × scale-400 ≈ 176 px
            else score = 400;
            if (score > bestScore) { bestScore = score; best = f; }
        }
        return best ?? (File.Exists(full) ? full : null);
    }

    private static int Qualifier(string quals, string key)
    {
        foreach (var part in quals.Split('_'))
            if (part.StartsWith(key) && int.TryParse(part[key.Length..], out int v)) return v;
        return 0;
    }

    private static BitmapSource? LoadPng(string file)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(file);
        bmp.EndInit();
        bmp.Freeze();
        BitmapSource result = bmp.Format == PixelFormats.Pbgra32 ? bmp : new FormatConvertedBitmap(bmp, PixelFormats.Pbgra32, null, 0);
        if (!result.IsFrozen) result.Freeze();
        return result;
    }

    // ----- Обычная программа: куда ведёт ярлык -----

    private static readonly Guid IID_IPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    private static readonly Guid PKEY_Link_TargetParsingPath = new("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25");

    /// <summary>exe, на который указывает программа из AppsFolder (ярлык в меню «Пуск»).</summary>
    public static string? LinkTarget(string shellPath)
    {
        var iid = IID_IPropertyStore;
        if (SHGetPropertyStoreFromParsingName(shellPath, IntPtr.Zero, 0, ref iid, out var store) != 0 || store == null) return null;
        try
        {
            var key = new NativeMethods.PROPERTYKEY { fmtid = PKEY_Link_TargetParsingPath, pid = 2 };
            if (store.GetValue(ref key, out var pv) != 0) return null;
            string? s = pv.vt == 31 && pv.p != IntPtr.Zero ? Marshal.PtrToStringUni(pv.p) : null;
            NativeMethods.PropVariantClear(ref pv);
            return s != null && s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(s) ? s : null;
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bindCtx, int flags, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

    // ----- Распознать плитку -----

    /// <summary>
    /// Значок на сплошной плашке: углы непрозрачные, вся кромка одного цвета, а рисунок внутри другой.
    /// Так Windows рисует плитки Store-приложений и Office.
    /// </summary>
    public static bool IsPlated(BitmapSource bmp)
    {
        int w = bmp.PixelWidth, h = bmp.PixelHeight;
        if (w < 48 || h < 48 || bmp.Format != PixelFormats.Pbgra32) return false;
        var px = new byte[w * h * 4];
        bmp.CopyPixels(px, w * 4, 0);
        int At(int x, int y) => (y * w + x) * 4;

        int c0 = At(1, 1);
        if (px[c0 + 3] < 245) return false;
        bool Same(int i) => px[i + 3] >= 245 && Math.Abs(px[i] - px[c0]) < 14 && Math.Abs(px[i + 1] - px[c0 + 1]) < 14 && Math.Abs(px[i + 2] - px[c0 + 2]) < 14;

        // Кромка шириной 1/8 — вся цвета плашки.
        int edge = Math.Max(2, w / 8), n = 0, ok = 0;
        for (int y = 0; y < h; y += 2)
        for (int x = 0; x < w; x += 2)
        {
            if (x >= edge && x < w - edge && y >= edge && y < h - edge) continue;
            n++;
            if (Same(At(x, y))) ok++;
        }
        if (ok < n * 0.97) return false;

        // А в середине есть рисунок другого цвета (иначе это просто квадратный значок).
        int inner = 0, diff = 0;
        for (int y = h / 4; y < h * 3 / 4; y += 2)
        for (int x = w / 4; x < w * 3 / 4; x += 2)
        {
            inner++;
            if (!Same(At(x, y))) diff++;
        }
        return diff > inner * 0.05;
    }
}
