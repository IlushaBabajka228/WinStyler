using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WinStyler.Core.Archives;
using WinStyler.Core.Controls;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Finder;

/// <summary>
/// Проводник в стиле Finder из macOS.
/// Этот файл — навигация, загрузка папок, боковая панель и строка пути;
/// виды и выделение — в FinderWindow.Views.cs; действия с файлами — в FinderWindow.Actions.cs;
/// архивы — в FinderWindow.Archive.cs.
/// </summary>
public partial class FinderWindow : Window
{
    private static ExplorerSettings X => SettingsStore.Current.Explorer;

    private string _path = Places.Home;                 // текущая папка (в "Колонках" — корневая)
    private readonly List<string> _back = new(), _forward = new();
    private List<FileEntry> _all = new();               // всё содержимое папки
    private List<FileEntry> _items = new();             // то, что показано (отсортировано / найдено)
    private CancellationTokenSource? _loadCts;
    private FileSystemWatcher? _watcher;
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private string? _watchedPath;
    private string? _pendingRename;
    private bool _ready;

    public FinderWindow(string? path = null, bool restorePlacement = true)
    {
        Resources["Finder.IconSize"] = X.IconSize;
        Resources["Finder.CellWidth"] = 110.0;
        Resources["Finder.CellHeight"] = X.IconSize + 66;
        ApplyColumnWidths();
        InitializeComponent();
        PlaceToolbar();
        Caption.StyleChanged += _ => PlaceToolbar();
        Caption.Loaded += (_, _) => PlaceToolbar();
        RestorePlacement(cascade: !restorePlacement);

        // Режим "Прозрачный": окно без системной подложки (иначе Windows заливает прозрачное чёрным).
        // Включается только при создании окна — при смене режима окна переоткрываются (Finder.ReopenAll).
        Layered = X.Style.Mode == SurfaceMode.Transparent;
        if (Layered)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
        }
        ApplyCorners();
        if (Layered) Root.SizeChanged += (_, _) => ApplyCorners();

        FileEntry.ShowExtensions = X.ShowExtensions;
        SidebarColumn.Width = new GridLength(Math.Clamp(X.SidebarWidth, 150, 360));
        IconSizeSlider.Value = X.IconSize;
        BuildListHeader();
        UpdateSelectionBrushes();
        BuildSidebar();
        InitInfo();
        InitSpring();
        Activated += (_, _) => ReloadIfTrash(); // в корзину могли что-то удалить другие программы

