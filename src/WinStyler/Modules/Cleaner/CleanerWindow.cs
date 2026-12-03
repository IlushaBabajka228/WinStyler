using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using WinStyler.Core.Controls;
using WinStyler.Core.Localization;
using WinStyler.Core.Platform;
using WinStyler.Core.Theming;

namespace WinStyler.Modules.Cleaner;

/// <summary>
/// «Очистка диска»: временные файлы, Корзина, кэш браузеров и программ, отчёты об ошибках.
/// Сначала считает, сколько места займёт каждая группа, потом удаляет отмеченные.
/// Занятые файлы (их держит открытая программа) просто пропускаются.
/// </summary>
public sealed class CleanerWindow : Window
{
    private static CleanerWindow? _single;

    public static void ShowSingle()
    {
        if (_single == null)
        {
            _single = new CleanerWindow();
            _single.Closed += (_, _) => _single = null;
            _single.Show();
        }
        if (_single.WindowState == WindowState.Minimized) _single.WindowState = WindowState.Normal;
        _single.Activate();
    }

    private sealed class Category
    {
        public required string Title { get; init; }
        public required string Hint { get; init; }
        public required string Glyph { get; init; }
        public required string Color { get; init; }
        public bool Checked { get; set; }
        public Func<CancellationToken, long> Measure { get; init; } = _ => 0;
        public Func<CancellationToken, long> Clean { get; init; } = _ => 0;
        public long Size = -1;
        public TextBlock? SizeText;
        public CheckBox? Box;
    }

