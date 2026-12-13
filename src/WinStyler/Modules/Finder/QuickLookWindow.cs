using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using WinStyler.Core.Archives;
using WinStyler.Core.Controls;
using WinStyler.Core.Icons;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Finder;

/// <summary>
/// Быстрый просмотр, как Quick Look в macOS: пробел — открыть/закрыть, стрелки — соседний файл.
/// Картинки, текст и код, видео и музыка; для остального — крупная иконка и сведения.
/// </summary>
public sealed class QuickLookWindow : Window
{
    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tif", ".tiff", ".ico", ".webp", ".heic", ".heif", ".jfif" };

    private static readonly HashSet<string> MediaExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm", ".mp3", ".wav", ".m4a", ".wma", ".aac", ".flac", ".ogg" };

    private static readonly HashSet<string> TextExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".log", ".json", ".xml", ".csv", ".ini", ".cfg", ".conf", ".yaml", ".yml", ".toml", ".env",
        ".cs", ".xaml", ".csproj", ".sln", ".props", ".js", ".ts", ".tsx", ".jsx", ".py", ".java", ".kt", ".c", ".h",
        ".cpp", ".hpp", ".go", ".rs", ".rb", ".php", ".lua", ".sql", ".sh", ".bat", ".cmd", ".ps1", ".psm1",
        ".html", ".htm", ".css", ".scss", ".vue", ".svelte", ".gitignore", ".gitattributes", ".editorconfig", ".reg", ".srt",
    };

    private readonly FinderWindow _owner;
    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly ContentControl _body = new();
    private readonly Button _openButton;
    private MediaElement? _media;
    private FileEntry? _entry;
    private int _token;
    private QuickLookFolder? _folderView;

    static QuickLookWindow() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public QuickLookWindow(FinderWindow owner)
    {
        _owner = owner;
        Owner = owner;
        Width = Math.Min(900, owner.ActualWidth * 0.85);
        Height = Math.Min(640, owner.ActualHeight * 0.9);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Brushes.Transparent;
        FontFamily = (FontFamily)FindResource("UiFont");
        FontSize = 13;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        SetResourceReference(ForegroundProperty, "Theme.Text");
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 46, GlassFrameThickness = new Thickness(-1), ResizeBorderThickness = new Thickness(6),
            UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0),
        });

        // ----- Шапка: закрыть · название · "Открыть" -----
        // Только «закрыть»: кружок слева (macOS) или крестик справа (Windows) — по настройке.
        var caption = new CaptionButtons { ShowMinimize = false, ShowMaximize = false, MacMargin = new Thickness(16, 17, 0, 0) };

        _openButton = new Button { Content = L.T("Открыть"), Style = (Style)FindResource("MacButton"), Padding = new Thickness(12, 3, 12, 4), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        WindowChrome.SetIsHitTestVisibleInChrome(_openButton, true);
        _openButton.Click += (_, _) =>
        {
            if (_entry == null) return;
            if (_entry.IsArchived || _entry.IsArchiveFile)
            {
                var archived = _entry;
                Close();
                _owner.Open(archived);
                return;
            }
            if (_entry.IsFolder)
            {
                // Папку — открываем прямо здесь, в Проводнике.
                var target = _entry.Path;
                Close();
                _owner.Navigate(target);
                return;
            }
            try { Process.Start(new ProcessStartInfo(_entry.Path) { UseShellExecute = true }); } catch { /* ignore */ }
            Close();
        };

        _title.FontWeight = FontWeights.SemiBold;
        _title.HorizontalAlignment = HorizontalAlignment.Center;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _subtitle.FontSize = 11.5;
        _subtitle.HorizontalAlignment = HorizontalAlignment.Center;
        _subtitle.SetResourceReference(TextBlock.ForegroundProperty, "Theme.SubText");
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(80, 0, 80, 0) };
        titles.Children.Add(_title);
        titles.Children.Add(_subtitle);

        var header = new Grid { Height = 46 };
        header.Children.Add(titles);
        header.Children.Add(caption);
        _openButton.HorizontalAlignment = HorizontalAlignment.Right;
        header.Children.Add(_openButton);
        // Крестик в стиле Windows стоит справа — кнопка «Открыть» сдвигается левее.
        void PlaceOpen() => _openButton.Margin = new Thickness(0, 0, 14 + caption.ReservedRight, 0);
        caption.StyleChanged += _ => PlaceOpen();
        caption.Loaded += (_, _) => PlaceOpen();

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(_body);
        var chrome = new Border { Child = root };
        // Непрозрачный фон: сквозь полупрозрачный просвечивали бы системные кнопки окна.
        chrome.SetResourceReference(Border.BackgroundProperty, "Theme.WindowBg");
        Content = chrome;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Glass.PrepareTransparent(this);
            Glass.SetDarkFrame(hwnd, ThemeManager.IsDark);
            Glass.SetRoundCorners(hwnd, true);
            Glass.SetBackdrop(hwnd, SettingsStore.Current.Appearance.Glass ? 3 : 2);
        };
        PreviewKeyDown += OnKey;
        Closed += (_, _) => StopMedia();
        Closed += (_, _) => _folderView?.Cancel();
        Closed += (_, _) => ForgetExtracted();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Space:
            case Key.Escape:
                Close();
                e.Handled = true;
                return;
            case Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.Enter:
                // Листаем файлы прямо отсюда: выделение в Проводнике сдвигается, просмотр обновляется.
                if (_body.Content is TextBox && key is Key.Up or Key.Down or Key.Home or Key.End) return;
                e.Handled = _owner.HandleKey(key, Keyboard.Modifiers);
                if (key == Key.Enter) Close();
                return;
        }
    }

    public void ShowEntry(FileEntry entry)
    {
        if (_entry == entry && _body.Content != null) return;
        _entry = entry;
        int token = ++_token;
        StopMedia();
        _folderView?.Cancel();
        _folderView = null;
        ForgetExtracted();
        _title.Text = entry.Name;
        _subtitle.Text = entry.IsFolder ? entry.Kind : $"{entry.Kind} — {entry.SizeText}";
        _openButton.Visibility = entry.IsTrashed ? Visibility.Collapsed : Visibility.Visible;

        if (entry.IsArchived) ShowArchived(entry, token);
        else ShowContent(entry, token);
    }

    private void ShowContent(FileEntry entry, int token)
    {
        string ext = entry.Extension;
        if (entry.IsFolder) _body.Content = _folderView = new QuickLookFolder(entry, _owner, Close);
        else if (ImageExt.Contains(ext)) ShowImage(entry, token);
        else if (MediaExt.Contains(ext)) ShowMedia(entry, token);
        else if (TextExt.Contains(ext) || (ext.Length == 0 && entry.Size is >= 0 and < 2_000_000)) ShowText(entry, token);
        else ShowInfo(entry, token);
    }

    // ----- Файл внутри архива: распаковываем только его, во временную папку -----

    private const long ArchivedPreviewLimit = 200_000_000;
    private CancellationTokenSource? _extractCts;
    private string? _extracted;

    private async void ShowArchived(FileEntry entry, int token)
    {
        var node = entry.Archived!;
        if (node.IsFolder)
        {
            _body.Content = InfoPanel(entry, token, $"{FileOperations.Plural(node.FileCount, L.T("файл"), L.T("файла"), L.T("файлов"))}, {FileOperations.FormatSize(node.Size)}");
            return;
        }
        string ext = entry.Extension;
        bool previewable = ImageExt.Contains(ext) || MediaExt.Contains(ext) || TextExt.Contains(ext) || IconLoader.ThumbnailExtensions.Contains(ext) ||
                           ext.Length == 0 && node.Size < 2_000_000;
        if (!ArchivePath.TrySplit(entry.Path, out var archive, out var inner)) return;
        bool locked = node.Entry!.Encrypted && !ArchivePasswords.IsKnown(archive);
        _body.Content = InfoPanel(entry, token,
            locked ? L.T("Файл защищён паролем. Откройте его, чтобы ввести пароль.")
            : previewable && node.Size > ArchivedPreviewLimit ? L.T("Файл слишком большой для просмотра прямо из архива.") : null);
        if (!previewable || locked || node.Size > ArchivedPreviewLimit) return;

        var cts = _extractCts = new CancellationTokenSource();
        string dir = _extracted = ArchiveTemp.NewFolder();
        string? file = null;
        try
        {
            file = await Task.Run(() =>
            {
                var index = ArchiveCache.Get(archive, cts.Token);
                return ArchiveExtractor.Extract(index, ArchiveExtractor.Select(index, new[] { inner }), dir, null, new ArchiveProgress(), cts.Token).Created.FirstOrDefault();
            });
        }
        catch { /* остаются значок и сведения */ }
        if (token == _token && IsVisible && file != null) ShowContent(FileEntry.From(new FileInfo(file)), token);
        else if (token != _token || !IsVisible) _ = Task.Run(() => ArchiveTemp.Delete(dir)); // уже смотрят другое
    }

    private void ForgetExtracted()
    {
        _extractCts?.Cancel();
        _extractCts = null;
        if (_extracted is { } dir) _ = Task.Run(() => ArchiveTemp.Delete(dir));
        _extracted = null;
    }

    // ----- Картинка -----

    private async void ShowImage(FileEntry entry, int token)
    {
        var img = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(14, 0, 14, 14), Source = entry.Icon };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        _body.Content = img;

        ImageSource? full = await Task.Run(() =>
        {
            try
            {
                using var fs = File.OpenRead(entry.Path);
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = fs;
                bi.DecodePixelWidth = 2400; // огромные фото не съедают память
                bi.EndInit();
                bi.Freeze();
                return (ImageSource)bi;
            }
            catch
            {
                return null;
            }
        });
        full ??= await FinderIcons.ThumbnailAsync(entry.Path, 1024);
        if (token != _token) return;
        if (full != null)
        {
            img.Source = full;
            if (full is BitmapSource bs && bs.PixelWidth > 0)
            {
                // Реальный размер картинки (декодировали уменьшенную — пересчитываем пропорцию).
                var (w, h) = await Task.Run(() => PixelSize(entry.Path));
                if (token == _token && w > 0) _subtitle.Text = $"{w} × {h} — {entry.SizeText}";
            }
        }
    }

    private static (int W, int H) PixelSize(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var frame = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            return (frame.PixelWidth, frame.PixelHeight);
        }
        catch
        {
            return (0, 0);
        }
    }

    // ----- Видео и музыка -----

    private void ShowMedia(FileEntry entry, int token)
    {
        bool audio = entry.Extension.ToLowerInvariant() is ".mp3" or ".wav" or ".m4a" or ".wma" or ".aac" or ".flac" or ".ogg";
        var media = new MediaElement
        {
            Source = new Uri(entry.Path), LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
            Stretch = Stretch.Uniform, Margin = new Thickness(14, 0, 14, 14),
        };
        bool paused = false;
        media.MouseLeftButtonUp += (_, _) =>
        {
            if (paused) media.Play(); else media.Pause();
            paused = !paused;
        };
        media.MediaFailed += (_, _) =>
        {
            if (token == _token) ShowInfo(entry, token);
        };
        _media = media;

        if (audio)
        {
            // У музыки нет картинки — показываем обложку/иконку, а плеер играет за кадром.
            var grid = new Grid();
            grid.Children.Add(InfoPanel(entry, token, L.T("Нажмите пробел, чтобы закрыть. Музыка играет, пока открыт просмотр.")));
            media.Width = 0;
            media.Height = 0;
            grid.Children.Add(media);
            _body.Content = grid;
        }
        else _body.Content = media;
        media.Play();
    }

    private void StopMedia()
    {
        if (_media == null) return;
        try
        {
            _media.Stop();
            _media.Close();
        }
        catch { /* ignore */ }
        _media = null;
    }

    // ----- Текст и код -----

    private async void ShowText(FileEntry entry, int token)
    {
        var box = new TextBox
        {
            IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5, Padding = new Thickness(18, 4, 18, 14),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            TextWrapping = TextWrapping.NoWrap, Text = "",
        };
        box.SetResourceReference(TextBox.ForegroundProperty, "Theme.Text");
        box.SetResourceReference(TextBox.SelectionBrushProperty, "Theme.Accent");
        _body.Content = box;

        string? text = await Task.Run(() => ReadText(entry.Path));
        if (token != _token) return;
        if (text == null) ShowInfo(entry, token);
        else box.Text = text;
    }

    private static string? ReadText(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var buf = new byte[(int)Math.Min(fs.Length, 400_000)];
            int n = fs.Read(buf, 0, buf.Length);
            if (buf.Take(Math.Min(n, 4000)).Count(b => b == 0) > 8) return null; // это не текст

            string text;
            if (n >= 2 && (buf[0] == 0xFF && buf[1] == 0xFE || buf[0] == 0xFE && buf[1] == 0xFF) || n >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF)
            {
                using var reader = new StreamReader(new MemoryStream(buf, 0, n), detectEncodingFromByteOrderMarks: true);
                text = reader.ReadToEnd();
            }
            else
            {
                // Без метки: пробуем UTF-8, иначе — кириллическая кодировка Windows.
                try { text = new UTF8Encoding(false, true).GetString(buf, 0, n); }
                catch (DecoderFallbackException) { text = Encoding.GetEncoding(1251).GetString(buf, 0, n); }
            }
            if (fs.Length > n) text += L.T("\n\n… (показано начало файла)");
            return text;
        }
        catch
        {
            return null;
        }
    }

    // ----- Остальное: крупная иконка и сведения -----

    private void ShowInfo(FileEntry entry, int token) => _body.Content = InfoPanel(entry, token, null);

    private FrameworkElement InfoPanel(FileEntry entry, int token, string? note)
    {
        var img = new Image { Width = 220, Height = 220, Source = entry.Icon, Margin = new Thickness(0, 0, 0, 18) };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        if (!entry.IsFolder && !entry.IsArchived)
            _ = FinderIcons.ThumbnailAsync(entry.Path, 512).ContinueWith(t =>
            {
                if (token == _token && t.Result != null) img.Source = t.Result;
            }, TaskScheduler.FromCurrentSynchronizationContext());

        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(20, 0, 20, 40) };
        sp.Children.Add(img);
        sp.Children.Add(new TextBlock { Text = entry.Name, FontSize = 18, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        var details = new TextBlock { FontSize = 12.5, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 6, 0, 0), LineHeight = 20 };
        details.SetResourceReference(TextBlock.ForegroundProperty, "Theme.SubText");
        details.Text = entry.IsFolder ? entry.Kind : $"{entry.Kind} — {entry.SizeText}";
        details.Text += L.F("\nИзменён: {0}", entry.ModifiedText);
        if (note != null) details.Text += "\n\n" + note;
        sp.Children.Add(details);

        if (entry.IsArchiveFile)
            _ = Task.Run(() => ArchiveCache.Get(entry.Path)).ContinueWith(t =>
            {
                if (token == _token && t.IsCompletedSuccessfully)
                    details.Text += "\n" + L.F("Внутри {0}, {1}", FileOperations.Plural(t.Result.FileCount, L.T("файл"), L.T("файла"), L.T("файлов")), FileOperations.FormatSize(t.Result.TotalSize));
            }, TaskScheduler.FromCurrentSynchronizationContext());

        if (entry.IsFolder && !entry.IsDrive && !entry.IsArchived)
        {
            // Сколько внутри — считаем в фоне.
            _ = Task.Run(() =>
            {
                try { return Directory.EnumerateFileSystemEntries(entry.Path).Take(100_000).Count(); }
                catch { return -1; }
            }).ContinueWith(t =>
            {
                if (token == _token && t.Result >= 0)
                    details.Text = L.F("Папка — {0}\nИзменена: {1}", FileOperations.Plural(t.Result, L.T("объект"), L.T("объекта"), L.T("объектов")), entry.ModifiedText);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        return sp;
    }
}
