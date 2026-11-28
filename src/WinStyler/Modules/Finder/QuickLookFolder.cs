using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using WinStyler.Core.Controls;
using WinStyler.Core.Platform;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Finder;

/// <summary>
/// Быстрый просмотр папки или диска (пробел): не просто иконка, а сводка —
/// сколько весит (считается вживую), сколько файлов и папок, из чего состоит,
/// самые большие файлы и папки внутри. Клик по файлу — показать его в Проводнике.
/// </summary>
internal sealed class QuickLookFolder : ContentControl
{
    // ----- Категории файлов (цвета — как в «Хранилище» macOS) -----

    private static readonly (string Name, Color Color, string[] Ext)[] Cats =
    {
        (L.T("Видео"), Color.FromRgb(0xFF, 0x45, 0x3A), new[] { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".flv", ".ts", ".m2ts", ".3gp" }),
        (L.T("Изображения"), Color.FromRgb(0xFF, 0xD6, 0x0A), new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".heif", ".tif", ".tiff", ".raw", ".cr2", ".nef", ".arw", ".dng", ".psd", ".svg", ".ico", ".avif", ".jfif" }),
        (L.T("Музыка"), Color.FromRgb(0xBF, 0x5A, 0xF2), new[] { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".wma", ".opus", ".alac", ".aiff" }),
        (L.T("Документы"), Color.FromRgb(0x0A, 0x84, 0xFF), new[] { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".rtf", ".txt", ".md", ".epub", ".djvu", ".fb2", ".csv" }),
        (L.T("Архивы и образы"), Color.FromRgb(0xFF, 0x9F, 0x0A), new[] { ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".iso", ".img", ".vhd", ".vhdx", ".cab", ".zst" }),
        (L.T("Программы"), Color.FromRgb(0x30, 0xD1, 0x58), new[] { ".exe", ".dll", ".msi", ".sys", ".pak", ".bin", ".dat", ".so", ".jar", ".appx", ".msix", ".vpk", ".bundle", ".assets", ".resource" }),
        (L.T("Код"), Color.FromRgb(0x64, 0xD2, 0xFF), new[] { ".cs", ".js", ".ts", ".py", ".java", ".cpp", ".c", ".h", ".json", ".xml", ".html", ".css", ".go", ".rs", ".php", ".rb", ".lua", ".sql", ".yaml", ".yml", ".xaml", ".pdb", ".obj" }),
    };
    private static readonly int Other = Cats.Length;
    private static readonly Color OtherColor = Color.FromRgb(0x8E, 0x8E, 0x93);
    private static readonly Dictionary<string, int> CatOf = BuildCatMap();

    private static Dictionary<string, int> BuildCatMap()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Cats.Length; i++)
            foreach (var e in Cats[i].Ext) map.TryAdd(e, i);
        return map;
    }

    // ----- Снимок подсчёта: передаётся из фонового потока в окно -----

    private sealed record Snapshot(
        long Size, int Files, int Folders, int Denied, bool Done,
        long[] CatSize, int[] CatCount,
        List<(string Path, long Size)> BigFiles,
        List<(string Path, long Size, bool IsFolder)> BigChildren);

    private readonly FileEntry _entry;
    private readonly FinderWindow _finder;
    private readonly Action _close;
    private readonly CancellationTokenSource _cts = new();
    private readonly StackPanel _stats = new();
    private readonly DateTime _started = DateTime.Now;

    public QuickLookFolder(FileEntry entry, FinderWindow finder, Action close)
    {
        _entry = entry;
        _finder = finder;
        _close = close;
        Focusable = false;

        var grid = new Grid { Margin = new Thickness(28, 6, 28, 24) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(BuildLeft());
        Grid.SetColumn(_stats, 2);
        grid.Children.Add(_stats);

        Content = new ScrollViewer
        {
            Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false,
        };

        Render(null);
        Start();
    }

    /// <summary>Остановить подсчёт (закрыли просмотр или перешли к другому файлу).</summary>
    public void Cancel() => _cts.Cancel();

    // =====================================================================
    //  Левая колонка: иконка, имя, где лежит, даты
    // =====================================================================

    private FrameworkElement BuildLeft()
    {
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
        var img = new Image { Width = 150, Height = 150, Source = _entry.Icon, Margin = new Thickness(0, 8, 0, 14) };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        if (img.Source == null)
            _entry.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FileEntry.Icon)) img.Source = _entry.Icon; };
        sp.Children.Add(img);
        sp.Children.Add(new TextBlock { Text = _entry.Name, FontSize = 18, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        sp.Children.Add(Sub(_entry.IsDrive ? DriveKind() : _entry.IsTrashed ? L.T("Папка в Корзине") : L.T("Папка"), 12.5, center: true, top: 2));

        var facts = new StackPanel { Margin = new Thickness(0, 18, 0, 0) };
        string? where = _entry.IsTrashed ? _entry.Extra : _entry.IsDrive ? null : System.IO.Path.GetDirectoryName(_entry.Path.TrimEnd('\\'));
        if (where != null) facts.Children.Add(Fact(_entry.IsTrashed ? L.T("Удалена из") : L.T("Где"), where));
        try
        {
            if (!_entry.IsDrive)
            {
                var di = new DirectoryInfo(_entry.Path);
                facts.Children.Add(Fact(L.T("Создана"), FileOperations.FormatDate(di.CreationTime)));
                facts.Children.Add(Fact(_entry.IsTrashed ? L.T("Удалена") : L.T("Изменена"), FileOperations.FormatDate(_entry.IsTrashed ? _entry.Modified : di.LastWriteTime)));
                var attrs = new List<string>();
                if ((di.Attributes & FileAttributes.Hidden) != 0) attrs.Add(L.T("скрытая"));
                if ((di.Attributes & FileAttributes.System) != 0) attrs.Add(L.T("системная"));
                if ((di.Attributes & FileAttributes.ReadOnly) != 0) attrs.Add(L.T("только чтение"));
                if ((di.Attributes & FileAttributes.Compressed) != 0) attrs.Add(L.T("сжатая"));
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0) attrs.Add(L.T("ссылка"));
                if (attrs.Count > 0) facts.Children.Add(Fact(L.T("Атрибуты"), string.Join(", ", attrs)));
            }
            else
            {
                var d = new DriveInfo(_entry.Path);
                if (d.IsReady)
                {
                    facts.Children.Add(Fact(L.T("Файловая система"), d.DriveFormat));
                    facts.Children.Add(Fact(L.T("Ёмкость"), FileOperations.FormatSize(d.TotalSize)));
                }
            }
        }
        catch { /* нет доступа — без дат */ }
        if (_entry.HasTags) facts.Children.Add(Fact(L.T("Теги"), string.Join(", ", _entry.Tags.Select(TagStore.Name))));
        sp.Children.Add(facts);
        return sp;
    }

    private string DriveKind()
    {
        try
        {
            var d = new DriveInfo(_entry.Path);
            return d.DriveType switch
            {
                DriveType.Removable => L.T("Съёмный диск"),
                DriveType.Network => L.T("Сетевой диск"),
                DriveType.CDRom => L.T("Дисковод"),
                _ => L.T("Локальный диск"),
            };
        }
        catch
        {
            return L.T("Диск");
        }
    }

    // =====================================================================
    //  Правая колонка: размер, состав, самое большое
    // =====================================================================

    private void Render(Snapshot? s)
    {
        _stats.Children.Clear();

        // Диск: занято / свободно — сразу, без подсчёта.
        if (_entry.IsDrive) RenderCapacity();

        string size = s == null ? L.T("Подсчёт…") : FileOperations.FormatSize(s.Size);
        var big = new TextBlock { Text = size, FontSize = 30, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, _entry.IsDrive ? 18 : 6, 0, 0) };
        _stats.Children.Add(big);

        string line = s == null ? L.T("Смотрим, что внутри")
            : $"{Plural(s.Files, L.T("файл"), L.T("файла"), L.T("файлов"))} · {Plural(s.Folders, L.T("папка"), L.T("папки"), L.T("папок"))}";
        if (s is { Done: false }) line += L.T("  ·  считаем…");
        else if (s is { Done: true }) line += $"  ·  {Elapsed()}";
        _stats.Children.Add(Sub(line, 12.5, top: 2));
        if (s is { Denied: > 0 })
            _stats.Children.Add(Sub(L.F("Без доступа: {0} (не учтены)", Plural(s.Denied, L.T("папка"), L.T("папки"), L.T("папок"))), 11.5, top: 2));

        if (s == null || s.Size <= 0) return;

        // Состав: полоска по категориям + подписи.
        _stats.Children.Add(Header(L.T("Из чего состоит")));
        var parts = Enumerable.Range(0, Cats.Length + 1)
            .Select(i => (Index: i, Size: s.CatSize[i], Count: s.CatCount[i]))
            .Where(p => p.Size > 0).OrderByDescending(p => p.Size).ToList();
        // Полоска из цветных отрезков: градиент с резкими границами — так скруглённые края работают сами.
        var stops = new GradientStopCollection();
        double sum = parts.Sum(p => Math.Max(p.Size, s.Size / 200.0)), at = 0;
        foreach (var p in parts)
        {
            var c = ColorOf(p.Index);
            double w = Math.Max(p.Size, s.Size / 200.0) / sum;
            stops.Add(new GradientStop(c, at));
            at += w;
            stops.Add(new GradientStop(c, at));
        }
        _stats.Children.Add(new Border
        {
            Height = 12, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 2, 0, 8),
            Background = new LinearGradientBrush(stops, new Point(0, 0), new Point(1, 0)),
        });

        var legend = new WrapPanel();
        foreach (var p in parts)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 16, 4) };
            item.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(ColorOf(p.Index)), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            item.Children.Add(new TextBlock { Text = NameOf(p.Index), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            item.Children.Add(Sub($"  {FileOperations.FormatSize(p.Size)} · {p.Count:N0}", 12, top: 0).Also(t => t.VerticalAlignment = VerticalAlignment.Center));
            legend.Children.Add(item);
        }
        _stats.Children.Add(legend);

        // Самые большие папки внутри.
        var bigFolders = s.BigChildren.Where(c => c.IsFolder && c.Size > 0).Take(5).ToList();
        if (bigFolders.Count > 0)
        {
            _stats.Children.Add(Header(L.T("Самые большие папки")));
            foreach (var (path, sz, _) in bigFolders) _stats.Children.Add(Row(path, sz, s.Size, folder: true));
        }

        if (s.BigFiles.Count > 0)
        {
            _stats.Children.Add(Header(L.T("Самые большие файлы")));
            foreach (var (path, sz) in s.BigFiles) _stats.Children.Add(Row(path, sz, s.Size, folder: false));
        }
    }

    private string Elapsed()
    {
        double sec = (DateTime.Now - _started).TotalSeconds;
        return sec < 1 ? L.T("посчитано") : L.F("посчитано за {0:0.#} с", sec);
    }

    private void RenderCapacity()
    {
        try
        {
            var d = new DriveInfo(_entry.Path);
            if (!d.IsReady || d.TotalSize <= 0) return;
            long used = d.TotalSize - d.TotalFreeSpace;
            double fill = used / (double)d.TotalSize;
            _stats.Children.Add(new TextBlock { Text = L.T("Занято на диске"), FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 6) }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText"));
            var track = new Grid { Height = 12 };
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(fill, 0.001), GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - fill, 0.001), GridUnitType.Star) });
            var usedBar = new Border { CornerRadius = new CornerRadius(6, 0, 0, 6) };
            if (fill > 0.9) usedBar.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A));
            else usedBar.SetResourceReference(Border.BackgroundProperty, "Theme.Accent");
            var freeBar = new Border { CornerRadius = new CornerRadius(0, 6, 6, 0) }.WithResource(Border.BackgroundProperty, "Theme.SliderTrack");
            Grid.SetColumn(freeBar, 1);
            track.Children.Add(usedBar);
            track.Children.Add(freeBar);
            _stats.Children.Add(track);
            _stats.Children.Add(Sub(L.F("Занято {0} из {1} ({2:P0})  ·  свободно {3}", FileOperations.FormatSize(used), FileOperations.FormatSize(d.TotalSize), fill, FileOperations.FormatSize(d.AvailableFreeSpace)), 12.5, top: 6));
        }
        catch { /* ignore */ }
    }

    /// <summary>Строка «имя ······ размер» с тонкой полоской доли; клик — показать в Проводнике.</summary>
    private FrameworkElement Row(string path, long size, long total, bool folder)
    {
        var name = new TextBlock { Text = System.IO.Path.GetFileName(path.TrimEnd('\\')), TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        var sz = Sub(FileOperations.FormatSize(size), 12.5, top: 0).Also(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(12, 0, 0, 0); });
        var line = new DockPanel();
        DockPanel.SetDock(sz, Dock.Right);
        line.Children.Add(sz);
        line.Children.Add(name);

        var share = new Grid { Height = 3, Margin = new Thickness(0, 3, 0, 0) };
        double f = total > 0 ? Math.Clamp(size / (double)total, 0.004, 1) : 0;
        share.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(f, GridUnitType.Star) });
        share.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - f, GridUnitType.Star) });
        share.Children.Add(new Border { CornerRadius = new CornerRadius(1.5), Opacity = 0.7 }.WithResource(Border.BackgroundProperty, "Theme.Accent"));

        var sp = new StackPanel();
        sp.Children.Add(line);
        string rootDir = _entry.Path.TrimEnd('\\');
        if (!folder && System.IO.Path.GetDirectoryName(path) is { } parent && parent.Length > rootDir.Length)
        {
            // Одинаковые имена в разных подпапках — подсказываем, где лежит.
            string rel = parent[(rootDir.Length + 1)..];
            sp.Children.Add(Sub(rel, 11, top: 0).Also(t => { t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; }));
        }
        sp.Children.Add(share);
        var row = new Border
        {
            Child = sp, Padding = new Thickness(8, 5, 8, 6), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent,
            Cursor = Cursors.Hand, ToolTip = path,
        };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "Theme.Hover");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) =>
        {
            string? dir = System.IO.Path.GetDirectoryName(path.TrimEnd('\\'));
            if (dir == null) return;
            _close();
            _finder.Navigate(dir, select: path);
        };
        return row;
    }

    // =====================================================================
    //  Подсчёт в фоне
    // =====================================================================

    private void Start()
    {
        var ct = _cts.Token;
        string root = _entry.Path;
        var ui = Dispatcher;
        Task.Run(() =>
        {
            long size = 0;
            int files = 0, folders = 0, denied = 0;
            var catSize = new long[Cats.Length + 1];
            var catCount = new int[Cats.Length + 1];
            var bigFiles = new List<(string Path, long Size)>();     // держим 6 самых больших
            long bigMin = 0;
            // Прямые потомки: папка верхнего уровня -> сколько весит всё внутри неё.
            var childPaths = new List<string>();
            var childSizes = new List<long>();
            var childIsFolder = new List<bool>();
            var last = DateTime.MinValue;

            var options = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0, ReturnSpecialDirectories = false };
            var stack = new Stack<(string Dir, int Child)>();
            stack.Push((root, -1));

            void Post(bool done)
            {
                var snap = new Snapshot(size, files, folders, denied, done, (long[])catSize.Clone(), (int[])catCount.Clone(),
                    bigFiles.OrderByDescending(b => b.Size).ToList(),
                    Enumerable.Range(0, childPaths.Count).Select(i => (childPaths[i], childSizes[i], childIsFolder[i]))
                        .OrderByDescending(c => c.Item2).Take(8).ToList());
                ui.BeginInvoke(() => { if (!ct.IsCancellationRequested) Render(snap); }, DispatcherPriority.Background);
            }

            try
            {
                while (stack.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    var (dir, child) = stack.Pop();
                    IEnumerable<FileSystemInfo> items;
                    try { items = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options); }
                    catch { denied++; continue; }

                    try
                    {
                        foreach (var info in items)
                        {
                            bool top = child < 0;
                            int myChild = child;
                            if (top)
                            {
                                childPaths.Add(info.FullName);
                                childSizes.Add(0);
                                childIsFolder.Add(info is DirectoryInfo);
                                myChild = childPaths.Count - 1;
                            }

                            if (info is DirectoryInfo)
                            {
                                folders++;
                                // Ссылки на другие папки (junction) не обходим — иначе считали бы дважды или по кругу.
                                if ((info.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push((info.FullName, myChild));
                                continue;
                            }

                            long len = ((FileInfo)info).Length;
                            files++;
                            size += len;
                            int cat = CatOf.TryGetValue(info.Extension, out var c) ? c : Other;
                            catSize[cat] += len;
                            catCount[cat]++;
                            if (myChild >= 0) childSizes[myChild] += len;
                            if (bigFiles.Count < 6 || len > bigMin)
                            {
                                bigFiles.Add((info.FullName, len));
                                if (bigFiles.Count > 6)
                                {
                                    int minI = 0;
                                    for (int i = 1; i < bigFiles.Count; i++) if (bigFiles[i].Size < bigFiles[minI].Size) minI = i;
                                    bigFiles.RemoveAt(minI);
                                }
                                bigMin = bigFiles.Min(b => b.Size);
                            }

                            if ((files & 63) == 0 && (DateTime.Now - last).TotalMilliseconds > 200)
                            {
                                last = DateTime.Now;
                                Post(false);
                                ct.ThrowIfCancellationRequested();
                            }
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { denied++; }
                }
                Post(true);
            }
            catch (OperationCanceledException) { /* закрыли просмотр */ }
        }, ct);
    }

    // =====================================================================
    //  Мелочи
    // =====================================================================

    private static Color ColorOf(int i) => i < Cats.Length ? Cats[i].Color : OtherColor;
    private static string NameOf(int i) => i < Cats.Length ? Cats[i].Name : L.T("Другое");

    private static string Plural(int n, string one, string few, string many)
    {
        string s = FileOperations.Plural(n, one, few, many);
        int sp = s.IndexOf(' ');
        return n.ToString("N0", FileOperations.Ru) + s[sp..];
    }

    private static TextBlock Sub(string text, double size, bool center = false, double top = 4) =>
        new TextBlock
        {
            Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0),
            TextAlignment = center ? TextAlignment.Center : TextAlignment.Left,
        }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText");

    private static TextBlock Header(string text) =>
        new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 20, 0, 6) }
            .WithResource(TextBlock.ForegroundProperty, "Theme.SubText");

    private static FrameworkElement Fact(string label, string value)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 9) };
        sp.Children.Add(new TextBlock { Text = label, FontSize = 11 }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText"));
        sp.Children.Add(new TextBlock { Text = value, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
        return sp;
    }
}

internal static class QuickLookExtensions
{
    public static T Also<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }
}