    private readonly List<Category> _cats;
    private readonly Button _clean;
    private readonly TextBlock _status;
    private readonly Border _diskFill = new() { CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _diskText = new() { FontSize = 12 };
    private readonly CancellationTokenSource _cts = new();
    private bool _busy;

    public CleanerWindow()
    {
        Title = L.T("Очистка диска");
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = (FontFamily)FindResource("UiFont");
        FontSize = 13;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        SetResourceReference(ForegroundProperty, "Theme.Text");
        SetResourceReference(BackgroundProperty, "Theme.WindowBg");
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 44, GlassFrameThickness = new Thickness(-1), ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0),
        });
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Glass.HideSystemCaptionButtons(hwnd);
            Glass.SetDarkFrame(hwnd, ThemeManager.IsDark);
            Glass.SetRoundCorners(hwnd, true);
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !_busy) Close(); };
        Closed += (_, _) => _cts.Cancel();

        _cats = BuildCategories();

        // Сверху — свои кнопки окна (системные убраны, иначе окно закрывалось только Alt+F4)
        var root = new StackPanel { Margin = new Thickness(24, 44, 24, 22) };

        // Заголовок с крупным значком
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var icon = Tile("", "#30B0C7", 44);
        icon.Margin = new Thickness(0, 0, 14, 0);
        head.Children.Add(icon);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = L.T("Очистка диска"), FontSize = 18, FontWeight = FontWeights.SemiBold });
        var sub = new TextBlock { Text = L.T("Удаляет то, что программы создают «на время» и забывают убрать"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "Theme.SubText");
        titles.Children.Add(sub);
        head.Children.Add(titles);
        root.Children.Add(head);

        // Занятость диска C:
        var track = new Border { Height = 8, CornerRadius = new CornerRadius(4), Child = _diskFill };
        track.SetResourceReference(Border.BackgroundProperty, "Theme.SliderTrack");
        _diskFill.SetResourceReference(Border.BackgroundProperty, "Theme.Accent");
        _diskText.SetResourceReference(TextBlock.ForegroundProperty, "Theme.SubText");
        _diskText.Margin = new Thickness(0, 6, 0, 0);
        var disk = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        disk.Children.Add(track);
        disk.Children.Add(_diskText);
        root.Children.Add(disk);
        track.SizeChanged += (_, _) => UpdateDisk();

        // Список групп
        var card = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "Theme.CardBg");
        card.SetResourceReference(Border.BorderBrushProperty, "Theme.CardBorder");
        var list = new StackPanel();
        for (int i = 0; i < _cats.Count; i++) list.Children.Add(Row(_cats[i], i == _cats.Count - 1));
        card.Child = list;
        root.Children.Add(card);

        // Низ
        _status = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Theme.SubText");
        var bottom = new DockPanel { Margin = new Thickness(0, 18, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        var system = new Button { Content = L.T("Системная очистка…"), Style = (Style)FindResource("MacButton"), Margin = new Thickness(0, 0, 8, 0), ToolTip = L.T("Очистка диска Windows: обновления, старые версии системы (нужны права администратора)") };
        system.Click += (_, _) => ShellActions.Open("cleanmgr.exe", "/d C:");
        _clean = new Button { Content = L.T("Очистить"), Style = (Style)FindResource("AccentButton"), MinWidth = 140, IsEnabled = false };
        _clean.Click += async (_, _) => await CleanAsync();
        buttons.Children.Add(system);
        buttons.Children.Add(_clean);
        bottom.Children.Add(buttons);
        bottom.Children.Add(_status);
        root.Children.Add(bottom);

        var frame = new Grid();
        frame.Children.Add(root);
        frame.Children.Add(new CaptionButtons { MacMargin = new Thickness(18, 18, 0, 0) });
        Content = frame;
        UpdateDisk();
        Loaded += async (_, _) => await MeasureAsync();
    }

    // ---------- Разметка ----------

    private static FrameworkElement Tile(string glyph, string color, double size)
    {
        var c = (Color)ColorConverter.ConvertFromString(color);
        var light = Color.FromArgb(255, (byte)Math.Min(255, c.R + 40), (byte)Math.Min(255, c.G + 40), (byte)Math.Min(255, c.B + 40));
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.24),
            Background = new LinearGradientBrush(light, c, 90),
            Child = new TextBlock
            {
                Text = glyph, FontSize = size * 0.5, Foreground = Brushes.White,
                FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    private FrameworkElement Row(Category c, bool last)
    {
        var g = new Grid { Margin = new Thickness(14, 10, 14, 10) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = Tile(c.Glyph, c.Color, 30);
        tile.Margin = new Thickness(0, 0, 12, 0);
        g.Children.Add(tile);

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = c.Title, FontSize = 13.5 });
        var hint = new TextBlock { Text = c.Hint, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Theme.SubText");
        texts.Children.Add(hint);
        Grid.SetColumn(texts, 1);
        g.Children.Add(texts);

        c.SizeText = new TextBlock { Text = L.T("Считаю…"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 14, 0), MinWidth = 70, TextAlignment = TextAlignment.Right };
        c.SizeText.SetResourceReference(TextBlock.ForegroundProperty, "Theme.SubText");
        Grid.SetColumn(c.SizeText, 2);
        g.Children.Add(c.SizeText);

        c.Box = new CheckBox { IsChecked = c.Checked, Style = (Style)FindResource("MacToggle") };
        c.Box.Checked += (_, _) => { c.Checked = true; UpdateButton(); };
        c.Box.Unchecked += (_, _) => { c.Checked = false; UpdateButton(); };
        Grid.SetColumn(c.Box, 3);
        g.Children.Add(c.Box);

        var row = new Border { Child = g, BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Background = Brushes.Transparent };
        row.SetResourceReference(Border.BorderBrushProperty, "Theme.Separator");
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (_busy || e.OriginalSource is DependencyObject d && IsInside(d, c.Box)) return;
            c.Box.IsChecked = !c.Box.IsChecked;
        };
        return row;
    }

    private static bool IsInside(DependencyObject d, DependencyObject parent)
    {
        for (var x = d; x != null; x = VisualTreeHelper.GetParent(x))
            if (x == parent) return true;
        return false;
    }

    private void UpdateDisk()
    {
        try
        {
            var d = new DriveInfo("C");
            double used = 1 - (double)d.AvailableFreeSpace / d.TotalSize;
            if (_diskFill.Parent is Border track && track.ActualWidth > 0) _diskFill.Width = track.ActualWidth * used;
            _diskText.Text = L.F("Диск C: свободно {0} из {1}", FileOperations.FormatSize(d.AvailableFreeSpace), FileOperations.FormatSize(d.TotalSize));
        }
        catch { _diskText.Text = ""; }
    }

    private void UpdateButton()
    {
        long total = _cats.Where(c => c.Checked && c.Size > 0).Sum(c => c.Size);
        bool measuring = _cats.Any(c => c.Size < 0);
        _clean.Content = total > 0 ? L.F("Очистить {0}", FileOperations.FormatSize(total)) : L.T("Очистить");
        _clean.IsEnabled = !_busy && _cats.Any(c => c.Checked) && (total > 0 || measuring);
    }

    // ---------- Подсчёт и очистка ----------

    private async Task MeasureAsync()
    {
        _status.Text = L.T("Смотрю, что можно удалить…");
        var ct = _cts.Token;
        var tasks = _cats.Select(c => Task.Run(() =>
        {
            long size;
            try { size = c.Measure(ct); } catch { size = 0; }
            Dispatcher.BeginInvoke(() =>
            {
                c.Size = size;
                if (c.SizeText != null) c.SizeText.Text = size > 0 ? FileOperations.FormatSize(size) : L.T("Пусто");
                UpdateButton();
            });
        }, ct)).ToList();
        try { await Task.WhenAll(tasks); } catch { /* закрыли окно */ }
        if (ct.IsCancellationRequested) return;
        await Dispatcher.InvokeAsync(() => { });
        long total = _cats.Sum(c => Math.Max(0, c.Size));
        _status.Text = total > 0 ? L.F("Можно освободить до {0}", FileOperations.FormatSize(total)) : L.T("Мусора не нашлось — всё чисто");
        UpdateButton();
    }

    private async Task CleanAsync()
    {
        var chosen = _cats.Where(c => c.Checked).ToList();
        if (chosen.Count == 0) return;
        _busy = true;
        UpdateButton();
        foreach (var c in _cats) if (c.Box != null) c.Box.IsEnabled = false;
        long freedTotal = 0;
        var before = FreeSpace();
        foreach (var c in chosen)
        {
            _status.Text = L.F("Удаляю: {0}…", c.Title);
            if (c.SizeText != null) c.SizeText.Text = "…";
            long freed = await Task.Run(() =>
            {
                try { return c.Clean(_cts.Token); } catch { return 0L; }
            });
            if (_cts.IsCancellationRequested) return;
            freedTotal += freed;
            long left;
            try { left = await Task.Run(() => c.Measure(_cts.Token)); } catch { left = 0; }
            c.Size = left;
            if (c.SizeText != null) c.SizeText.Text = left > 0 ? FileOperations.FormatSize(left) : L.T("Пусто");
        }
        long real = Math.Max(freedTotal, FreeSpace() - before);
        _busy = false;
        foreach (var c in _cats) if (c.Box != null) c.Box.IsEnabled = true;
        UpdateDisk();
        UpdateButton();
        _status.Text = real > 0
            ? L.F("Готово! Освобождено {0}. То, что сейчас занято программами, осталось — это нормально.", FileOperations.FormatSize(real))
            : L.T("Готово. Удалять было почти нечего.");
    }

    private static long FreeSpace()
    {
        try { return new DriveInfo("C").AvailableFreeSpace; } catch { return 0; }
    }

    // ---------- Что чистим ----------

    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static string ProgramData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    private static string WinDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    private static List<Category> BuildCategories() => new()
    {
        new Category
        {
            Title = L.T("Временные файлы"), Hint = L.T("Папки Temp пользователя и Windows"), Glyph = "", Color = "#0A84FF", Checked = true,
            Measure = ct => Size(TempDirs(), ct),
            Clean = ct => Delete(TempDirs(), ct, olderThan: TimeSpan.FromHours(6)),
        },
        new Category
        {
            Title = L.T("Корзина"), Hint = L.T("Удалённые файлы — восстановить их будет нельзя"), Glyph = "", Color = "#8E8E93", Checked = true,
            Measure = _ => RecycleBinSize(),
            Clean = _ =>
            {
                long size = RecycleBinSize();
                SHEmptyRecycleBin(IntPtr.Zero, null, 0x1 | 0x2 | 0x4 /* без вопросов, без прогресса, без звука */);
                return size;
            },
        },
        new Category
        {
            Title = L.T("Кэш браузеров"), Hint = L.T("Chrome, Edge, Яндекс, Opera, Brave, Firefox. Пароли и вкладки не трогаются"), Glyph = "", Color = "#FF9F0A", Checked = true,
            Measure = ct => Size(BrowserCaches(), ct),
            Clean = ct => Delete(BrowserCaches(), ct),
        },
        new Category
        {
            Title = L.T("Кэш программ"), Hint = L.T("Discord, Steam, Teams, VS Code, pip и другие"), Glyph = "", Color = "#BF5AF2", Checked = true,
            Measure = ct => Size(AppCaches(), ct),
            Clean = ct => Delete(AppCaches(), ct),
        },
        new Category
        {
            // Spotify хранит в той же папке и скачанную для офлайна музыку — по умолчанию не трогаем.
            Title = L.T("Кэш Spotify"), Hint = L.T("Вместе со скачанной музыкой — её придётся скачать заново"), Glyph = "", Color = "#30D158", Checked = false,
            Measure = ct => Size(new[] { Path.Combine(Local, @"Spotify\Data") }, ct),
            Clean = ct => Delete(new[] { Path.Combine(Local, @"Spotify\Data") }, ct),
        },
        new Category
        {
            Title = L.T("Отчёты об ошибках"), Hint = L.T("Дампы падений программ и отчёты Windows"), Glyph = "", Color = "#FF3B30", Checked = true,
            Measure = ct => Size(ErrorReports(), ct),
            Clean = ct => Delete(ErrorReports(), ct),
        },
        new Category
        {
            Title = L.T("Кэш миниатюр"), Hint = L.T("Превью картинок в Проводнике — пересоздадутся сами"), Glyph = "", Color = "#34C759", Checked = false,
            Measure = ct => Size(ThumbCaches(), ct),
            Clean = ct => Delete(ThumbCaches(), ct),
        },
        new Category
        {
            Title = L.T("Кэш шейдеров"), Hint = L.T("DirectX и видеокарта. После очистки игры первый раз могут подтормаживать"), Glyph = "", Color = "#5E5CE6", Checked = false,
            Measure = ct => Size(ShaderCaches(), ct),
            Clean = ct => Delete(ShaderCaches(), ct),
        },
    };

    private static IEnumerable<string> TempDirs()
    {
        yield return Path.GetTempPath();
        yield return Path.Combine(WinDir, "Temp");
    }

    private static IEnumerable<string> BrowserCaches()
    {
        string[] chromium =
        {
            @"Google\Chrome\User Data", @"Microsoft\Edge\User Data", @"Yandex\YandexBrowser\User Data",
            @"BraveSoftware\Brave-Browser\User Data", @"Vivaldi\User Data", @"Chromium\User Data",
        };
        foreach (var rel in chromium)
        {
            string root = Path.Combine(Local, rel);
            foreach (var profile in SafeDirs(root))
                foreach (var c in new[] { "Cache", "Code Cache", "GPUCache", @"Service Worker\CacheStorage", "DawnCache", "DawnGraphiteCache" })
                    yield return Path.Combine(profile, c);
            yield return Path.Combine(root, "ShaderCache");
            yield return Path.Combine(root, "GrShaderCache");
        }
        foreach (var opera in new[] { @"Opera Software\Opera Stable", @"Opera Software\Opera GX Stable" })
            foreach (var c in new[] { "Cache", "Code Cache", "GPUCache" })
            {
                yield return Path.Combine(Local, opera, c);
                yield return Path.Combine(Roaming, opera, c);
            }
        foreach (var profile in SafeDirs(Path.Combine(Local, @"Mozilla\Firefox\Profiles")))
            yield return Path.Combine(profile, "cache2");
    }

    private static IEnumerable<string> AppCaches()
    {
        foreach (var app in new[] { "discord", "discordptb", "discordcanary", "Slack", @"Microsoft\Teams", "Code", "Figma", "Notion", "obsidian" })
            foreach (var c in new[] { "Cache", "Code Cache", "GPUCache" })
                yield return Path.Combine(Roaming, app, c);
        yield return Path.Combine(Local, @"Steam\htmlcache");
        yield return Path.Combine(Local, @"pip\cache");
        yield return Path.Combine(Local, @"Microsoft\Windows\INetCache");
        yield return Path.Combine(Local, @"Packages\Microsoft.WindowsStore_8wekyb3d8bbwe\LocalCache");
    }

    private static IEnumerable<string> ErrorReports()
    {
        yield return Path.Combine(Local, "CrashDumps");
        yield return Path.Combine(Local, @"Microsoft\Windows\WER");
        yield return Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportArchive");
        yield return Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportQueue");
        yield return Path.Combine(WinDir, "Minidump");
    }

    private static IEnumerable<string> ThumbCaches()
    {
        string dir = Path.Combine(Local, @"Microsoft\Windows\Explorer");
        if (!Directory.Exists(dir)) yield break;
        foreach (var f in SafeFiles(dir, "thumbcache_*.db")) yield return f;
    }

    private static IEnumerable<string> ShaderCaches()
    {
        yield return Path.Combine(Local, "D3DSCache");
        yield return Path.Combine(Local, @"NVIDIA\DXCache");
        yield return Path.Combine(Local, @"NVIDIA\GLCache");
        yield return Path.Combine(Local, @"AMD\DxCache");
        yield return Path.Combine(Local, @"AMD\DxcCache");
        yield return Path.Combine(Local, @"AMD\VkCache");
        yield return Path.Combine(Local, @"Intel\ShaderCache");
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    private static IEnumerable<string> SafeFiles(string dir, string pattern)
    {
        try { return Directory.GetFiles(dir, pattern); }
        catch { return Array.Empty<string>(); }
    }

    private static readonly EnumerationOptions Deep = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
    };

    /// <summary>Сколько занимают файлы (путь может быть и папкой, и файлом).</summary>
    private static long Size(IEnumerable<string> paths, CancellationToken ct)
    {
        long total = 0;
        foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (File.Exists(p)) { total += new FileInfo(p).Length; continue; }
                if (!Directory.Exists(p)) continue;
                foreach (var f in new DirectoryInfo(p).EnumerateFiles("*", Deep))
                {
                    try { total += f.Length; } catch { /* ignore */ }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { /* нет доступа */ }
        }
        return total;
    }

    /// <summary>Удалить содержимое (саму папку оставляем). Занятые файлы пропускаем. Возвращает, сколько удалили.</summary>
    private static long Delete(IEnumerable<string> paths, CancellationToken ct, TimeSpan? olderThan = null)
    {
        long freed = 0;
        var limit = olderThan is { } age ? DateTime.Now - age : DateTime.MaxValue;
        foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (File.Exists(p))
                {
                    freed += TryDelete(new FileInfo(p), limit);
                    continue;
                }
                if (!Directory.Exists(p)) continue;
                var root = new DirectoryInfo(p);
                foreach (var f in root.EnumerateFiles("*", Deep))
                {
                    ct.ThrowIfCancellationRequested();
                    freed += TryDelete(f, limit);
                }
                // Пустые подпапки — тоже прочь (снизу вверх).
                foreach (var d in root.EnumerateDirectories("*", Deep).OrderByDescending(d => d.FullName.Length))
                {
                    try { if (!d.EnumerateFileSystemInfos().Any()) d.Delete(); } catch { /* ignore */ }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { /* нет доступа */ }
        }
        return freed;
    }

    private static long TryDelete(FileInfo f, DateTime limit)
    {
        try
        {
            if (f.LastWriteTime > limit) return 0;
            long len = f.Length;
            if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly;
            f.Delete();
            return len;
        }
        catch { return 0; }
    }

    // ---------- Корзина ----------

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? root, ref SHQUERYRBINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);

    private static long RecycleBinSize()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? info.i64Size : 0;
    }
}
