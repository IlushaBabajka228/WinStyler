using System.IO;
using System.Text.Json;
using System.Windows.Media;
using WinStyler.Core.Settings;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Finder;

public enum TagColor { Red, Orange, Yellow, Green, Blue, Purple, Gray }

/// <summary>
/// Цветные теги, как в macOS. В Windows такого нет — храним сами в %APPDATA%\WinStyler\tags.json.
/// Переименования и перемещения через наш Проводник теги не теряют.
/// </summary>
public static class TagStore
{
    private static readonly object Gate = new();
    private static Dictionary<string, List<TagColor>>? _map;
    private static string FilePath => Path.Combine(SettingsStore.Dir, "tags.json");

    public static event Action? Changed;

    public static readonly TagColor[] All = Enum.GetValues<TagColor>();

    public static string Name(TagColor c) => c switch
    {
        TagColor.Red => L.T("Красный"),
        TagColor.Orange => L.T("Оранжевый"),
        TagColor.Yellow => L.T("Жёлтый"),
        TagColor.Green => L.T("Зелёный"),
        TagColor.Blue => L.T("Синий"),
        TagColor.Purple => L.T("Фиолетовый"),
        _ => L.T("Серый"),
    };

    private static readonly Dictionary<TagColor, SolidColorBrush> Brushes = new();

    public static SolidColorBrush Brush(TagColor c)
    {
        if (Brushes.TryGetValue(c, out var b)) return b;
        string hex = c switch
        {
            TagColor.Red => "#FF453A",
            TagColor.Orange => "#FF9F0A",
            TagColor.Yellow => "#FFD60A",
            TagColor.Green => "#30D158",
            TagColor.Blue => "#0A84FF",
            TagColor.Purple => "#BF5AF2",
            _ => "#98989D",
        };
        b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return Brushes[c] = b;
    }

    private static Dictionary<string, List<TagColor>> Map
    {
        get
        {
            if (_map != null) return _map;
            try
            {
                _map = File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<Dictionary<string, List<TagColor>>>(File.ReadAllText(FilePath))
                    : null;
            }
            catch { /* битый файл — начнём с нуля */ }
            _map = new Dictionary<string, List<TagColor>>(_map ?? new(), StringComparer.OrdinalIgnoreCase);
            return _map;
        }
    }

    private static string Key(string path) => path.TrimEnd('\\');

    public static List<TagColor> Get(string path)
    {
        lock (Gate) return Map.TryGetValue(Key(path), out var t) ? t.ToList() : new List<TagColor>();
    }

    /// <summary>Есть у всех — снимаем, иначе ставим всем (как в Finder).</summary>
    public static void Toggle(IReadOnlyCollection<string> paths, TagColor c)
    {
        if (paths.Count == 0) return;
        lock (Gate)
        {
            bool all = paths.All(p => Map.TryGetValue(Key(p), out var t) && t.Contains(c));
            foreach (var p in paths)
            {
                var k = Key(p);
                if (!Map.TryGetValue(k, out var t)) Map[k] = t = new List<TagColor>();
                if (all) t.Remove(c);
                else if (!t.Contains(c)) t.Add(c);
                t.Sort();
                if (t.Count == 0) Map.Remove(k);
            }
            Save();
        }
        Changed?.Invoke();
    }

    /// <summary>Файл переименовали или перенесли — теги едут вместе с ним (и с содержимым папки).</summary>
    public static void Move(string from, string to)
    {
        lock (Gate)
        {
            string f = Key(from), t = Key(to);
            var keys = Map.Keys.Where(k => k.Equals(f, StringComparison.OrdinalIgnoreCase) || k.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase)).ToList();
            if (keys.Count == 0) return;
            foreach (var k in keys)
            {
                var v = Map[k];
                Map.Remove(k);
                Map[t + k[f.Length..]] = v;
            }
            Save();
        }
    }

    /// <summary>Все существующие файлы и папки с этим тегом.</summary>
    public static List<string> PathsWith(TagColor c)
    {
        lock (Gate) return Map.Where(kv => kv.Value.Contains(c)).Select(kv => kv.Key).ToList();
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.Dir);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Map, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, true);
        }
        catch { /* не критично */ }
    }
}

/// <summary>Размеры папок — Проводник Windows их не показывает. Считаем в фоне и кэшируем.</summary>
public static class FolderSizes
{
    private static readonly Dictionary<string, (DateTime At, long Size, int Count)> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static bool TryGet(string path, out long size, out int count)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(path, out var c) && (DateTime.Now - c.At).TotalMinutes < 3)
            {
                size = c.Size;
                count = c.Count;
                return true;
            }
        }
        size = -1;
        count = 0;
        return false;
    }

    /// <summary>Размер всего содержимого и число объектов внутри (с подпапками).</summary>
    public static (long Size, int Count) Compute(string path, CancellationToken ct)
    {
        if (TryGet(path, out var s, out var n)) return (s, n);
        long size = 0;
        int count = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        try
        {
            foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
            {
                if ((count & 1023) == 0) ct.ThrowIfCancellationRequested();
                count++;
                if (info is FileInfo fi) size += fi.Length;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* недоступно — считаем, что смогли */ }
        lock (Cache) Cache[path] = (DateTime.Now, size, count);
        return (size, count);
    }

    public static void Forget(string path)
    {
        lock (Cache)
            foreach (var k in Cache.Keys.Where(k => path.StartsWith(k, StringComparison.OrdinalIgnoreCase)).ToList())
                Cache.Remove(k);
    }
}

/// <summary>Ширина полоски заполненности диска: доля × ширина дорожки.</summary>
public sealed class FillWidthConverter : System.Windows.Data.IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        values is [double fill, double width] && fill >= 0 ? Math.Max(4, width * Math.Clamp(fill, 0, 1)) : 0.0;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}
