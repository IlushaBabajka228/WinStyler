using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinStyler.Core.Archives;
using WinStyler.Core.Controls;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Finder;

/// <summary>Виды (значки / список / колонки), выделение, мышь и клавиатура.</summary>
public partial class FinderWindow
{
    private const double ListRowHeight = 24;
    private const double ColumnWidth = 240;

    private FinderView _view;
    private int _iconCols = 1;
    private FileEntry? _anchor;      // откуда тянется выделение с Shift
    private FileEntry? _focus;       // "курсор" клавиатуры

    /// <summary>Вид, который реально на экране: результаты поиска в "Колонках" показываем списком.</summary>
    private FinderView Effective => (IsSearching || _path == Places.Trash) && _view == FinderView.Columns ? FinderView.List : _view;

    /// <summary>Список, с которым сейчас работают выделение и клавиатура.</summary>
    private List<FileEntry> Pane => Effective == FinderView.Columns ? ActiveColumn?.Entries ?? new() : _items;

    private List<FileEntry> Selected => Pane.Where(e => e.IsSelected).ToList();

    // =====================================================================
    //  Переключение вида
    // =====================================================================

    private void ViewButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<FinderView>(tag, out var v)) SetView(v);
    }

    private void SetView(FinderView v)
    {
        string folder = CurrentFolder;
        var keep = Selected.Select(s => s.Path).ToList();
        bool wasColumns = Effective == FinderView.Columns;
        _view = v;
        X.View = v;
        SettingsStore.SaveSoon();
        ApplyViewChrome();

        if (Effective == FinderView.Columns)
        {
            ResetColumns(folder, keep.FirstOrDefault());
        }
        else if (wasColumns || !Places.Same(folder, _path))
        {
            _path = folder;
            LoadFolder(keep.FirstOrDefault());
        }
        else ShowItems();
        UpdateChrome();
        ContentHost.Focus();
    }

    private void ApplyViewChrome()
    {
        var v = Effective;
        IconsView.Visibility = v == FinderView.Icons ? Visibility.Visible : Visibility.Collapsed;
        ListViewHost.Visibility = v == FinderView.List ? Visibility.Visible : Visibility.Collapsed;
        ColumnsScroll.Visibility = v == FinderView.Columns ? Visibility.Visible : Visibility.Collapsed;
        IconSizeSlider.Visibility = v == FinderView.Icons ? Visibility.Visible : Visibility.Collapsed;
        ViewIconsButton.IsChecked = _view == FinderView.Icons;
        ViewListButton.IsChecked = _view == FinderView.List;
        ViewColumnsButton.IsChecked = _view == FinderView.Columns;
        if (v == FinderView.Columns) EmptyState.Visibility = Visibility.Collapsed;
    }

    /// <summary>Показать <see cref="_items"/> в текущем виде.</summary>
    private void ShowItems(string? error = null)
    {
        ApplyViewChrome();
        switch (Effective)
        {
            case FinderView.Icons: RebuildIconRows(force: true); break;
            case FinderView.List: ListView.ItemsSource = _items; break;
        }
        if (Effective != FinderView.Columns)
        {
            string text, hint = "", glyph = "";
            if (error != null) { text = error; glyph = ""; }
            else if (IsSearching) { text = _searchRunning ? "" : L.T("Ничего не найдено"); hint = L.T("Попробуйте другое слово — ищем по имени во всех вложенных папках"); glyph = ""; }
            else if (Places.TagOf(_path) is { } tag) { text = L.F("Нет файлов с тегом «{0}»", TagStore.Name(tag)); hint = L.T("Отметьте файл через меню или кнопку тегов на панели"); glyph = ""; }
            else if (_path == Places.Recent) { text = L.T("Недавних файлов нет"); glyph = ""; }
            else if (_path == Places.Trash) { text = L.T("Корзина пуста"); hint = L.T("Удалённые файлы попадают сюда — их можно вернуть"); glyph = ""; }
            else if (ArchivePath.TrySplit(_path, out var archive, out var inner))
            {
                text = inner.Length == 0 ? L.T("Архив пуст") : L.T("Папка пуста");
                if (CanEditArchive(archive)) hint = L.T("Перетащите сюда файлы, чтобы добавить их в архив");
                if (inner.Length == 0) glyph = ZipGlyph;
            }
            else { text = L.T("Папка пуста"); hint =L.T("Перетащите сюда файлы или нажмите Ctrl+Shift+N, чтобы создать папку"); }
            EmptyText.Text = text;
            EmptyHint.Text = hint;
            EmptyHint.Visibility = hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyGlyph.Text = glyph;
            EmptyState.Visibility = _items.Count == 0 && text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        UpdateStatus();
        StartFolderSizes();
        ScheduleInfo();
    }

    // =====================================================================
    //  Вид "Значки"
    // =====================================================================

    private void RebuildIconRows(bool force = false)
    {
        double size = X.IconSize;
        // Диски: под значком две строки «свободно из» и полоска — ячейке нужна ширина, иначе подпись обрезается.
        bool drives = _items.Count > 0 && _items.All(i => i.IsDrive);
        double minCell = Math.Max(size + 40, drives ? 170 : 96);
        double avail = Math.Max(minCell, IconsView.ActualWidth - 20 - 12);
        int cols = Math.Max(1, (int)(avail / minCell));
        if (!force && cols == _iconCols && IconsView.ItemsSource != null) return;

        _iconCols = cols;
        Resources["Finder.CellWidth"] = Math.Floor(avail / cols);
        Resources["Finder.CellHeight"] = size + (drives ? 92 : 70);
        Resources["Finder.IconSize"] = size;

        var rows = new List<FileEntry[]>((_items.Count + cols - 1) / cols);
        for (int i = 0; i < _items.Count; i += cols)
            rows.Add(_items.GetRange(i, Math.Min(cols, _items.Count - i)).ToArray());
        IconsView.ItemsSource = rows;
    }

    private void IconsView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Effective == FinderView.Icons && e.WidthChanged) RebuildIconRows();
    }

    private void IconSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        X.IconSize = Math.Round(e.NewValue / 4) * 4;
        SettingsStore.SaveSoon();
        RebuildIconRows(force: true);
    }

    // =====================================================================
    //  Вид "Список": заголовки колонок
    // =====================================================================

    private void ApplyColumnWidths()
    {
        Resources["Finder.ColName"] = new GridLength(X.ColName);
        Resources["Finder.ColDate"] = new GridLength(X.ColDate);
        Resources["Finder.ColSize"] = new GridLength(X.ColSize);
        Resources["Finder.ColKind"] = new GridLength(X.ColKind);
    }

    private void BuildListHeader()
    {
        ListHeader.Children.Clear();
        var cols = new (string Title, FinderSort Sort, string Key)[]
        {
            (L.T("Имя"), FinderSort.Name, "Finder.ColName"),
            (InTrash ? L.T("Дата удаления") : L.T("Дата изменения"), FinderSort.Modified, "Finder.ColDate"),
            (L.T("Размер"), FinderSort.Size, "Finder.ColSize"),
            (InTrash ? L.T("Откуда удалён") : L.T("Тип"), FinderSort.Kind, "Finder.ColKind"),
        };
        for (int i = 0; i < cols.Length; i++)
        {
            var (title, sort, key) = cols[i];
            var content = new DockPanel();
            if (X.SortBy == sort)
            {
                var arrow = new TextBlock
                {
                    Text = X.SortDescending ? "" : "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 9,
                    Margin = new Thickness(6, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                };
                DockPanel.SetDock(arrow, Dock.Right);
                content.Children.Add(arrow);
            }
            content.Children.Add(new TextBlock
            {
                Text = title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                FontWeight = X.SortBy == sort ? FontWeights.SemiBold : FontWeights.Normal,
            });

            var header = new Button
            {
                Style = (Style)FindResource("ColumnHeader"), Content = content,
                HorizontalContentAlignment = sort == FinderSort.Size ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            };
            header.Click += (_, _) =>
            {
                if (X.SortBy == sort) X.SortDescending = !X.SortDescending;
                else
                {
                    X.SortBy = sort;
                    X.SortDescending = sort is FinderSort.Modified or FinderSort.Size; // новые и большие — сверху
                }
                ApplySort();
            };
            Grid.SetColumn(header, i);
            ListHeader.Children.Add(header);

            // Край заголовка: тянем — меняем ширину колонки
            var grip = new Thumb { Width = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, -4, 0), Cursor = Cursors.SizeWE };
            var gripVisual = new FrameworkElementFactory(typeof(Border));
            gripVisual.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            grip.Template = new ControlTemplate(typeof(Thumb)) { VisualTree = gripVisual };
            grip.DragDelta += (_, e) =>
            {
                double w = ((GridLength)Resources[key]).Value;
                Resources[key] = new GridLength(Math.Clamp(w + e.HorizontalChange, 60, 900));
            };
            grip.DragCompleted += (_, _) =>
            {
                double w = ((GridLength)Resources[key]).Value;
                switch (sort)
                {
                    case FinderSort.Name: X.ColName = w; break;
                    case FinderSort.Modified: X.ColDate = w; break;
                    case FinderSort.Size: X.ColSize = w; break;
                    default: X.ColKind = w; break;
                }
                SettingsStore.SaveSoon();
            };
            Grid.SetColumn(grip, i);
            ListHeader.Children.Add(grip);
        }
    }

    /// <summary>Пересортировать то, что на экране (после смены порядка сортировки).</summary>
    private void ApplySort()
    {
        SettingsStore.SaveSoon();
        BuildListHeader();
        if (Effective == FinderView.Columns)
        {
            foreach (var c in _columns.Where(c => !c.IsPreview))
            {
                c.Entries = Sorted(c.Entries);
                c.List.ItemsSource = c.Entries;
            }
        }
        else
        {
            _items = Sorted(_items);
            ShowItems();
        }
    }

    // =====================================================================
    //  Вид "Колонки"
    // =====================================================================

    private sealed class Column
    {
        public string Path = "";
        public List<FileEntry> Entries = new();
        public ItemsControl List = null!;
        public FrameworkElement Root = null!;
        public bool IsPreview;
        public CancellationTokenSource? Cts;
    }

    private readonly List<Column> _columns = new();
    private int _activeCol;

    private Column? ActiveColumn => _activeCol >= 0 && _activeCol < _columns.Count && !_columns[_activeCol].IsPreview ? _columns[_activeCol] : null;

    private void ResetColumns(string root, string? select = null)
    {
        TrimColumns(0);
        _activeCol = 0;
        AddColumn(root, select);
        Watch(root);
    }

    private void TrimColumns(int keep)
    {
        while (_columns.Count > keep)
        {
            var c = _columns[^1];
            c.Cts?.Cancel();
            ColumnsPanel.Children.Remove(c.Root);
            _columns.RemoveAt(_columns.Count - 1);
        }
    }

    private Column NewColumnShell(double width)
    {
        var col = new Column();
        var border = new Border { Width = width, BorderThickness = new Thickness(0, 0, 1, 0) };
        border.SetResourceReference(Border.BorderBrushProperty, "Theme.Separator");
        col.Root = border;
        _columns.Add(col);
        ColumnsPanel.Children.Add(border);
        return col;
    }

    private async void AddColumn(string path, string? select = null)
    {
        var col = NewColumnShell(ColumnWidth);
        col.Path = path;
        col.List = new ItemsControl
        {
            Template = (ControlTemplate)FindResource("VirtualItems"),
            ItemsPanel = (ItemsPanelTemplate)FindResource("VirtualPanel"),
            ItemTemplate = (DataTemplate)FindResource("ColumnRow"),
            Padding = new Thickness(0, 4, 0, 4),
            Focusable = false,
            Tag = _columns.IndexOf(col) == _activeCol ? "active" : "",
        };
        VirtualizingPanel.SetIsVirtualizing(col.List, true);
        VirtualizingPanel.SetVirtualizationMode(col.List, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(col.List, ScrollUnit.Pixel);
        ((Border)col.Root).Child = col.List;
        ScrollColumnsToEnd();

        col.Cts = new CancellationTokenSource();
        var token = col.Cts.Token;
        bool hidden = X.ShowHidden;
        try
        {
            col.Entries = Sorted(await Task.Run(() => Enumerate(path, hidden, token), token));
        }
        catch (Exception ex)
        {
            col.Entries = new();
            if (ex is not OperationCanceledException && ArchivePath.IsInArchive(path))
                ((Border)col.Root).Child = new TextBlock
                {
                    Text = ArchiveErrors.Describe(ex), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(16, 40, 16, 0), FontSize = 12.5,
                }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText");
        }
        if (token.IsCancellationRequested || !_columns.Contains(col)) return;

        col.List.ItemsSource = col.Entries;
        if (select != null && col.Entries.FirstOrDefault(e => Places.Same(e.Path, select)) is { } s)
        {
            _activeCol = _columns.IndexOf(col);
            UpdateColumnTags();
            s.IsSelected = true;
            _anchor = _focus = s;
            OnSelectionChanged();
            ScrollIntoView(s);
        }
        UpdateStatus();
    }

    /// <summary>Перечитать колонку после изменений на диске, не теряя выделения.</summary>
    private async void RefreshColumn(Column? col)
    {
        if (col == null) return;
        var keep = col.Entries.Where(e => e.IsSelected).Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool hidden = X.ShowHidden;
        List<FileEntry> list;
        try { list = Sorted(await Task.Run(() => Enumerate(col.Path, hidden, CancellationToken.None))); }
        catch { return; }
        if (!_columns.Contains(col)) return;
        foreach (var e in list) e.IsSelected = keep.Contains(e.Path);
        MarkCut(list);
        bool picked = TakeSelection(list);
        col.Entries = list;
        col.List.ItemsSource = list;
        ((Border)col.Root).Child = col.List; // могло стоять сообщение об ошибке
        if (_pendingRename != null && list.FirstOrDefault(i => Places.Same(i.Path, _pendingRename)) is { } toRename)
        {
            _pendingRename = null;
            foreach (var e in list) e.IsSelected = e == toRename;
            _anchor = _focus = toRename;
            OnSelectionChanged();
            BeginRename(toRename);
        }
        else if (picked)
        {
            _anchor = _focus = list.FirstOrDefault(e => e.IsSelected);
            OnSelectionChanged();
        }
        UpdateStatus();
    }

    private void AddPreviewColumn(FileEntry entry)
    {
        var col = NewColumnShell(280);
        col.IsPreview = true;
        col.Path = entry.Path;
        col.Cts = new CancellationTokenSource();

        ((Border)col.Root).Child = BuildInfo(entry, 200, col.Cts!.Token);
        ScrollColumnsToEnd();
    }

    private void ScrollColumnsToEnd() =>
        Dispatcher.BeginInvoke(() => ColumnsScroll.ScrollToRightEnd(), DispatcherPriority.Loaded);

    private void SetActiveColumn(int index)
    {
        if (index < 0 || index >= _columns.Count || _columns[index].IsPreview) return;
        if (_activeCol == index) return;
        _activeCol = index;
        UpdateColumnTags();
        UpdateChrome();
    }

    private void UpdateColumnTags()
    {
        for (int i = 0; i < _columns.Count; i++)
            if (!_columns[i].IsPreview) _columns[i].List.Tag = i == _activeCol ? "active" : "";
    }

    /// <summary>В "Колонках" выбор папки открывает справа её содержимое, выбор файла — предпросмотр.</summary>
    private void UpdateColumnsAfterSelection()
    {
        if (Effective != FinderView.Columns || ActiveColumn is not { } col) return;
        int idx = _columns.IndexOf(col);
        var sel = col.Entries.Where(e => e.IsSelected).ToList();
        // Та же папка уже открыта справа — ничего не перестраиваем.
        if (sel.Count == 1 && _columns.Count == idx + 2 && Places.Same(_columns[idx + 1].Path, sel[0].Path)) return;
        TrimColumns(idx + 1);
        if (sel.Count != 1) return;
        if (sel[0].IsFolder) AddColumn(sel[0].Path);
        else AddPreviewColumn(sel[0]);
    }

    // =====================================================================
    //  Выделение
    // =====================================================================

    private void SelectOnly(FileEntry? entry)
    {
        foreach (var e in Pane) e.IsSelected = e == entry;
        _anchor = _focus = entry;
        OnSelectionChanged();
    }

    private void SelectAll()
    {
        foreach (var e in Pane) e.IsSelected = true;
        OnSelectionChanged();
    }

    private void ClickSelect(FileEntry entry, ModifierKeys mods)
    {
        var pane = Pane;
        if ((mods & ModifierKeys.Control) != 0)
        {
            entry.IsSelected = !entry.IsSelected;
            _anchor = _focus = entry;
        }
        else if ((mods & ModifierKeys.Shift) != 0 && _anchor != null && pane.Contains(_anchor))
        {
            int a = pane.IndexOf(_anchor), b = pane.IndexOf(entry);
            for (int i = 0; i < pane.Count; i++) pane[i].IsSelected = i >= Math.Min(a, b) && i <= Math.Max(a, b);
            _focus = entry;
        }
        else
        {
            SelectOnly(entry);
            return;
        }
        OnSelectionChanged();
    }

    private void OnSelectionChanged()
    {
        UpdateStatus();
        UpdateColumnsAfterSelection();
        UpdateQuickLook();
        ScheduleInfo();
    }

    /// <summary>Стрелки: сдвиг "курсора" (с Shift — расширение выделения).</summary>
    private void MoveFocus(int delta, bool extend)
    {
        var pane = Pane;
        if (pane.Count == 0) return;
        int cur = _focus != null ? pane.IndexOf(_focus) : -1;
        int next = cur < 0 ? (delta > 0 ? 0 : pane.Count - 1) : Math.Clamp(cur + delta, 0, pane.Count - 1);
        var target = pane[next];
        if (extend && _anchor != null && pane.Contains(_anchor))
        {
            int a = pane.IndexOf(_anchor);
            for (int i = 0; i < pane.Count; i++) pane[i].IsSelected = i >= Math.Min(a, next) && i <= Math.Max(a, next);
            _focus = target;
            OnSelectionChanged();
        }
        else SelectOnly(target);
        ScrollIntoView(target);
    }

    private void ScrollIntoView(FileEntry entry)
    {
        ScrollViewer? sv;
        double top, height;
        switch (Effective)
        {
            case FinderView.Icons:
                int idx = _items.IndexOf(entry);
                if (idx < 0) return;
                height = (double)Resources["Finder.CellHeight"];
                top = idx / _iconCols * height;
                sv = TemplateScroll(IconsView);
                break;
            case FinderView.List:
                idx = _items.IndexOf(entry);
                if (idx < 0) return;
                height = ListRowHeight;
                top = idx * height;
                sv = TemplateScroll(ListView);
                break;
            default:
                var col = _columns.FirstOrDefault(c => !c.IsPreview && c.Entries.Contains(entry));
                if (col == null) return;
                height = ListRowHeight;
                top = col.Entries.IndexOf(entry) * height;
                sv = TemplateScroll(col.List);
                break;
        }
        if (sv == null) return;
        if (top < sv.VerticalOffset) sv.ScrollToVerticalOffset(top);
        else if (top + height > sv.VerticalOffset + sv.ViewportHeight) sv.ScrollToVerticalOffset(top + height - sv.ViewportHeight + 8);
    }

    private static ScrollViewer? TemplateScroll(ItemsControl ic)
    {
        ic.ApplyTemplate();
        return ic.Template?.FindName("Scroll", ic) as ScrollViewer;
    }

    // =====================================================================
    //  Мышь
    // =====================================================================

    private FileEntry? _pressEntry;
    private Point _pressPoint;
    private bool _deferSelect;
    private bool _banding;
    private HashSet<FileEntry> _bandBase = new();

    /// <summary>Какой файл под этим элементом (иконка, подпись, строка).</summary>
    private static FileEntry? EntryFrom(object? source)
    {
        for (var d = source as DependencyObject; d != null; d = ParentOf(d))
        {
            if (d is ScrollBar or ItemsControl) return null;
            if (d is FrameworkElement { DataContext: FileEntry e }) return e;
        }
        return null;
    }

    private static DependencyObject? ParentOf(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d)
            : LogicalTreeHelper.GetParent(d);

    private static bool IsInside<T>(object? source) where T : DependencyObject
    {
        for (var d = source as DependencyObject; d != null; d = ParentOf(d))
            if (d is T) return true;
        return false;
    }

    private int ColumnIndexFrom(object? source)
    {
        for (var d = source as DependencyObject; d != null; d = ParentOf(d))
            for (int i = 0; i < _columns.Count; i++)
                if (ReferenceEquals(_columns[i].Root, d)) return i;
        return -1;
    }

    private void Content_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInside<TextBox>(e.OriginalSource) || IsInside<ScrollBar>(e.OriginalSource) || IsInside<Thumb>(e.OriginalSource)) return;
        if (IsInside<Button>(e.OriginalSource)) return; // заголовки колонок списка
        ContentHost.Focus();
        CommitRename();

        var entry = EntryFrom(e.OriginalSource);
        if (Effective == FinderView.Columns)
        {
            int ci = ColumnIndexFrom(e.OriginalSource);
            if (ci >= 0 && _columns[ci].IsPreview) return;
            if (ci >= 0) SetActiveColumn(ci);
            if (ci >= 0 && entry == null)
            {
                // Клик по пустому месту колонки: снимаем выделение и закрываем колонки справа.
                SelectOnly(null);
                return;
            }
        }

        if (entry != null)
        {
            if (e.ClickCount == 2)
            {
                Open(entry, newWindow: Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
                e.Handled = true;
                return;
            }
            _pressEntry = entry;
            _pressPoint = e.GetPosition(ContentHost);
            var mods = Keyboard.Modifiers;
            // По уже выделенному без модификаторов: выделение не трогаем до отпускания — вдруг сейчас потащат всю группу.
            _deferSelect = entry.IsSelected && mods == ModifierKeys.None;
            if (!_deferSelect) ClickSelect(entry, mods);
            else _focus = entry;
            return;
        }

        if (Effective == FinderView.Columns) return;
        // Пустое место: начинаем рамку выделения.
        _banding = true;
        _pressPoint = e.GetPosition(ContentHost);
        _bandBase = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? Pane.Where(p => p.IsSelected).ToHashSet() : new();
        if (_bandBase.Count == 0) SelectOnly(null);
        ContentHost.CaptureMouse();
    }

    private void Content_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            if (_banding) EndBand();
            _pressEntry = null;
            return;
        }
        var p = e.GetPosition(ContentHost);
        if (_banding)
        {
            UpdateBand(p);
            return;
        }
        if (_pressEntry != null && (p - _pressPoint).Length > 5)
        {
            var entry = _pressEntry;
            _pressEntry = null;
            _deferSelect = false;
            StartDragOut(entry);
        }
    }

    private void Content_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_banding)
        {
            EndBand();
            return;
        }
        if (_deferSelect && _pressEntry != null) SelectOnly(_pressEntry);
        _deferSelect = false;
        _pressEntry = null;
    }

    /// <summary>Кнопки "назад/вперёд" на мыши.</summary>
    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (e.ChangedButton == MouseButton.XButton1) { GoBack(); e.Handled = true; }
        else if (e.ChangedButton == MouseButton.XButton2) { GoForward(); e.Handled = true; }
    }

    private void Content_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (IsInside<TextBox>(e.OriginalSource)) return;
        e.Handled = true;
        if (Effective == FinderView.Columns)
        {
            int ci = ColumnIndexFrom(e.OriginalSource);
            if (ci >= 0 && !_columns[ci].IsPreview) SetActiveColumn(ci);
        }
        var entry = EntryFrom(e.OriginalSource);
        if (entry != null)
        {
            if (!entry.IsSelected) SelectOnly(entry);
            ShowItemMenu();
        }
        else ShowBackgroundMenu(null);
    }

    // ----- Рамка выделения -----

    private void UpdateBand(Point p)
    {
        var r = new Rect(_pressPoint, p);
        Band.Visibility = Visibility.Visible;
        Canvas.SetLeft(Band, r.X);
        Canvas.SetTop(Band, r.Y);
        Band.Width = r.Width;
        Band.Height = r.Height;

        var host = Effective == FinderView.Icons ? (FrameworkElement)IconsView : ListView;
        var hit = new HashSet<FileEntry>();
        foreach (var cp in Descendants<ContentPresenter>(host))
        {
            if (cp.Content is not FileEntry entry || !cp.IsVisible) continue;
            // В значках считаем по самому значку и подписи, а не по всей ячейке.
            FrameworkElement target = cp;
            if (Effective == FinderView.Icons && VisualTreeHelper.GetChildrenCount(cp) > 0 && VisualTreeHelper.GetChild(cp, 0) is Grid g)
                target = g;
            var b = target.TransformToAncestor(ContentHost).TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
            if (Effective == FinderView.Icons) b.Inflate(-12, -4);
            if (b.IntersectsWith(r)) hit.Add(entry);
        }
        bool changed = false;
        foreach (var e in Pane)
        {
            bool on = _bandBase.Contains(e) ^ hit.Contains(e);
            if (e.IsSelected != on) { e.IsSelected = on; changed = true; }
        }
        if (changed)
        {
            _focus = Pane.LastOrDefault(e => e.IsSelected);
            _anchor ??= _focus;
            UpdateStatus();
        }
    }

    private void EndBand()
    {
        _banding = false;
        Band.Visibility = Visibility.Collapsed;
        if (ContentHost.IsMouseCaptured) ContentHost.ReleaseMouseCapture();
        _anchor = Pane.FirstOrDefault(e => e.IsSelected);
        OnSelectionChanged();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    // =====================================================================
    //  Клавиатура
    // =====================================================================

    private string _typeAhead = "";
    private DateTime _typeAheadAt;

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;
        if (Keyboard.FocusedElement is TextBox)
        {
            // В поле поиска / переименования клавиши работают как обычно, кроме пары удобных.
            if (Keyboard.FocusedElement == SearchText && e.Key == Key.Down)
            {
                ContentHost.Focus();
                if (Pane.Count > 0) SelectOnly(Pane[0]);
                e.Handled = true;
            }
            return;
        }
        e.Handled = HandleKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
    }

    /// <summary>Горячие клавиши. Вызывается и из окна быстрого просмотра.</summary>
    internal bool HandleKey(Key key, ModifierKeys mods)
    {
        bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift), alt = mods.HasFlag(ModifierKeys.Alt);
        var view = Effective;
        switch (key)
        {
            case Key.Left when alt: GoBack(); return true;
            case Key.Right when alt: GoForward(); return true;
            case Key.Up when alt || ctrl: GoUp(); return true;
            case Key.Back: GoBack(); return true;
            case Key.BrowserBack: GoBack(); return true;
            case Key.BrowserForward: GoForward(); return true;

            case Key.Down when ctrl: OpenSelection(); return true;
            case Key.Up: MoveFocus(view == FinderView.Icons ? -_iconCols : -1, shift); return true;
            case Key.Down: MoveFocus(view == FinderView.Icons ? _iconCols : 1, shift); return true;
            case Key.Left when view == FinderView.Icons: MoveFocus(-1, shift); return true;
            case Key.Right when view == FinderView.Icons: MoveFocus(1, shift); return true;
            case Key.Left when view == FinderView.Columns: ColumnLeft(); return true;
            case Key.Right when view == FinderView.Columns: ColumnRight(); return true;
            case Key.Home: MoveFocus(-100000, shift); return true;
            case Key.End: MoveFocus(100000, shift); return true;
            case Key.PageUp: MoveFocus(view == FinderView.Icons ? -_iconCols * 4 : -15, shift); return true;
            case Key.PageDown: MoveFocus(view == FinderView.Icons ? _iconCols * 4 : 15, shift); return true;

            case Key.Enter when alt: if (Selected.FirstOrDefault() is { } p) ShowPropertiesOf(p.Path); return true;
            case Key.Enter: OpenSelection(newWindow: ctrl); return true;
            case Key.Space: ToggleQuickLook(); return true;
            case Key.Escape:
                if (_quickLook is { IsVisible: true }) { _quickLook.Close(); return true; }
                if (IsSearching) { SearchText.Text = ""; return true; }
                SelectOnly(null);
                return true;
            case Key.F2: if (Selected.Count == 1) BeginRename(Selected[0]); return true;
            case Key.F5: Refresh(); return true;
            case Key.Delete: TrashSelection(); return true;

            case Key.A when ctrl: SelectAll(); return true;
            case Key.C when ctrl && shift: CopyPaths(); return true;
            case Key.C when ctrl: CopyToClipboard(cut: false); return true;
            case Key.X when ctrl: CopyToClipboard(cut: true); return true;
            case Key.V when ctrl: Paste(); return true;
            case Key.D when ctrl: Duplicate(); return true;
            case Key.N when ctrl && shift: NewFolder(); return true;
            case Key.N when ctrl: Finder.Open(CurrentFolder); return true;
            case Key.W when ctrl: Close(); return true;
            case Key.F when ctrl: SearchText.Focus(); SearchText.SelectAll(); return true;
            case Key.L when ctrl:
            case Key.G when ctrl && shift: ShowGoTo(); return true;
            case Key.I when ctrl: if (Selected.FirstOrDefault() is { } i) ShowPropertiesOf(i.Path); else if (!Places.IsVirtual(CurrentFolder)) ShowPropertiesOf(CurrentFolder); return true;
            case Key.D1 when ctrl: SetView(FinderView.Icons); return true;
            case Key.D2 when ctrl: SetView(FinderView.List); return true;
            case Key.D3 when ctrl: SetView(FinderView.Columns); return true;
            case Key.OemPeriod when ctrl && shift: ToggleHidden(); return true;
            case Key.P when ctrl && shift: ToggleInfoPane(); return true;
            case Key.R when ctrl && shift: if (Selected.Count > 1 && !IsSearching && !InArchive) BatchRename(Selected); return true;
            case Key.OemPlus when ctrl: case Key.Add when ctrl: ZoomIcons(+16); return true;
            case Key.OemMinus when ctrl: case Key.Subtract when ctrl: ZoomIcons(-16); return true;
        }
        return false;
    }

    private void ZoomIcons(double delta)
    {
        if (Effective != FinderView.Icons) return;
        IconSizeSlider.Value = Math.Clamp(X.IconSize + delta, IconSizeSlider.Minimum, IconSizeSlider.Maximum);
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        // Ctrl + колесо — размер значков.
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && Effective == FinderView.Icons)
        {
            ZoomIcons(e.Delta > 0 ? 8 : -8);
            e.Handled = true;
            return;
        }
        base.OnPreviewMouseWheel(e);
    }

    /// <summary>Набор первых букв имени — прыжок к файлу (как в Finder).</summary>
    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        base.OnPreviewTextInput(e);
        if (Keyboard.FocusedElement is TextBox || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]) || e.Text == " ") return;
        if ((DateTime.Now - _typeAheadAt).TotalSeconds > 1) _typeAhead = "";
        _typeAheadAt = DateTime.Now;
        _typeAhead += e.Text;
        var match = Pane.FirstOrDefault(x => x.DisplayName.StartsWith(_typeAhead, StringComparison.CurrentCultureIgnoreCase));
        if (match != null)
        {
            SelectOnly(match);
            ScrollIntoView(match);
        }
        e.Handled = true;
    }

    private void ColumnLeft()
    {
        if (_activeCol <= 0) return;
        foreach (var en in _columns[_activeCol].Entries) en.IsSelected = false;
        _activeCol--;
        UpdateColumnTags();
        _focus = _anchor = ActiveColumn?.Entries.FirstOrDefault(x => x.IsSelected);
        TrimColumns(_activeCol + 2);
        UpdateChrome();
    }

    private void ColumnRight()
    {
        if (ActiveColumn is not { } col) return;
        int idx = _columns.IndexOf(col);
        if (idx + 1 >= _columns.Count || _columns[idx + 1].IsPreview || _columns[idx + 1].Entries.Count == 0) return;
        _activeCol = idx + 1;
        UpdateColumnTags();
        SelectOnly(_columns[_activeCol].Entries[0]);
        UpdateChrome();
    }
}
