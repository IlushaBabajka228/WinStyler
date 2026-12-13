using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Ellipse = System.Windows.Shapes.Ellipse;
using Rectangle = System.Windows.Shapes.Rectangle;
using System.Windows.Threading;
using WinStyler.Core.Archives;
using WinStyler.Core.Controls;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Finder;

/// <summary>
/// То, чего нет в Проводнике Windows: панель сведений, цветные теги, размеры папок,
/// быстрые действия, "пружинящие" папки при перетаскивании. Плюс анимации и запоминание окна.
/// </summary>
public partial class FinderWindow
{
    // =====================================================================
    //  Панель сведений (Ctrl+Shift+P)
    // =====================================================================

    private readonly DispatcherTimer _infoTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private CancellationTokenSource? _infoCts;

    private void InitInfo()
    {
        _infoTimer.Tick += (_, _) =>
        {
            _infoTimer.Stop();
            UpdateInfoPane();
        };
        TagStore.Changed += OnTagsChanged;
        Closed += (_, _) =>
        {
            TagStore.Changed -= OnTagsChanged;
            _sizesCts?.Cancel();
            _infoCts?.Cancel();
            SavePlacement();
        };
        ApplyInfoPane();
    }

    private void ApplyInfoPane()
    {
        InfoPane.Visibility = X.ShowInfoPane ? Visibility.Visible : Visibility.Collapsed;
        InfoPane.Width = Math.Clamp(X.InfoPaneWidth, 220, 420);
        InfoButton.Tag = X.ShowInfoPane ? "on" : null;
        if (X.ShowInfoPane) UpdateInfoPane();
    }

    private void ToggleInfoPane()
    {
        X.ShowInfoPane = !X.ShowInfoPane;
        SettingsStore.SaveSoon();
        ApplyInfoPane();
    }

    private void Info_Click(object sender, RoutedEventArgs e) => ToggleInfoPane();