        _refreshTimer.Tick += (_, _) =>
        {
            _refreshTimer.Stop();
            Refresh();
        };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            RunSearch();
        };

        SourceInitialized += (_, _) => ApplyFrame();
        Activated += (_, _) =>
        {
            UpdateSelectionBrushes();
            BuildSidebar(); // могли вставить флешку
        };
        Deactivated += (_, _) => UpdateSelectionBrushes();
        SettingsStore.Changed += OnSettingsChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            SettingsStore.Changed -= OnSettingsChanged;
            _loadCts?.Cancel();
            _searchCts?.Cancel();
            _watcher?.Dispose();
            _quickLook?.Close();
        };
        StateChanged += (_, _) =>
        {
            Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
            ApplyCorners();
            // WPF при смене состояния может вернуть системные кнопки — они просвечивали под поиском.
            var h = new WindowInteropHelper(this).Handle;
            if (h != IntPtr.Zero) Glass.HideSystemCaptionButtons(h);
        };
        Loaded += (_, _) => ContentHost.Focus();
        InitPathBar();

        _ready = true;
        _view = X.View;
        ApplyViewChrome();
        Navigate(path ?? Places.Resolve(X.StartFolder));
    }

    private void ApplyFrame()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        Glass.PrepareTransparent(this);
        Glass.HideSystemCaptionButtons(hwnd);
        Glass.SetDarkFrame(hwnd, ThemeManager.IsDark);
        Glass.SetRoundCorners(hwnd, true);
        ApplySurface(hwnd);
    }

    /// <summary>Свой стиль окна: стекло, цвет, градиент, картинка, рамка.</summary>
    private void ApplySurface(IntPtr hwnd)
    {
        var st = X.Style;
        bool glass = SettingsStore.Current.Appearance.Glass;
        var look = SurfacePainter.Paint(st, ThemeManager.SidebarTint, 1);

        // Светлый фон — тёмный текст и светлые подложки (и наоборот), чтобы не было "белое на белом".
        bool? light = look.TextColor is Color tc ? SurfacePainter.Luminance(tc) < 0.5 : null;
        bool lightUi = light ?? !ThemeManager.IsDark;
        var sidebarTint = light == null ? ThemeManager.SidebarTint : lightUi ? Color.FromRgb(0xEC, 0xEC, 0xF0) : Color.FromRgb(0x1C, 0x1C, 0x1F);
        var contentTint = light == null ? ThemeManager.ContentTint : lightUi ? Colors.White : Color.FromRgb(0x1E, 0x1E, 0x20);
        SurfacePainter.ApplyWindowPalette(this, light, st.TextMode == TextMode.Custom ? look.TextColor : null);
        SurfacePainter.ApplyFont(this, st, 13);
        switch (st.Mode)
        {
            case SurfaceMode.Default:
                SurfaceBg.Background = null;
                SidebarBg.SetResourceReference(Border.BackgroundProperty, "Theme.SidebarGlass");
                ContentBg.SetResourceReference(Border.BackgroundProperty, "Theme.ContentBg");
                break;
            case SurfaceMode.Glass:
                // Всё окно — матовое стекло, содержимое чуть плотнее для читаемости.
                SurfaceBg.Background = null;
                SidebarBg.Background = new SolidColorBrush(SurfacePainter.WithAlpha(sidebarTint, 0.2));
                ContentBg.Background = new SolidColorBrush(SurfacePainter.WithAlpha(contentTint, 0.62));
                glass = true;
                break;
            case SurfaceMode.Transparent:
                // Без размытия: сквозь окно видно, что за ним. Содержимое чуть плотнее — чтобы читался текст.
                double alpha = 1 - Math.Clamp(st.Transparency, 0, 1);
                SurfaceBg.Background = null;
                SidebarBg.Background = new SolidColorBrush(SurfacePainter.WithAlpha(sidebarTint, alpha * 0.8));
                ContentBg.Background = new SolidColorBrush(SurfacePainter.WithAlpha(contentTint, Math.Min(1, alpha * 1.2)));
                glass = false;
                break;
            default:
                SurfaceBg.Background = look.Base;
                SidebarBg.Background = new SolidColorBrush(SurfacePainter.WithAlpha(sidebarTint, st.Tint * 0.6));
                ContentBg.Background = new SolidColorBrush(SurfacePainter.WithAlpha(contentTint, 0.3 + st.Tint * 0.65));
                break;
        }
        // Системный акрил под окном — как полупрозрачный сайдбар Finder.
        Glass.SetBackdrop(hwnd, glass ? 3 : 1);

        // Рамка окна (Windows 11) и линия у боковой панели.
        switch (st.Border)
        {
            case BorderMode.Default: Glass.ResetBorderColor(hwnd); break;
            case BorderMode.None: Glass.SetBorderColor(hwnd, null); break;
            default: Glass.SetBorderColor(hwnd, (look.BorderBrush as SolidColorBrush)?.Color); break;
        }
        SidebarBg.BorderThickness = new Thickness(0, 0, st.Border == BorderMode.None ? 0 : 1, 0);
        if (st.Border is BorderMode.Accent or BorderMode.Custom && look.BorderBrush != null)
        {
            FrameBorder.BorderBrush = look.BorderBrush;
            FrameBorder.BorderThickness = new Thickness(look.BorderWidth);
        }
        else FrameBorder.BorderThickness = new Thickness(0);
    }

    /// <summary>
    /// Скругление своей рамки и подложек — точно по форме окна. Обычное окно скругляет сама Windows 11
    /// (в Windows 10 и в развёрнутом виде оно квадратное — и рамка тогда квадратная, иначе торчат углы).
    /// Прозрачное (layered) окно Windows не скругляет: его форму целиком задают наши подложки.
    /// </summary>
    private void ApplyCorners()
    {
        double r = WindowState == WindowState.Maximized ? 0
            : Layered || Glass.SystemRoundsCorners ? Glass.SystemCornerRadius : 0;
        FrameBorder.CornerRadius = new CornerRadius(r);
        if (Layered)
        {
            SidebarBg.CornerRadius = new CornerRadius(r, 0, 0, r);
            ContentBg.CornerRadius = new CornerRadius(0, r, r, 0);
            // CornerRadius не обрезает вложенное (строка состояния, выделение и т. п.) — обрезаем всё окно.
            var size = Root.RenderSize;
            Root.Clip = r > 0 && size.Width > 0 ? new RectangleGeometry(new Rect(size), r, r) : null;
        }
    }

    private (bool Hidden, bool FoldersFirst, IconStyle Style) _seen =
        (X.ShowHidden, X.FoldersFirst, SettingsStore.Current.Appearance.IconStyle);

    /// <summary>Окно создано прозрачным (режим "Прозрачный").</summary>
    public bool Layered { get; }

    private void OnSettingsChanged()
    {
        if (Layered != (X.Style.Mode == SurfaceMode.Transparent))
        {
            Dispatcher.BeginInvoke(Finder.ReopenAll);
            return;
        }
        ApplyFrame();
        UpdateSelectionBrushes();
        bool namesChanged = FileEntry.ShowExtensions != X.ShowExtensions;
        FileEntry.ShowExtensions = X.ShowExtensions;
        if (namesChanged)
            foreach (var e in _all.Concat(_items).Concat(_columns.SelectMany(c => c.Entries))) e.RefreshName();

        // Скрытые файлы, порядок папок, стиль иконок — перечитываем содержимое.
        var now = (X.ShowHidden, X.FoldersFirst, SettingsStore.Current.Appearance.IconStyle);
        if (now == _seen) return;
        if (now.Item3 != _seen.Style) FinderIcons.Clear();
        _seen = now;
        Reload();
    }

    /// <summary>Перечитать всё, что на экране (в "Колонках" — с сохранением выбранного пути).</summary>
    internal void Reload()
    {
        if (IsSearching) RunSearch();
        else if (Effective == FinderView.Columns) ResetColumns(_path, _columns.Count > 0 ? _columns[0].Entries.FirstOrDefault(e => e.IsSelected)?.Path : null);
        else LoadFolder(keepSelection: true);
    }

    /// <summary>Выделение: акцентное в активном окне, серое — в фоновом (как в macOS).</summary>
    private void UpdateSelectionBrushes()
    {
        bool active = IsActive || MacMenu.OpenCount > 0 || _quickLook is { IsVisible: true };
        Resources["Finder.Sel"] = FindResource(active ? "Theme.Accent" : "Theme.SelectionInactive");
        Resources["Finder.SelText"] = FindResource(active ? "Theme.AccentText" : "Theme.Text");
    }

    // =====================================================================
    //  Навигация
    // =====================================================================

    /// <summary>Папка, с которой сейчас работают: куда создаётся новая папка, куда вставляются файлы.</summary>
    public string CurrentFolder => Effective == FinderView.Columns && ActiveColumn is { } c ? c.Path : _path;

    public void Navigate(string path, bool addHistory = true, string? select = null, int? direction = null)
    {
        if (!Places.IsVirtual(path))
        {
            path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            if (path.Length == 2 && path[1] == ':') path += "\\";
            if (!Directory.Exists(path) && !ArchivePath.IsInArchive(path))
            {
                Alert(L.F("Папка «{0}» не найдена.", path));
                return;
            }
            path = Path.GetFullPath(path);
        }

        // Вглубь — содержимое въезжает справа, наверх — слева (как в macOS).
        _navDirection = direction ?? (IsInside(path, _path) ? 1 : IsInside(_path, path) ? -1 : 0);
        _animatePending = !Places.Same(path, _path);

        if (addHistory && !Places.Same(_path, path))
        {
            _back.Add(_path);
            _forward.Clear();
        }
        _path = path;
        ClearSearchSilently();
        ApplyViewChrome();
        BuildListHeader(); // в Корзине у колонок свои названия

        if (Effective == FinderView.Columns) ResetColumns(path, select);
        else LoadFolder(select);
        UpdateChrome();
    }

    private bool _animatePending;

    /// <summary>Лежит ли <paramref name="child"/> внутри <paramref name="parent"/>.</summary>
    private static bool IsInside(string child, string parent) =>
        !Places.IsVirtual(child) && (parent == Places.Computer ||
            (!Places.IsVirtual(parent) && child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)));

    private void GoBack()
    {
        if (_back.Count == 0) return;
        string from = _path;
        _forward.Add(_path);
        string to = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        Navigate(to, addHistory: false, select: ChildOf(to, from), direction: -1);
    }

    private void GoForward()
    {
        if (_forward.Count == 0) return;
        _back.Add(_path);
        string to = _forward[^1];
        _forward.RemoveAt(_forward.Count - 1);
        Navigate(to, addHistory: false, direction: 1);
    }

    private void GoUp()
    {
        string cur = CurrentFolder;
        if (Places.IsVirtual(cur)) return;
        if (cur.TrimEnd('\\').Length <= 2)
        {
            Navigate(Places.Computer, select: cur);
            return;
        }
        if (FolderAbove(cur) is { } parent) Navigate(parent, select: NestedOrigin.GetValueOrDefault(cur, cur));
    }

    /// <summary>Возвращаясь назад, выделяем папку, из которой пришли — как в macOS.</summary>
    private static string? ChildOf(string parent, string child)
    {
        if (parent == Places.Computer) return Path.GetPathRoot(child);
        var p = FolderAbove(child);
        return p != null && Places.Same(p, parent) ? NestedOrigin.GetValueOrDefault(child, child) : null;
    }

    private void Back_Click(object sender, RoutedEventArgs e) => GoBack();
    private void Forward_Click(object sender, RoutedEventArgs e) => GoForward();

    /// <summary>Кнопки окна в стиле Windows стоят справа сверху — панель инструментов уступает им место.</summary>
    private void PlaceToolbar() => Toolbar.Margin = new Thickness(12, 0, 14 + Caption.ReservedRight, 0);

    // =====================================================================
    //  Загрузка папки
    // =====================================================================

    private async void LoadFolder(string? select = null, bool keepSelection = false)
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        string path = _path;
        bool hidden = X.ShowHidden;
        var keep = keepSelection ? _items.Where(i => i.IsSelected).Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        Watch(path);

        List<FileEntry> list;
        string? error = null;
        try
        {
            list = await Task.Run(() => Enumerate(path, hidden, cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            list = new();
            error = ArchivePath.IsInArchive(path) ? ArchiveErrors.Describe(ex)
                : ex is UnauthorizedAccessException ? L.T("Нет доступа к этой папке.") : ex.Message;
        }
        if (cts.IsCancellationRequested || !ReferenceEquals(path, _path) || IsSearching) return;

        _all = list;
        _items = _path == Places.Recent ? list : Sorted(list); // недавние — по свежести
        MarkCut(_items);
        if (keep != null)
            foreach (var e in _items) e.IsSelected = keep.Contains(e.Path);
        if (select != null)
            foreach (var e in _items) e.IsSelected = Places.Same(e.Path, select);
        TakeSelection(_items);
        // После удаления выделяем то, что встало на место удалённого.
        if (_selectIndexAfterLoad >= 0 && _items.Count > 0 && !_items.Any(i => i.IsSelected))
            _items[Math.Min(_selectIndexAfterLoad, _items.Count - 1)].IsSelected = true;
        _selectIndexAfterLoad = -1;
        _anchor = _focus = _items.FirstOrDefault(i => i.IsSelected);

        ShowItems(error);
        if (_animatePending)
        {
            _animatePending = false;
            AnimateContent();
        }
        if (_anchor is { } anchor) _ = Dispatcher.BeginInvoke(() => ScrollIntoView(anchor), DispatcherPriority.Loaded);

        if (_pendingRename != null && _items.FirstOrDefault(i => Places.Same(i.Path, _pendingRename)) is { } toRename)
        {
            _pendingRename = null;
            BeginRename(toRename);
        }
    }

    internal static List<FileEntry> Enumerate(string path, bool hidden, CancellationToken ct)
    {
        var list = new List<FileEntry>();
        if (path == Places.Recent) return EnumerateRecent(hidden, ct);
        if (path == Places.Trash)
        {
            foreach (var t in RecycleBin.Enumerate(ct))
                list.Add(new FileEntry
                {
                    Path = t.DataPath, Name = t.Name, IsFolder = t.IsFolder, Size = t.Size, Modified = t.Deleted,
                    Extra = t.OriginalFolder, RestorePath = t.OriginalPath,
                });
            return list;
        }
        if (Places.TagOf(path) is { } tag)
        {
            foreach (var p in TagStore.PathsWith(tag))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    FileSystemInfo info = Directory.Exists(p) ? new DirectoryInfo(p) : new FileInfo(p);
                    if (info.Exists) list.Add(FileEntry.From(info, Path.GetDirectoryName(p)));
                }
                catch { /* ignore */ }
            }
            return list;
        }
        if (path == Places.Computer)
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                string? extra = null;
                double fill = -1;
                try
                {
                    if (d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady)
                    {
                        extra = L.F("{0} свободно из {1}", FileOperations.FormatSize(d.AvailableFreeSpace), FileOperations.FormatSize(d.TotalSize));
                        fill = d.TotalSize > 0 ? (d.TotalSize - d.TotalFreeSpace) / (double)d.TotalSize : -1;
                    }
                }
                catch { /* ignore */ }
                list.Add(new FileEntry { Path = d.Name, Name = Places.DriveLabel(d.Name), IsFolder = true, IsDrive = true, Extra = extra, Fill = fill });
            }
            return list;
        }

        if (ArchivePath.TrySplit(path, out var archive, out var inner)) return EnumerateArchive(archive, inner, ct);

        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = hidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
        };
        var dir = new DirectoryInfo(path);
        if (!dir.Exists) throw new DirectoryNotFoundException(L.F("Папка «{0}» не найдена.", path));
        foreach (var info in dir.EnumerateFileSystemInfos("*", options))
        {
            ct.ThrowIfCancellationRequested();
            // Как в macOS: ".cache", ".nuget" и т.п. — служебные, показываем вместе со скрытыми.
            if (!hidden && info.Name.StartsWith('.')) continue;
            if (info.Name.EndsWith(".wstmp", StringComparison.OrdinalIgnoreCase)) continue; // недописанный файл из архива
            try { list.Add(FileEntry.From(info)); }
            catch { /* файл исчез прямо во время чтения */ }
        }
        return list;
    }

    /// <summary>Недавние файлы — из системной папки Recent (ярлыки на то, что открывали), самые свежие сверху.</summary>
    private static List<FileEntry> EnumerateRecent(bool hidden, CancellationToken ct)
    {
        var list = new List<FileEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        IEnumerable<FileInfo> links;
        try { links = new DirectoryInfo(dir).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTime).Take(300).ToList(); }
        catch { return list; }
        foreach (var lnk in links)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (AppIdentity.ResolveShortcut(lnk.FullName) is not { } target || !seen.Add(target)) continue;
                if (!File.Exists(target)) continue; // папки и исчезнувшие файлы не показываем
                var info = new FileInfo(target);
                if (!hidden && (info.Attributes & FileAttributes.Hidden) != 0) continue;
                list.Add(FileEntry.From(info, Path.GetDirectoryName(target)));
                if (list.Count >= 150) break;
            }
            catch { /* ignore */ }
        }
        return list;
    }

    /// <summary>Сортировка как в Finder: папки сначала (если включено), имена — "естественно" (файл2 раньше файл10).</summary>
    internal static List<FileEntry> Sorted(IEnumerable<FileEntry> source)
    {
        var list = source.ToList();
        if (list.Count > 0 && list[0].IsDrive) return list;
        var by = X.SortBy;
        bool desc = X.SortDescending, foldersFirst = X.FoldersFirst;
        list.Sort((a, b) =>
        {
            if (foldersFirst && a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
            int r = by switch
            {
                FinderSort.Modified => a.Modified.CompareTo(b.Modified),
                FinderSort.Size => a.Size.CompareTo(b.Size),
                FinderSort.Kind => string.Compare(a.Kind, b.Kind, StringComparison.CurrentCultureIgnoreCase),
                _ => 0,
            };
            if (desc) r = -r;
            if (r == 0) r = desc && by == FinderSort.Name ? FileOperations.CompareNatural(b.Name, a.Name) : FileOperations.CompareNatural(a.Name, b.Name);
            return r;
        });
        return list;
    }

    private static void MarkCut(IEnumerable<FileEntry> list)
    {
        if (CutPaths.Count == 0) return;
        foreach (var e in list) e.IsCut = CutPaths.Contains(e.Path);
    }

    /// <summary>Перечитать текущую папку, сохранив выделение (после изменений на диске).</summary>
    public void Refresh()
    {
        if (IsSearching) return;
        if (_renaming != null)
        {
            // Пока имя редактируют, список не перестраиваем — иначе поле ввода пропадёт.
            _refreshTimer.Stop();
            _refreshTimer.Start();
            return;
        }
        if (Effective == FinderView.Columns) RefreshColumn(ActiveColumn);
        else LoadFolder(keepSelection: true);
        BuildSidebar();
    }

    /// <summary>Следим за папкой: файлы, появившиеся или удалённые другими программами, сразу видны.</summary>
    private void Watch(string path)
    {
        if (_watchedPath != null && Places.Same(_watchedPath, path)) return;
        _watcher?.Dispose();
        _watcher = null;
        _watchedPath = path;
        if (Places.IsVirtual(path)) return;
        try
        {
            // Архив — это один файл: следим за ним, а не за папкой.
            bool archive = ArchivePath.TrySplit(path, out var file, out _);
            _watcher = new FileSystemWatcher(archive ? Path.GetDirectoryName(file)! : path, archive ? Path.GetFileName(file) : "*")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
                IncludeSubdirectories = false,
            };
            FileSystemEventHandler h = (_, _) => _ = Dispatcher.BeginInvoke(() =>
            {
                _refreshTimer.Stop();
                _refreshTimer.Start();
            });
            _watcher.Created += h;
            _watcher.Deleted += h;
            _watcher.Changed += h;
            _watcher.Renamed += (s, e) => h(s, e);
            _watcher.EnableRaisingEvents = true;
        }
        catch
        {
            _watcher = null;
        }
    }

    // =====================================================================
    //  Шапка, строка пути, статус
    // =====================================================================

    private void UpdateChrome()
    {
        string folder = CurrentFolder;
        string title = IsSearching ? L.F("Поиск «{0}»", SearchText.Text.Trim()) : Places.DisplayName(folder);
        TitleText.Text = title;
        Title = title;
        BackButton.IsEnabled = _back.Count > 0;
        ForwardButton.IsEnabled = _forward.Count > 0;
        NewFolderButton.IsEnabled = CanWriteHere;
        TitleIcon.Source = IsSearching || Places.IsVirtual(folder) ? null : FolderArt.For(GlyphOf(folder));
        TitleIcon.Visibility = TitleIcon.Source == null ? Visibility.Collapsed : Visibility.Visible;
        HighlightSidebar(folder);
        BuildPathBar(folder);
        UpdateStatus();
        Watch(folder);
    }

    /// <summary>Строка пути внизу: клик по пустому месту — ввести путь вручную, правый клик — скопировать.</summary>
    private void InitPathBar()
    {
        if (PathBar.Parent is not ScrollViewer host) return;
        host.Background = Brushes.Transparent;
        host.Cursor = Cursors.IBeam;
        host.ToolTip = L.T("Нажмите, чтобы ввести путь. Правый клик — скопировать путь");
        host.MouseLeftButtonUp += (_, e) =>
        {
            if (FindSegment(e.OriginalSource) != null) return;
            ShowGoTo();
            e.Handled = true;
        };
        host.MouseRightButtonUp += (_, e) =>
        {
            string path = Shown(FindSegment(e.OriginalSource)?.Tag as string ?? CurrentFolder);
            var selected = Pane.Where(x => x.IsSelected).Select(x => x.Path).ToList();
            var m = new MacMenu()
                .Item(L.T("Скопировать путь"), () => Clipboard.SetText(path));
            if (selected.Count > 0)
                m.Item(selected.Count == 1 ? L.T("Скопировать путь к файлу") : L.T("Скопировать пути к файлам"), () => Clipboard.SetText(string.Join(Environment.NewLine, selected)));
            m.Item(L.T("Ввести путь…"), ShowGoTo, "Ctrl+L");
            m.ShowAtCursor(host);
            e.Handled = true;
        };
    }

    private static FrameworkElement? FindSegment(object? source)
    {
        for (var d = source as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is StackPanel { Tag: string } sp) return sp;
        return null;
    }

    private void BuildPathBar(string folder)
    {
        PathBar.Children.Clear();
        var parts = new List<(string Path, string Name)>();
        if (Places.IsVirtual(folder)) parts.Add((folder, Places.DisplayName(folder)));
        else
        {
            for (string? d = folder; d != null; d = FolderAbove(d))
                parts.Insert(0, (d, FolderAbove(d) == null ? Places.DriveLabel(d) : Path.GetFileName(d.TrimEnd('\\'))));
        }

        for (int i = 0; i < parts.Count; i++)
        {
            var (p, name) = parts[i];
            if (i > 0)
                PathBar.Children.Add(new TextBlock
                {
                    Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 8,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 1, 5, 0), Opacity = 0.5,
                }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText"));

            var seg = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = Cursors.Hand, Tag = p };
            seg.Children.Add(new Image
            {
                Source = i == 0 && p != Places.Computer ? null : FolderArt.For(GlyphOf(p)),
                Width = 14, Height = 14, Margin = new Thickness(0, 0, 4, 0),
                Visibility = i == 0 ? Visibility.Collapsed : Visibility.Visible,
            });
            seg.Children.Add(new TextBlock { Text = name, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center }
                .WithResource(TextBlock.ForegroundProperty, i == parts.Count - 1 ? "Theme.Text" : "Theme.SubText"));
            seg.MouseLeftButtonUp += (_, _) => Navigate(p);
            PathBar.Children.Add(seg);
        }
        (PathBar.Parent as ScrollViewer)?.ScrollToRightEnd();
    }

    private readonly Dictionary<string, (DateTime At, string Text)> _freeSpace = new(StringComparer.OrdinalIgnoreCase);

    private void UpdateStatus()
    {
        if (!_ready) return;
        var pane = Pane;
        int selected = pane.Count(e => e.IsSelected);
        string text;
        if (IsSearching)
            text = (_searchRunning ? L.T("Поиск… ") : "") + L.T("Найдено: ") + pane.Count;
        else
        {
            text = selected > 0 ? L.F("Выбрано {0} из {1}", selected, pane.Count) : FileOperations.Plural(pane.Count, L.T("объект"), L.T("объекта"), L.T("объектов"));
            // Сколько весит выделенное (папки — если их размер уже посчитан).
            long bytes = pane.Where(e => e.IsSelected && !e.IsDrive && e.Size > 0).Sum(e => e.Size);
            if (selected > 0 && bytes > 0) text += $" · {FileOperations.FormatSize(bytes)}";
        }

        string folder = CurrentFolder;
        if (!IsSearching && !Places.IsVirtual(folder) && Path.GetPathRoot(folder) is { Length: > 0 } root)
        {
            if (!_freeSpace.TryGetValue(root, out var fs) || (DateTime.Now - fs.At).TotalSeconds > 5)
            {
                string free = "";
                try
                {
                    var d = new DriveInfo(root);
                    if (d.IsReady) free = FileOperations.FormatSize(d.AvailableFreeSpace) + L.T(" доступно");
                }
                catch { /* ignore */ }
                _freeSpace[root] = fs = (DateTime.Now, free);
            }
            if (fs.Text.Length > 0) text += ", " + fs.Text;
        }
        StatusText.Text = text;
        UpdateTrashBar();
        UpdateArchiveBar();
    }

    // =====================================================================
    //  Боковая панель
    // =====================================================================

    private readonly List<Border> _sidebarItems = new();

    private static IEnumerable<(string Path, string Title, string Glyph)> DefaultFavorites()
    {
        yield return (Places.Desktop, L.T("Рабочий стол"), "");
        yield return (Places.Downloads, L.T("Загрузки"), "");
        yield return (Places.Documents, L.T("Документы"), "");
        yield return (Places.Pictures, L.T("Изображения"), "");
        yield return (Places.Music, L.T("Музыка"), "");
        yield return (Places.Videos, L.T("Видео"), "");
        yield return (Places.Home, Environment.UserName, "");
        if (Places.OneDrive is { } od) yield return (od, "OneDrive", "");
    }

    private void BuildSidebar()
    {
        SidebarPanel.Children.Clear();
        _sidebarItems.Clear();

        if (SidebarSection(L.T("Избранное")))
        {
            SidebarItem(Places.Recent, L.T("Недавние"), "");
            foreach (var (p, title, glyph) in DefaultFavorites())
                if (Directory.Exists(p) && !X.HiddenFavorites.Any(h => Places.Same(h, p)))
                    SidebarItem(p, title, glyph, favorite: true);
            foreach (var p in X.Favorites.Where(Directory.Exists))
                SidebarItem(p, Places.DisplayName(p), "", favorite: true);
        }

        if (SidebarSection(L.T("Места")))
        {
            SidebarItem(Places.Computer, L.T("Этот компьютер"), "");
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType is DriveType.NoRootDirectory or DriveType.Unknown) continue;
                string glyph = d.DriveType switch
                {
                    DriveType.Removable => "",
                    DriveType.Network => "",
                    DriveType.CDRom => "",
                    _ => "",
                };
                SidebarItem(d.Name, Places.DriveLabel(d.Name), glyph, eject: d.DriveType is DriveType.Removable or DriveType.CDRom);
            }
            SidebarItem(Places.Trash, L.T("Корзина"), "");
        }

        if (SidebarSection(L.T("Теги")))
            foreach (var c in TagStore.All)
                SidebarItem(Places.TagPath(c), TagStore.Name(c), "", tag: c);

        HighlightSidebar(_ready ? CurrentFolder : _path);
    }

    /// <summary>Заголовок раздела; клик сворачивает раздел (как в Finder). Возвращает, развёрнут ли он.</summary>
    private bool SidebarSection(string title)
    {
        bool collapsed = X.CollapsedSections.Contains(title);
        var header = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(10, SidebarPanel.Children.Count == 0 ? 0 : 14, 4, 4) };
        var chevron = new TextBlock
        {
            Text = collapsed ? "" : "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 8,
            VerticalAlignment = VerticalAlignment.Center, Opacity = collapsed ? 0.8 : 0, Margin = new Thickness(0, 1, 4, 0),
        }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText");
        DockPanel.SetDock(chevron, Dock.Right);
        header.Children.Add(chevron);
        header.Children.Add(new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeights.SemiBold }
            .WithResource(TextBlock.ForegroundProperty, "Theme.SubText"));
        header.MouseEnter += (_, _) => chevron.Opacity = 0.8;
        header.MouseLeave += (_, _) => chevron.Opacity = collapsed ? 0.8 : 0;
        header.MouseLeftButtonUp += (_, _) =>
        {
            if (!X.CollapsedSections.Remove(title)) X.CollapsedSections.Add(title);
            SettingsStore.SaveSoon();
            BuildSidebar();
        };
        SidebarPanel.Children.Add(header);
        return !collapsed;
    }

    private Border? _sidebarSelected;

    private void SidebarItem(string path, string title, string glyph, bool favorite = false, bool eject = false, TagColor? tag = null)
    {
        var row = new DockPanel();
        if (tag is { } tc)
            row.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 10, Height = 10, Fill = TagStore.Brush(tc), Margin = new Thickness(4, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            });
        else
            row.Children.Add(new TextBlock
            {
                Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 14, Width = 18,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
            }.WithResource(TextBlock.ForegroundProperty, "Theme.Accent"));

        if (eject)
        {
            // Кнопка "Извлечь" для флешек, как в Finder.
            var ej = new TextBlock
            {
                Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12, Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center, Opacity = 0.55, ToolTip = L.T("Извлечь"), Padding = new Thickness(4, 0, 0, 0),
            }.WithResource(TextBlock.ForegroundProperty, "Theme.Text");
            ej.MouseEnter += (_, _) => ej.Opacity = 1;
            ej.MouseLeave += (_, _) => ej.Opacity = 0.55;
            ej.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                Eject(path);
            };
            DockPanel.SetDock(ej, Dock.Right);
            row.Children.Add(ej);
        }
        row.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });

        var item = new Border
        {
            Child = row, Tag = path, CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 5, 8, 5),
            Margin = new Thickness(0, 1, 0, 0), Background = Brushes.Transparent,
            AllowDrop = !Places.IsVirtual(path) || path == Places.Trash || tag != null,
            ToolTip = Places.IsVirtual(path) ? null : path,
        };
        item.MouseEnter += (_, _) => { if (item != _sidebarSelected) item.SetResourceReference(Border.BackgroundProperty, "Theme.Hover"); };
        item.MouseLeave += (_, _) => { if (item != _sidebarSelected) item.Background = Brushes.Transparent; };
        item.MouseLeftButtonUp += (_, _) =>
        {
            Navigate(path);
        };
        item.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            SidebarMenu(item, path, favorite);
        };
        item.DragOver += (_, e) =>
        {
            // На тег — поставить тег перетаскиваемым файлам.
            e.Effects = tag != null
                ? (_archiveDrag == null && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } ? DragDropEffects.Link : DragDropEffects.None)
                : DropEffectFor(e, path);
            item.SetResourceReference(Border.BackgroundProperty, "Theme.SidebarSelected");
            e.Handled = true;
        };
        item.DragLeave += (_, _) => HighlightSidebar(CurrentFolder);
        item.Drop += (_, e) =>
        {
            e.Handled = true;
            HighlightSidebar(CurrentFolder);
            if (tag is { } t)
            {
                if (_archiveDrag == null && e.Data.GetData(DataFormats.FileDrop) is string[] files)
                {
                    var need = files.Where(f => !TagStore.Get(f).Contains(t)).ToList();
                    if (need.Count > 0) TagStore.Toggle(need, t);
                }
            }
            else DropFiles(e, path);
        };
        _sidebarItems.Add(item);
        SidebarPanel.Children.Add(item);
    }

    /// <summary>Безопасно извлечь флешку.</summary>
    private void Eject(string root)
    {
        if (!Places.IsVirtual(CurrentFolder) && Places.Same(Path.GetPathRoot(CurrentFolder) ?? "", root)) Navigate(Places.Computer);
        _watcher?.Dispose();
        _watcher = null;
        _watchedPath = null;
        try
        {
            // Тот же путь, что и пункт "Извлечь" в меню диска Проводника.
            var shell = Type.GetTypeFromProgID("Shell.Application");
            dynamic? app = shell != null ? Activator.CreateInstance(shell) : null;
            app?.NameSpace(17).ParseName(root.TrimEnd('\\')).InvokeVerb("Eject");
        }
        catch (Exception ex)
        {
            Alert(L.F("Не удалось извлечь диск:\n{0}", ex.Message));
        }
        _ = Task.Delay(1500).ContinueWith(_ => Dispatcher.BeginInvoke(BuildSidebar));
    }

    private void HighlightSidebar(string folder)
    {
        _sidebarSelected = null;
        foreach (var item in _sidebarItems)
        {
            bool on = _sidebarSelected == null && item.Tag is string p && Places.Same(p, folder);
            if (on)
            {
                _sidebarSelected = item;
                item.SetResourceReference(Border.BackgroundProperty, "Theme.SidebarSelected");
            }
            else if (item.IsMouseOver) item.SetResourceReference(Border.BackgroundProperty, "Theme.Hover");
            else item.Background = Brushes.Transparent;
        }
    }

    private void SidebarMenu(Border item, string path, bool favorite)
    {
        if (path == Places.Trash)
        {
            new MacMenu()
                .Item(L.T("Открыть"), () => Navigate(Places.Trash))
                .Item(L.T("Открыть в новом окне"), () => Finder.Open(Places.Trash))
                .Separator()
                .Item(L.T("Очистить Корзину…"), EmptyTrash)
                .ShowAtCursor(item);
            return;
        }
        var menu = new MacMenu()
            .Item(L.T("Открыть"), () => Navigate(path))
            .Item(L.T("Открыть в новом окне"), () => Finder.Open(path));
        if (!Places.IsVirtual(path))
        {
            menu.Item(L.T("Показать в Проводнике Windows"), () => ExplorerRedirect.OpenSystem("explorer.exe", $"\"{path}\""))
                .Item(L.T("Открыть в Терминале"), () => OpenTerminal(path));
            if (favorite) menu.Separator().Item(L.T("Убрать из бокового меню"), () => RemoveFavorite(path));
            menu.Separator().Item(L.T("Свойства"), () => FileOperations.ShowProperties(path));
        }
        menu.ShowAtCursor(item);
    }

    internal void AddFavorite(string path)
    {
        if (!Directory.Exists(path)) return;
        var builtIn = DefaultFavorites().FirstOrDefault(f => Places.Same(f.Path, path));
        if (builtIn.Path != null) X.HiddenFavorites.RemoveAll(h => Places.Same(h, path));
        else if (!X.Favorites.Any(f => Places.Same(f, path))) X.Favorites.Add(path);
        SettingsStore.SaveSoon();
        Finder.RebuildSidebars();
    }

    internal void RemoveFavorite(string path)
    {
        X.Favorites.RemoveAll(f => Places.Same(f, path));
        if (DefaultFavorites().Any(f => Places.Same(f.Path, path)) && !X.HiddenFavorites.Any(h => Places.Same(h, path)))
            X.HiddenFavorites.Add(path);
        SettingsStore.SaveSoon();
        Finder.RebuildSidebars();
    }

    internal bool IsFavorite(string path) =>
        X.Favorites.Any(f => Places.Same(f, path)) ||
        (DefaultFavorites().Any(f => Places.Same(f.Path, path)) && !X.HiddenFavorites.Any(h => Places.Same(h, path)));

    internal void RebuildSidebar() => BuildSidebar();

    private void SidebarGrip_DragDelta(object sender, DragDeltaEventArgs e) =>
        SidebarColumn.Width = new GridLength(Math.Clamp(SidebarColumn.ActualWidth + e.HorizontalChange, 150, 360));

    private void SidebarGrip_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        X.SidebarWidth = SidebarColumn.ActualWidth;
        SettingsStore.SaveSoon();
    }

    // =====================================================================
    //  Перейти к папке (Ctrl+L)
    // =====================================================================

    private void ShowGoTo()
    {
        GoToBar.Visibility = Visibility.Visible;
        GoToText.Text = CurrentFolder == Places.Computer ? "" : Shown(CurrentFolder);
        GoToText.Focus();
        GoToText.SelectAll();
    }

    private void GoToText_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            GoToBar.Visibility = Visibility.Collapsed;
            ContentHost.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            string target = Environment.ExpandEnvironmentVariables(GoToText.Text.Trim().Trim('"'));
            GoToBar.Visibility = Visibility.Collapsed;
            ContentHost.Focus();
            GoToPath(target);
        }
    }

    private void GoToText_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        GoToBar.Visibility = Visibility.Collapsed;

    // =====================================================================

    private void Alert(string text) => MacDialog.Alert(this, text);
}