    private void InfoGrip_DragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e) =>
        InfoPane.Width = Math.Clamp(InfoPane.ActualWidth - e.HorizontalChange, 220, 420);

    private void InfoGrip_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        X.InfoPaneWidth = InfoPane.ActualWidth;
        SettingsStore.SaveSoon();
    }

    /// <summary>Выделение поменялось — обновим панель чуть погодя (не на каждый шаг стрелкой).</summary>
    private void ScheduleInfo()
    {
        if (InfoPane.Visibility != Visibility.Visible) return;
        _infoTimer.Stop();
        _infoTimer.Start();
    }

    private void UpdateInfoPane()
    {
        if (InfoPane.Visibility != Visibility.Visible) return;
        _infoCts?.Cancel();
        _infoCts = new CancellationTokenSource();
        var sel = Selected;
        FrameworkElement content;
        if (sel.Count == 1) content = BuildInfo(sel[0], 210, _infoCts.Token);
        else if (sel.Count > 1) content = BuildMultiInfo(sel, _infoCts.Token);
        else content = BuildFolderInfo(_infoCts.Token);
        InfoHost.Content = content;
    }

    /// <summary>Сведения о файле или папке. Используется и в панели сведений, и в колонке предпросмотра.</summary>
    private FrameworkElement BuildInfo(FileEntry entry, double previewSize, CancellationToken ct, bool computeSize = true)
    {
        var panel = new StackPanel { Margin = new Thickness(18, 18, 18, 22) };

        // Большой предпросмотр с тенью
        var image = new Image { MaxWidth = previewSize, MaxHeight = previewSize, Stretch = Stretch.Uniform };
        image.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding(nameof(FileEntry.Icon)) { Source = entry }); // значок может загрузиться позже
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var frame = new Border
        {
            Child = image, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 16),
            Height = previewSize, MaxWidth = previewSize,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.22, Direction = 270 },
        };
        panel.Children.Add(frame);
        if ((!entry.IsFolder || entry.IsDrive) && !entry.IsArchived)
            _ = FinderIcons.ThumbnailAsync(entry.Path, (int)(previewSize * 2)).ContinueWith(t =>
            {
                if (!ct.IsCancellationRequested && t.Result != null) image.Source = t.Result;
            }, TaskScheduler.FromCurrentSynchronizationContext());

        panel.Children.Add(new TextBlock
        {
            Text = entry.DisplayName, FontSize = 15, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 3),
        });
        var subtitle = new TextBlock
        {
            Text = entry.IsFolder ? entry.Kind : $"{entry.Kind} — {entry.SizeText}", TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 12),
        }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText");
        panel.Children.Add(subtitle);

        // Цветные теги
        if (!entry.IsDrive && !entry.IsArchived && !Places.IsVirtual(entry.Path))
        {
            var tags = TagDots(new[] { entry.Path }, 15, center: true);
            tags.Margin = new Thickness(0, 0, 0, 14);
            panel.Children.Add(tags);
        }

        // Быстрые действия
        var actions = QuickActionsFor(new List<FileEntry> { entry }).ToList();
        if (actions.Count > 0)
        {
            var wrap = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 14) };
            foreach (var (glyph, title, act) in actions) wrap.Children.Add(ActionPill(glyph, title, act));
            panel.Children.Add(wrap);
        }

        panel.Children.Add(SectionHeader(L.T("Информация")));
        var rows = new StackPanel();
        panel.Children.Add(rows);

        void Row(string label, string value)
        {
            var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(new TextBlock { Text = label, FontSize = 12, Margin = new Thickness(0, 0, 12, 0) }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText"));
            var v = new TextBlock { Text = value, FontSize = 12, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right };
            Grid.SetColumn(v, 1);
            g.Children.Add(v);
            rows.Children.Add(g);
        }

        if (entry.IsDrive)
        {
            try
            {
                var d = new DriveInfo(entry.Path);
                if (d.IsReady)
                {
                    Row(L.T("Всего"), FileOperations.FormatSize(d.TotalSize));
                    Row(L.T("Свободно"), FileOperations.FormatSize(d.AvailableFreeSpace));
                    Row(L.T("Занято"), FileOperations.FormatSize(d.TotalSize - d.TotalFreeSpace));
                    Row(L.T("Файловая система"), d.DriveFormat);
                    rows.Children.Add(UsageBar((d.TotalSize - d.TotalFreeSpace) / (double)d.TotalSize));
                }
            }
            catch { /* ignore */ }
            return Scrollable(panel);
        }

        if (entry.Archived is { } node)
        {
            // Всё известно из оглавления архива — распаковывать не нужно.
            Row(L.T("Размер"), FileOperations.FormatSize(node.Size));
            if (node.IsFolder) Row(L.T("Файлов внутри"), node.FileCount.ToString("N0", FileOperations.Ru));
            if (node.PackedSize > 0) Row(L.T("В архиве занимает"), FileOperations.FormatSize(node.PackedSize));
            if (node.Modified != default) Row(L.T("Изменён"), FileOperations.FormatDate(node.Modified));
            Row(L.T("Где"), Shown(Path.GetDirectoryName(entry.Path)!));
            return Scrollable(panel);
        }

        try
        {
            FileSystemInfo fi = entry.IsFolder ? new DirectoryInfo(entry.Path) : new FileInfo(entry.Path);
            if (entry.IsFolder && computeSize)
            {
                // Размер папки считаем в фоне — Проводник Windows этого не показывает.
                var sizeText = new TextBlock { Text = L.T("Расчёт…"), FontSize = 12, TextAlignment = TextAlignment.Right };
                var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.Children.Add(new TextBlock { Text = L.T("Размер"), FontSize = 12 }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText"));
                Grid.SetColumn(sizeText, 1);
                g.Children.Add(sizeText);
                rows.Children.Add(g);
                string path = entry.Path;
                _ = Task.Run(() => FolderSizes.Compute(path, ct), ct).ContinueWith(t =>
                {
                    if (t.IsCompletedSuccessfully && !ct.IsCancellationRequested)
                    {
                        sizeText.Text = $"{FileOperations.FormatSize(t.Result.Size)}, {FileOperations.Plural(t.Result.Count, L.T("объект"), L.T("объекта"), L.T("объектов"))}";
                        entry.Size = t.Result.Size;
                    }
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }
            else if (!entry.IsFolder) Row(L.T("Размер"), L.F("{0} ({1:N0} байт)", FileOperations.FormatSize(entry.Size), entry.Size).Replace(' ', ' '));

            if (!entry.IsFolder && QuickActions.IsImage(entry.Path) && QuickActions.PixelSize(entry.Path) is { } px)
                Row(L.T("Разрешение"), $"{px.W} × {px.H}");
            Row(L.T("Создан"), FileOperations.FormatDate(fi.CreationTime));
            Row(L.T("Изменён"), FileOperations.FormatDate(fi.LastWriteTime));
            Row(L.T("Открыт"), FileOperations.FormatDate(fi.LastAccessTime));
            Row(L.T("Где"), Path.GetDirectoryName(entry.Path.TrimEnd('\\')) ?? "");
            if (entry.IsArchiveFile)
                _ = Task.Run(() => ArchiveCache.Get(entry.Path, ct), ct).ContinueWith(t =>
                {
                    if (!t.IsCompletedSuccessfully || ct.IsCancellationRequested) return;
                    Row(L.T("Файлов внутри"), t.Result.FileCount.ToString("N0", FileOperations.Ru));
                    Row(L.T("После распаковки"), FileOperations.FormatSize(t.Result.TotalSize));
                }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        catch { /* файл исчез */ }
        return Scrollable(panel);
    }

    private FrameworkElement BuildMultiInfo(List<FileEntry> sel, CancellationToken ct)
    {
        var panel = new StackPanel { Margin = new Thickness(18, 22, 18, 22) };

        // "Стопка" из первых трёх значков, как в Finder
        var stack = new Grid { Width = 150, Height = 130, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 14) };
        int n = Math.Min(3, sel.Count);
        for (int i = n - 1; i >= 0; i--)
        {
            var img = new Image { Source = sel[i].Icon, Width = 96, Height = 96 };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            img.RenderTransform = new TransformGroup
            {
                Children = { new RotateTransform((i - (n - 1) / 2.0) * 9, 48, 96), new TranslateTransform((i - (n - 1) / 2.0) * 16, 0) },
            };
            stack.Children.Add(img);
        }
        panel.Children.Add(stack);

        panel.Children.Add(new TextBlock
        {
            Text = $"{FileOperations.Plural(sel.Count, L.T("объект"), L.T("объекта"), L.T("объектов"))}", FontSize = 15, FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 3),
        });
        var size = new TextBlock { FontSize = 12, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 14) }
            .WithResource(TextBlock.ForegroundProperty, "Theme.SubText");
        panel.Children.Add(size);
        size.Text = L.T("Расчёт…");
        long archived = sel.Where(s => s.IsArchived).Aggregate(0L, (sum, s) => ArchiveIndex.Sum(sum, s.Archived!.Size));
        var paths = sel.Where(s => !s.IsDrive && !s.IsArchived).Select(s => s.Path).ToList();
        _ = Task.Run(() =>
        {
            long total = archived;
            foreach (var p in paths)
            {
                ct.ThrowIfCancellationRequested();
                if (File.Exists(p)) total += new FileInfo(p).Length;
                else if (Directory.Exists(p)) total += FolderSizes.Compute(p, ct).Size;
            }
            return total;
        }, ct).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && !ct.IsCancellationRequested) size.Text = L.T("Всего ") + FileOperations.FormatSize(t.Result);
        }, TaskScheduler.FromCurrentSynchronizationContext());

        if (paths.Count > 0)
        {
            var tags = TagDots(paths, 15, center: true);
            tags.Margin = new Thickness(0, 0, 0, 14);
            panel.Children.Add(tags);
        }

        var wrap = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var (glyph, title, act) in QuickActionsFor(sel)) wrap.Children.Add(ActionPill(glyph, title, act));
        panel.Children.Add(wrap);
        return Scrollable(panel);
    }

    private FrameworkElement BuildFolderInfo(CancellationToken ct)
    {
        string folder = CurrentFolder;
        if (Places.IsVirtual(folder) || IsSearching)
        {
            var hint = new TextBlock
            {
                Text = L.T("Выберите файл, чтобы увидеть сведения о нём"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                Margin = new Thickness(24, 60, 24, 0), FontSize = 12.5,
            }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText");
            return hint;
        }
        if (ArchivePath.TrySplit(folder, out var archive, out var inner))
        {
            if (inner.Length == 0) return BuildInfo(FileEntry.From(new FileInfo(archive)), 150, ct);
            if (ArchiveCache.Peek(archive)?.Find(inner) is { } node) return BuildInfo(FileEntry.FromArchive(archive, node), 150, ct);
        }
        var entry = new FileEntry { Path = folder, Name = Places.DisplayName(folder), IsFolder = true, IsDrive = folder.TrimEnd('\\').Length <= 2 };
        return BuildInfo(entry, 150, ct, computeSize: false);
    }

    private static ScrollViewer Scrollable(FrameworkElement content) =>
        new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };

    private static TextBlock SectionHeader(string text) =>
        new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 4) };

    private static FrameworkElement UsageBar(double fill)
    {
        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 8, 0, 0) };
        track.SetResourceReference(Border.BackgroundProperty, "Theme.SliderTrack");
        var bar = new Border { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
        if (fill > 0.9) bar.Background = TagStore.Brush(TagColor.Red);
        else bar.SetResourceReference(Border.BackgroundProperty, "Theme.Accent");
        track.Child = bar;
        track.SizeChanged += (_, _) => bar.Width = Math.Max(6, track.ActualWidth * Math.Clamp(fill, 0, 1));
        return track;
    }

    /// <summary>Кнопка-"таблетка" быстрого действия.</summary>
    private FrameworkElement ActionPill(string glyph, string title, Action act)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        content.Children.Add(new TextBlock { Text = title, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        var pill = new Border
        {
            Child = content, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 4, 11, 5), Margin = new Thickness(3),
            Cursor = Cursors.Hand, ToolTip = title,
        };
        pill.SetResourceReference(Border.BackgroundProperty, "Theme.Field");
        pill.MouseEnter += (_, _) => pill.SetResourceReference(Border.BackgroundProperty, "Theme.Hover");
        pill.MouseLeave += (_, _) => pill.SetResourceReference(Border.BackgroundProperty, "Theme.Field");
        pill.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            act();
        };
        return pill;
    }

    // =====================================================================
    //  Цветные теги
    // =====================================================================

    /// <summary>Ряд цветных кружков: залитый — тег стоит, клик — поставить/снять (как в меню Finder).</summary>
    private FrameworkElement TagDots(IReadOnlyCollection<string> paths, double size, bool center, Action? afterClick = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left };
        foreach (var c in TagStore.All)
        {
            bool all = paths.All(p => TagStore.Get(p).Contains(c));
            bool some = !all && paths.Any(p => TagStore.Get(p).Contains(c));
            var brush = TagStore.Brush(c);
            var dot = new Grid { Width = size + 6, Height = size + 6, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = TagStore.Name(c) };
            var circle = new Ellipse
            {
                Width = size, Height = size, Stroke = brush, StrokeThickness = 1.6,
                Fill = all ? brush : Brushes.Transparent,
            };
            dot.Children.Add(circle);
            if (all)
                dot.Children.Add(new TextBlock
                {
                    Text = "✓", Foreground = Brushes.White, FontSize = size * 0.62, FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 1),
                });
            else if (some)
                dot.Children.Add(new Rectangle { Width = size * 0.5, Height = 1.8, Fill = brush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            dot.MouseEnter += (_, _) => circle.RenderTransform = new ScaleTransform(1.15, 1.15, size / 2, size / 2);
            dot.MouseLeave += (_, _) => circle.RenderTransform = null;
            dot.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                TagStore.Toggle(paths, c);
                afterClick?.Invoke();
            };
            row.Children.Add(dot);
        }
        return row;
    }

    private void OnTagsChanged()
    {
        foreach (var e in _all.Concat(_items).Concat(_columns.SelectMany(c => c.Entries))) e.RefreshTags();
        BuildSidebar();
        // В папке-теге набор файлов мог поменяться.
        if (Places.TagOf(_path) != null && !IsSearching) LoadFolder(keepSelection: true);
        UpdateInfoPane();
    }

    // =====================================================================
    //  Размеры папок в "Списке"
    // =====================================================================

    private CancellationTokenSource? _sizesCts;

    /// <summary>Посчитать размеры папок в фоне — по одной, начиная с верхних.</summary>
    private void StartFolderSizes()
    {
        _sizesCts?.Cancel();
        if (!X.FolderSizes || Effective != FinderView.List) return;
        var folders = _items.Where(i => i.IsFolder && !i.IsDrive && !i.IsArchived && i.Size < 0).ToList();
        if (folders.Count == 0) return;

        // Что уже в кэше — показываем сразу.
        foreach (var f in folders)
            if (FolderSizes.TryGet(f.Path, out long s, out int n)) { f.Size = s; f.ItemCount = n; }
        folders.RemoveAll(f => f.Size >= 0);
        if (folders.Count == 0) return;

        var cts = _sizesCts = new CancellationTokenSource();
        var ct = cts.Token;
        var thread = new Thread(() =>
        {
            foreach (var f in folders)
            {
                if (ct.IsCancellationRequested) return;
                try
                {
                    var (size, count) = FolderSizes.Compute(f.Path, ct);
                    Dispatcher.BeginInvoke(() =>
                    {
                        f.Size = size;
                        f.ItemCount = count;
                    });
                }
                catch (OperationCanceledException) { return; }
            }
            Dispatcher.BeginInvoke(() =>
            {
                if (!ct.IsCancellationRequested && X.SortBy == FinderSort.Size) ApplySort();
                UpdateStatus();
            });
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "FinderFolderSizes" };
        thread.Start();
    }

    // =====================================================================
    //  Быстрые действия
    // =====================================================================

    /// <param name="archives">false — без действий с архивами (в меню у них свой раздел).</param>
    private IEnumerable<(string Glyph, string Title, Action Act)> QuickActionsFor(List<FileEntry> sel, bool archives = true)
    {
        if (sel.Any(s => s.IsArchived))
        {
            if (archives) yield return (FolderGlyph, L.T("Распаковать…"), ExtractSelected);
            yield break;
        }
        var files = sel.Where(s => !s.IsDrive && !Places.IsVirtual(s.Path)).ToList();
        if (files.Count == 0) yield break;

        if (files.Count == 1 && !files[0].IsFolder)
        {
            var f = files[0];
            if (QuickActions.IsImage(f.Path))
            {
                yield return ("", L.T("Повернуть влево"), () => RunQuick(() => QuickActions.Rotate(f.Path, clockwise: false), f.Path));
                yield return ("", L.T("Повернуть вправо"), () => RunQuick(() => QuickActions.Rotate(f.Path, clockwise: true), f.Path));
                if (!f.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
                    yield return ("", L.T("В PNG"), () => RunQuick(() => QuickActions.Convert(f.Path, ".png")));
                if (!f.Extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) && !f.Extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
                    yield return ("", L.T("В JPEG"), () => RunQuick(() => QuickActions.Convert(f.Path, ".jpg")));
                yield return ("", L.T("Сделать обоями"), () =>
                {
                    if (!QuickActions.SetWallpaper(f.Path)) Alert(L.T("Не удалось установить обои."));
                });
            }
            if (archives && f.IsArchiveFile) yield return (FolderGlyph, L.T("Распаковать"), () => ExtractSmart(f.Path));
        }
        if (ConvertibleFiles(sel) is { } conv)
            yield return ("\uE8AB", L.T("Конвертировать"), () => ShowConvertMenu(conv));
        if (files.Count > 1 && files.All(x => Converter.IsImage(x.Path)))
            yield return ("\uEA90", L.T("Объединить в PDF"), () => RunQuick(() => Converter.ImagesToPdf(files.Select(x => x.Path).ToList())));
        if (archives) yield return ("", L.T("Сжать в ZIP"), () => CompressHere(files.Select(x => x.Path).ToList()));
        if (files.Count > 1 && !IsSearching)
            yield return ("", L.T("Переименовать…"), () => BatchRename(files));
    }

    /// <summary>Выполнить действие в фоне; результат (новый файл) — выделить.</summary>
    private async void RunQuick(Func<Task<string>> work)
    {
        Cursor = Cursors.Wait;
        try
        {
            string result = await work();
            FinderIcons.Clear();
            SelectAfterChange(result);
        }
        catch (Exception ex)
        {
            Alert(L.F("Не получилось:\n{0}", ex.Message));
        }
        finally
        {
            Cursor = null;
        }
    }

    private async void RunQuick(Func<Task> work, string changed)
    {
        Cursor = Cursors.Wait;
        try
        {
            await work();
            FinderIcons.Clear(); // миниатюра поменялась
            SelectAfterChange(changed);
        }
        catch (Exception ex)
        {
            Alert(L.F("Не получилось:\n{0}", ex.Message));
        }
        finally
        {
            Cursor = null;
        }
    }

    private void SelectAfterChange(string path)
    {
        if (IsSearching) return;
        if (Effective == FinderView.Columns)
        {
            RefreshColumn(ActiveColumn);
            return;
        }
        LoadFolder(select: path);
    }

    private void BatchRename(List<FileEntry> files)
    {
        var dlg = new BatchRenameWindow(files.Select(f => f.Path).ToList()) { Owner = this };
        if (dlg.ShowDialog() == true) Refresh();
    }

    private void NewTextFile()
    {
        if (!CanWriteHere || InArchive) return;
        try
        {
            string path = QuickActions.NewTextFile(CurrentFolder);
            _pendingRename = path;
            if (Effective == FinderView.Columns) RefreshColumn(ActiveColumn);
            else LoadFolder(select: path);
        }
        catch (Exception ex)
        {
            Alert(L.F("Не удалось создать файл:\n{0}", ex.Message));
        }
    }

    // =====================================================================
    //  "Пружинящие" папки: держите файл над папкой — она откроется
    // =====================================================================

    private readonly DispatcherTimer _springTimer = new() { Interval = TimeSpan.FromMilliseconds(850) };
    private FileEntry? _springTarget;

    private void InitSpring()
    {
        _springTimer.Tick += (_, _) =>
        {
            _springTimer.Stop();
            if (_springTarget is not { } target) return;
            _springTarget = null;
            SetDropTarget(null);
            if (Effective == FinderView.Columns)
            {
                int ci = _columns.FindIndex(c => !c.IsPreview && c.Entries.Contains(target));
                if (ci >= 0)
                {
                    SetActiveColumn(ci);
                    SelectOnly(target);
                }
            }
            else Navigate(target.Path);
        };
    }

    /// <summary>Вызывается при перетаскивании над папкой (null — не над папкой).</summary>
    private void SpringOver(FileEntry? folder)
    {
        if (folder == _springTarget) return;
        _springTimer.Stop();
        _springTarget = folder;
        if (folder != null) _springTimer.Start();
    }

    // =====================================================================
    //  Анимация перехода между папками
    // =====================================================================

    private int _navDirection; // 1 — вглубь, -1 — назад, 0 — без сдвига

    private void AnimateContent()
    {
        if (!IsLoaded) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease };
        ContentHost.BeginAnimation(OpacityProperty, fade);
        if (_navDirection != 0)
        {
            var shift = new TranslateTransform();
            ContentHost.RenderTransform = shift;
            shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(18 * _navDirection, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
        }
        _navDirection = 0;
    }

    // =====================================================================
    //  Окно запоминает размер и положение
    // =====================================================================

    private void RestorePlacement(bool cascade)
    {
        Width = Math.Max(MinWidth, X.WindowWidth);
        Height = Math.Max(MinHeight, X.WindowHeight);
        var area = SystemParameters.WorkArea;
        if (!cascade && X.WindowLeft is { } l && X.WindowTop is { } t &&
            l > SystemParameters.VirtualScreenLeft - 50 && t > SystemParameters.VirtualScreenTop - 10 &&
            l + 100 < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&
            t + 60 < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = l;
            Top = t;
        }
        else
        {
            Width = Math.Min(Width, area.Width - 40);
            Height = Math.Min(Height, area.Height - 40);
        }
        if (X.WindowMaximized && !cascade) Loaded += (_, _) => WindowState = WindowState.Maximized;
    }

    private void SavePlacement()
    {
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (r.IsEmpty || r.Width < 100) return;
        X.WindowLeft = r.Left;
        X.WindowTop = r.Top;
        X.WindowWidth = r.Width;
        X.WindowHeight = r.Height;
        X.WindowMaximized = WindowState == WindowState.Maximized;
        SettingsStore.Save(); // сразу: окно может закрываться вместе с приложением
    }
}
