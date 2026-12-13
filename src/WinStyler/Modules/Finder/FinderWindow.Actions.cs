using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WinStyler.Core.Archives;
using WinStyler.Core.Controls;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Finder;

/// <summary>Действия с файлами: поиск, открытие, переименование, буфер обмена, корзина, меню, перетаскивание.</summary>
public partial class FinderWindow
{
    // =====================================================================
    //  Поиск: по имени, в текущей папке и всех вложенных
    // =====================================================================

    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private CancellationTokenSource? _searchCts;
    private bool _searchRunning, _suppressSearch, _inSearch;

    private bool IsSearching => _inSearch;

    private void SearchText_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = SearchText.Text.Length == 0;
        SearchHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        SearchClear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (_suppressSearch) return;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void SearchText_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SearchText.Text = "";
            ContentHost.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            _searchTimer.Stop();
            RunSearch();
            ContentHost.Focus();
            e.Handled = true;
        }
    }

    private void SearchClear_Click(object sender, RoutedEventArgs e)
    {
        SearchText.Text = "";
        ContentHost.Focus();
    }

    private async void RunSearch()
    {
        _searchCts?.Cancel();
        string q = SearchText.Text.Trim();
        if (q.Length == 0)
        {
            EndSearch();
            return;
        }
        if (!_inSearch) _path = CurrentFolder; // ищем там, где стоим; после поиска вернёмся сюда же
        _inSearch = true;
        _searchRunning = true;

        var cts = _searchCts = new CancellationTokenSource();
        string root = Places.IsVirtual(_path) ? Places.Home : _path;
        bool hidden = X.ShowHidden;
        var found = new List<FileEntry>();
        var gate = new object();

        _items = new();
        ShowItems();
        UpdateChrome();

        var task = Task.Run(() =>
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                MatchCasing = MatchCasing.CaseInsensitive,
                AttributesToSkip = hidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
            };
            try
            {
                if (ArchivePath.TrySplit(root, out var archive, out var inner))
                {
                    var hits = SearchArchive(archive, inner, q, cts.Token).Take(3000).ToList();
                    lock (gate) found.AddRange(hits);
                    return;
                }
                foreach (var info in new DirectoryInfo(root).EnumerateFileSystemInfos("*" + q + "*", options))
                {
                    if (cts.IsCancellationRequested) return;
                    if (!hidden && (info.Name.StartsWith('.') || info.FullName.Contains("\\."))) continue;
                    FileEntry entry;
                    try { entry = FileEntry.From(info, Path.GetDirectoryName(info.FullName)); }
                    catch { continue; }
                    lock (gate)
                    {
                        found.Add(entry);
                        if (found.Count >= 3000) return;
                    }
                }
            }
            catch { /* ignore */ }
        });

        int shown = 0;
        void Flush()
        {
            List<FileEntry> batch;
            lock (gate)
            {
                if (found.Count == shown) return;
                batch = found.ToList();
            }
            shown = batch.Count;
            _items = Sorted(batch);
            ShowItems();
        }

        while (!task.IsCompleted)
        {
            await Task.WhenAny(task, Task.Delay(250));
            if (cts.IsCancellationRequested) return;
            Flush();
        }
        if (cts.IsCancellationRequested) return;
        _searchRunning = false;
        Flush();
        ShowItems();
    }

    private void EndSearch()
    {
        bool was = _inSearch;
        _inSearch = false;
        _searchRunning = false;
        if (!was) return;
        ApplyViewChrome();
        if (Effective == FinderView.Columns) ResetColumns(_path);
        else LoadFolder();
        UpdateChrome();
    }

    private void ClearSearchSilently()
    {
        _searchCts?.Cancel();
        _searchTimer.Stop();
        _suppressSearch = true;
        SearchText.Text = "";
        _suppressSearch = false;
        bool was = _inSearch;
        _inSearch = false;
        _searchRunning = false;
        if (was) ApplyViewChrome();
    }

    // =====================================================================
    //  Открытие
    // =====================================================================

    internal void Open(FileEntry entry, bool newWindow = false)
    {
        if (entry.IsFolder)
        {
            if (newWindow) Finder.Open(entry.Path);
            else Navigate(entry.Path);
            return;
        }
        if (entry.IsArchived)
        {
            _ = OpenArchived(entry, newWindow);
            return;
        }
        // Архив — та же папка.
        if (entry.IsArchiveFile)
        {
            if (newWindow) Finder.Open(entry.Path);
            else Navigate(entry.Path);
            return;
        }
        // Ярлык на папку открываем здесь же, а не в Проводнике Windows.
        if (entry.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) &&
            AppIdentity.ResolveShortcut(entry.Path) is { } target && Directory.Exists(target))
        {
            Navigate(target);
            return;
        }
        Launch(entry.Path, entry.Name);
    }

    private void Launch(string path, string name)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(path) ?? "",
            });
        }
        catch (Exception ex)
        {
            Alert(L.F("Не удалось открыть «{0}»:\n{1}", name, ex.Message));
        }
    }

    private void OpenSelection(bool newWindow = false)
    {
        var sel = Selected;
        if (sel.Count == 1)
        {
            Open(sel[0], newWindow);
            return;
        }
        // Несколько: папки — каждая в своём окне, файлы — каждый своей программой (как в Finder).
        foreach (var e in sel.Take(20))
        {
            if (e.IsFolder) Finder.Open(e.Path);
            else Open(e, newWindow: true);
        }
    }

    // =====================================================================
    //  Переименование — прямо на месте
    // =====================================================================

    private FileEntry? _renaming;
    private TextBox? _renameBox;

    private void BeginRename(FileEntry entry)
    {
        if (entry.IsDrive || entry.IsTrashed) return;
        if (entry.IsArchived && !(ArchivePath.TrySplit(entry.Path, out var archive, out _) && CanEditArchive(archive))) return;
        CommitRename();
        if (!entry.IsSelected) SelectOnly(entry);
        ScrollIntoView(entry);
        _renaming = entry;
        entry.IsRenaming = true;

        Dispatcher.BeginInvoke(() =>
        {
            if (_renaming != entry) return;
            var box = Descendants<TextBox>(ContentHost).FirstOrDefault(t => Equals(t.Tag, "rename") && t.DataContext == entry && t.IsVisible);
            if (box == null)
            {
                entry.IsRenaming = false;
                _renaming = null;
                return;
            }
            _renameBox = box;
            box.Text = entry.Name;
            box.Focus();
            // Как в macOS: выделено имя без расширения — можно сразу печатать новое.
            int dot = entry.IsFolder ? -1 : entry.Name.LastIndexOf('.');
            box.Select(0, dot > 0 ? dot : entry.Name.Length);
            box.PreviewKeyDown -= RenameBox_PreviewKeyDown;
            box.PreviewKeyDown += RenameBox_PreviewKeyDown;
            box.LostKeyboardFocus -= RenameBox_LostKeyboardFocus;
            box.LostKeyboardFocus += RenameBox_LostKeyboardFocus;
        }, DispatcherPriority.Loaded);
    }

    private void RenameBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitRename();
            ContentHost.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelRename();
            e.Handled = true;
        }
    }

    private void RenameBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => CommitRename();

    private void CancelRename()
    {
        if (_renaming != null) _renaming.IsRenaming = false;
        _renaming = null;
        _renameBox = null;
        ContentHost.Focus();
    }

    private void CommitRename()
    {
        var entry = _renaming;
        var box = _renameBox;
        if (entry == null) return;
        _renaming = null;
        _renameBox = null;
        entry.IsRenaming = false;
        if (box == null) return;

        string name = box.Text.Trim();
        if (name.Length == 0 || name == entry.Name) return;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            Alert(L.T("Имя не может содержать символы  \\ / : * ? \" < > |"));
            return;
        }
        if (entry.IsArchived)
        {
            RenameArchived(entry, name);
            return;
        }
        try
        {
            string oldPath = entry.Path;
            entry.Path = FileOperations.Rename(entry.Path, name);
            TagStore.Move(oldPath, entry.Path); // теги переезжают вместе с файлом
            entry.Name = name;
            entry.RefreshName();
        }
        catch (Exception ex)
        {
            Alert(L.F("Не удалось переименовать «{0}»:\n{1}", entry.Name, ex.Message));
        }
    }

    // =====================================================================
    //  Новая папка, дубликат, корзина
    // =====================================================================

    private bool CanWriteHere => !Places.IsVirtual(CurrentFolder) && !IsSearching &&
                                 (!ArchivePath.TrySplit(CurrentFolder, out var archive, out _) || CanEditArchive(archive));

    private void NewFolder_Click(object sender, RoutedEventArgs e) => NewFolder();

    private void NewFolder()
    {
        if (!CanWriteHere) return;
        string dir = CurrentFolder;
        if (ArchivePath.TrySplit(dir, out var archive, out var inner))
        {
            NewArchivedFolder(archive, inner);
            return;
        }
        string path = Path.Combine(dir, FileOperations.UniqueName(dir, L.T("Новая папка")));
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception ex)
        {
            Alert(L.F("Не удалось создать папку:\n{0}", ex.Message));
            return;
        }
        _pendingRename = path;
        if (Effective == FinderView.Columns) RefreshColumn(ActiveColumn);
        else LoadFolder(select: path);
    }

    private async void Duplicate()
    {
        var sel = Selected.Where(e => !e.IsDrive).ToList();
        if (sel.Count == 0 || IsSearching) return;
        if (sel[0].IsArchived)
        {
            if (CanWriteHere) DuplicateArchived(sel);
            return;
        }
        await FileOperations.Copy(sel.Select(s => s.Path), CurrentFolder);
        Refresh();
    }

    private int _selectIndexAfterLoad = -1;

    private async void TrashSelection()
    {
        if (InTrash)
        {
            DeleteForever();
            return;
        }
        var sel = Selected.Where(e => !e.IsDrive).ToList();
        if (sel.Count == 0) return;
        if (sel[0].IsArchived)
        {
            DeleteArchived(sel);
            return;
        }
        _selectIndexAfterLoad = Pane.IndexOf(sel[0]);
        await FileOperations.RunSta(() => ShellActions.MoveToRecycleBin(sel.Select(s => s.Path)));
        if (IsSearching)
        {
            _items = _items.Where(i => File.Exists(i.Path) || Directory.Exists(i.Path)).ToList();
            ShowItems();
        }
        else Refresh();
        Finder.RefreshTrash();
    }

    // =====================================================================
    //  Буфер обмена
    // =====================================================================

    private static readonly HashSet<string> CutPaths = new(StringComparer.OrdinalIgnoreCase);

    private void CopyToClipboard(bool cut)
    {
        var sel = Selected.Where(e => !e.IsDrive).ToList();
        if (sel.Count == 0) return;
        if (sel[0].IsArchived)
        {
            CopyArchived(sel, cut);
            return;
        }
        var files = new StringCollection();
        files.AddRange(sel.Select(s => s.Path).ToArray());
        var data = new DataObject();
        data.SetFileDropList(files);
        // Так Проводник Windows понимает, что файлы "вырезаны", а не скопированы.
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
        try { Clipboard.SetDataObject(data, true); }
        catch { return; }
        MarkCutNow(sel, cut);
    }

    private void MarkCutNow(List<FileEntry> sel, bool cut)
    {
        CutPaths.Clear();
        foreach (var e in Pane.Concat(_items)) e.IsCut = false;
        if (!cut) return;
        foreach (var s in sel)
        {
            CutPaths.Add(s.Path);
            s.IsCut = true;
        }
    }

    private static bool ClipboardHasFiles()
    {
        try { return Clipboard.ContainsFileDropList(); }
        catch { return false; }
    }

    private async void Paste()
    {
        if (!CanWriteHere) return;
        string dir = CurrentFolder;
        if (CurrentArchiveClip() is { } clip)
        {
            await PasteArchived(clip, dir);
            return;
        }
        IDataObject? data;
        try { data = Clipboard.GetDataObject(); }
        catch { return; }
        if (data?.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;

        bool move = data.GetData("Preferred DropEffect") is MemoryStream ms && ms.Length >= 4 && (BitConverter.ToInt32(ms.ToArray(), 0) & 2) != 0;
        if (ArchivePath.TrySplit(dir, out var archive, out var inner))
        {
            if (await AddToArchive(archive, inner, files, move) == null || !move) return;
            CutPaths.Clear();
            try { Clipboard.Clear(); } catch { /* ignore */ }
            return;
        }
        if (move)
        {
            await FileOperations.Move(files, dir);
            CutPaths.Clear();
            try { Clipboard.Clear(); } catch { /* ignore */ }
        }
        else await FileOperations.Copy(files, dir);
        Refresh();
    }

    private void CopyPaths()
    {
        var sel = Selected;
        string text = sel.Count > 0 ? string.Join("\r\n", sel.Select(s => Shown(s.Path))) : Shown(CurrentFolder);
        if (text == Places.Computer) return;
        try { Clipboard.SetText(text); } catch { /* ignore */ }
    }

    // =====================================================================
    //  Прочее
    // =====================================================================

    private void ToggleHidden()
    {
        X.ShowHidden = !X.ShowHidden;
        SettingsStore.SaveSoon();
        Finder.RefreshAll();
    }

    internal static void OpenTerminal(string path)
    {
        if (Places.IsVirtual(path)) return;
        // "C:\" в кавычках ломает разбор аргументов — превращаем в "C:\."
        string dir = path.EndsWith('\\') ? path + "." : path;
        try
        {
            Process.Start(new ProcessStartInfo("wt.exe", $"-d \"{dir}\"") { UseShellExecute = true });
        }
        catch
        {
            try { Process.Start(new ProcessStartInfo("cmd.exe") { WorkingDirectory = path, UseShellExecute = true }); }
            catch { /* ignore */ }
        }
    }

    private static void ShowInWindowsExplorer(FileEntry e) =>
        ExplorerRedirect.OpenSystem("explorer.exe", e.IsDrive ? $"\"{e.Path}\"" : $"/select,\"{e.Path}\"");

    // =====================================================================
    //  Меню
    // =====================================================================

    private void Action_Click(object sender, RoutedEventArgs e) => ShowBackgroundMenu(ActionButton);

    private void ShowItemMenu()
    {
        var sel = Selected;
        if (sel.Count == 0) return;
        var e = sel[0];
        bool one = sel.Count == 1, folder = one && e.IsFolder;
        if (InTrash) { ShowTrashItemMenu(); return; }
        if (one && e.IsDrive) { ShowDriveMenu(e); return; }
        if (e.IsArchived) { ShowArchivedItemMenu(sel); return; }

        var m = new MacMenu();
        m.Item(L.T("Открыть"), () => OpenSelection(), "Enter");
        if (folder) m.Item(L.T("Открыть в новом окне"), () => Finder.Open(e.Path), "Ctrl+Enter");
        if (one && !e.IsFolder) m.Item(L.T("Открыть с помощью…"), () => FileOperations.OpenWith(e.Path));
        m.Item(L.T("Быстрый просмотр"), ToggleQuickLook, L.T("Пробел"));
        m.Separator();
        if (!e.IsDrive)
        {
            if (one) m.Item(L.T("Переименовать"), () => BeginRename(e), "F2");
            m.Item(L.T("Копировать"), () => CopyToClipboard(cut: false), "Ctrl+C");
            m.Item(L.T("Вырезать"), () => CopyToClipboard(cut: true), "Ctrl+X");
            if (!IsSearching) m.Item(L.T("Дублировать"), Duplicate, "Ctrl+D");
        }
        m.Item(L.T("Скопировать путь"), CopyPaths, "Ctrl+Shift+C");
        var quick = QuickActionsFor(sel, archives: false).ToList();
        if (quick.Count > 0)
        {
            m.Separator().Header(L.T("Быстрые действия"));
            foreach (var (_, title, act) in quick) m.Item(title, act, title == L.T("Конвертировать") ? "›" : null);
        }
        AddArchiveSection(m, sel);
        var taggable = sel.Where(s => !s.IsDrive && !Places.IsVirtual(s.Path)).Select(s => s.Path).ToList();
        if (taggable.Count > 0)
        {
            m.Separator().Header(L.T("Теги"));
            var dots = TagDots(taggable, 13, center: false, afterClick: () => m.CloseMenu());
            dots.Margin = new Thickness(8, 0, 8, 4);
            m.Custom(dots);
        }
        m.Separator();
        if (folder)
        {
            if (IsFavorite(e.Path)) m.Item(L.T("Убрать из бокового меню"), () => RemoveFavorite(e.Path));
            else m.Item(L.T("Добавить в боковое меню"), () => AddFavorite(e.Path));
            m.Item(L.T("Открыть в Терминале"), () => OpenTerminal(e.Path));
        }
        if ((IsSearching || Places.IsVirtual(_path)) && one && !e.IsDrive) m.Item(L.T("Показать папку с файлом"), () => Navigate(Path.GetDirectoryName(e.Path)!, select: e.Path));
        if (one) m.Item(L.T("Показать в Проводнике Windows"), () => ShowInWindowsExplorer(e));
        if (one) m.Item(L.T("Свойства"), () => ShowPropertiesOf(e.Path), "Alt+Enter");
        // Всё остальное из меню Windows (архиваторы, Git, Defender, «Отправить»…) — отдельным меню.
        var shellPaths = sel.Where(s => !Places.IsVirtual(s.Path)).Select(s => s.Path).ToList();
        if (shellPaths.Count > 0)
            m.Item(L.T("Другие параметры"), () =>
            {
                var more = new MacMenu();
                AddShellEntries(more, ShellEntries(shellPaths));
                if (!more.IsEmpty) more.ShowAtCursor(ContentHost);
            }, "›");
        if (!e.IsDrive)
        {
            m.Separator();
            m.Item(L.T("Переместить в корзину"), TrashSelection, "Delete");
        }
        m.ShowAtCursor(ContentHost);
    }

    private void ShowBackgroundMenu(FrameworkElement? anchor)
    {
        string dir = CurrentFolder;
        bool inArchive = ArchivePath.TrySplit(dir, out var archive, out _);
        var m = new MacMenu();
        if (inArchive)
        {
            m.Item(L.T("Распаковать всё…"), () => ExtractWithDialog(archive, Array.Empty<string>()));
            m.Item(L.T("Проверить архив"), () => TestArchive(archive));
            m.Separator();
        }
        m.Item(L.T("Новая папка"), NewFolder, "Ctrl+Shift+N", enabled: CanWriteHere);
        if (!inArchive) m.Item(L.T("Новый текстовый файл"), NewTextFile, enabled: CanWriteHere);
        m.Item(L.T("Вставить"), Paste, "Ctrl+V", enabled: CanWriteHere && ClipboardHasFiles());

        m.Separator().Header(L.T("Вид"));
        m.Item(L.T("Значки"), () => SetView(FinderView.Icons), "Ctrl+1", check: _view == FinderView.Icons);
        m.Item(L.T("Список"), () => SetView(FinderView.List), "Ctrl+2", check: _view == FinderView.List);
        m.Item(L.T("Колонки"), () => SetView(FinderView.Columns), "Ctrl+3", check: _view == FinderView.Columns);

        m.Separator().Header(L.T("Сортировка"));
        foreach (var (label, sort) in new[] { (L.T("По имени"), FinderSort.Name), (L.T("По дате изменения"), FinderSort.Modified), (L.T("По размеру"), FinderSort.Size), (L.T("По типу"), FinderSort.Kind) })
            m.Item(label, () => { X.SortBy = sort; ApplySort(); }, check: X.SortBy == sort);
        m.Item(L.T("По убыванию"), () => { X.SortDescending = !X.SortDescending; ApplySort(); }, check: X.SortDescending);
        m.Item(L.T("Папки в начале"), () => { X.FoldersFirst = !X.FoldersFirst; ApplySort(); }, check: X.FoldersFirst);

        m.Separator();
        m.Item(L.T("Показывать скрытые файлы"), ToggleHidden, "Ctrl+Shift+.", check: X.ShowHidden);
        m.Item(L.T("Показывать расширения"), () => { X.ShowExtensions = !X.ShowExtensions; SettingsStore.NotifyChanged(); }, check: X.ShowExtensions);
        m.Item(L.T("Размеры папок в списке"), () => { X.FolderSizes = !X.FolderSizes; SettingsStore.SaveSoon(); Reload(); }, check: X.FolderSizes);
        m.Item(L.T("Панель сведений"), ToggleInfoPane, "Ctrl+Shift+P", check: X.ShowInfoPane);

        m.Separator();
        if (inArchive)
        {
            m.Item(L.T("Показать архив в папке"), () => Navigate(FolderAbove(archive)!, select: Shown(archive)));
            m.Item(L.T("Перейти к папке…"), ShowGoTo, "Ctrl+L");
            m.Item(L.T("Свойства архива"), () => ShowPropertiesOf(archive));
        }
        else if (!Places.IsVirtual(dir))
        {
            m.Item(L.T("Открыть в Терминале"), () => OpenTerminal(dir));
            m.Item(L.T("Открыть в Проводнике Windows"), () => ExplorerRedirect.OpenSystem("explorer.exe", $"\"{dir}\""));
            m.Item(L.T("Перейти к папке…"), ShowGoTo, "Ctrl+L");
            m.Item(L.T("Свойства папки"), () => FileOperations.ShowProperties(dir), "Ctrl+I");
        }
        else m.Item(L.T("Открыть в Проводнике Windows"), () => ExplorerRedirect.OpenSystem("explorer.exe", "shell:MyComputerFolder"));
        m.Item(L.T("Обновить"), Refresh, "F5");
        if (dir == Places.Trash) m.Separator().Item(L.T("Очистить Корзину…"), EmptyTrash, enabled: _items.Count > 0);

        if (anchor != null) m.ShowBelow(anchor, 6, alignRight: true);
        else m.ShowAtCursor(ContentHost);
    }

    /// <summary>Кнопка тегов на панели: цветные кружки для выделенных файлов.</summary>
    private void Tag_Click(object sender, RoutedEventArgs e)
    {
        var paths = Selected.Where(s => !s.IsDrive && !s.IsArchived && !Places.IsVirtual(s.Path)).Select(s => s.Path).ToList();
        var m = new MacMenu();
        if (paths.Count == 0)
        {
            m.Header(L.T("Выберите файлы, чтобы поставить тег"));
            m.Separator().Header(L.T("Показать файлы с тегом"));
            foreach (var c in TagStore.All) m.Item(TagStore.Name(c), () => Navigate(Places.TagPath(c)));
        }
        else
        {
            m.Header(paths.Count == 1 ? L.T("Теги для «") + Path.GetFileName(paths[0].TrimEnd('\\')) + "»" : L.T("Теги для ") + FileOperations.Plural(paths.Count, L.T("объекта"), L.T("объектов"), L.T("объектов")));
            var dots = TagDots(paths, 16, center: false, afterClick: () => m.CloseMenu());
            dots.Margin = new Thickness(8, 2, 8, 6);
            m.Custom(dots);
        }
        m.ShowBelow(TagButton, 6, alignRight: true);
    }

    // =====================================================================
    //  Перетаскивание
    // =====================================================================

    private FileEntry? _dropTarget;

    private void StartDragOut(FileEntry entry)
    {
        if (!entry.IsSelected) SelectOnly(entry);
        var entries = Selected.Where(e => !e.IsDrive).ToList();
        var paths = entries.Select(e => e.Path).ToArray();
        if (paths.Length == 0) return;
        if (entries[0].IsArchived) DragArchived(entry, entries);
        else RunDrag(entry, entries, new DataObject(DataFormats.FileDrop, paths));
    }

    private void RunDrag(FileEntry entry, List<FileEntry> entries, DataObject data)
    {
        try
        {
            // Полупрозрачная картинка файлов едет за курсором.
            var first = entries.Contains(entry) ? entry : entries[0];
            var icons = new[] { first }.Concat(entries.Where(e => e != first)).Take(3).Select(e => e.Icon).ToList();
            DragGhost.Run(ContentHost, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link,
                icons, first.DisplayName, entries.Count);
        }
        catch { /* ignore */ }
        SetDropTarget(null);
    }

    private void SetDropTarget(FileEntry? entry)
    {
        if (_dropTarget == entry) return;
        if (_dropTarget != null) _dropTarget.IsDropTarget = false;
        _dropTarget = entry;
        if (entry != null) entry.IsDropTarget = true;
    }

    /// <summary>Куда упадут файлы: на папку под курсором или в открытую папку.</summary>
    private string DropFolderAt(DragEventArgs e, out FileEntry? folderEntry)
    {
        folderEntry = EntryFrom(e.OriginalSource) is { IsSelected: false } f && AcceptsFiles(f) ? f : null;
        if (folderEntry != null) return folderEntry.Path;
        if (Effective == FinderView.Columns)
        {
            int ci = ColumnIndexFrom(e.OriginalSource);
            if (ci >= 0 && !_columns[ci].IsPreview) return _columns[ci].Path;
        }
        return IsSearching ? Places.Computer : CurrentFolder;
    }

    private static DragDropEffects DropEffectFor(DragEventArgs e, string targetDir)
    {
        if (_archiveDrag is { } drag) return EffectFor(drag, e.KeyStates, targetDir);
        // На «Корзину» — удалить (кроме того, что уже лежит в корзине).
        if (targetDir == Places.Trash)
            return e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } t &&
                   !t.Any(f => f.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase))
                ? DragDropEffects.Move : DragDropEffects.None;
        bool intoArchive = ArchivePath.TrySplit(targetDir, out var archive, out _);
        if (intoArchive && !CanEditArchive(archive)) return DragDropEffects.None;
        if (Places.IsVirtual(targetDir) || e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
            return DragDropEffects.None;
        // В саму себя, внутрь себя или туда же, где лежат, — нельзя.
        foreach (var f in files)
        {
            if (Places.Same(f, targetDir) || intoArchive && Places.Same(f, archive) || targetDir.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return DragDropEffects.None;
        }
        if (files.All(f => Places.Same(Path.GetDirectoryName(f.TrimEnd('\\')) ?? "", targetDir))) return DragDropEffects.None;

        DragDropEffects want;
        if ((e.KeyStates & DragDropKeyStates.ControlKey) != 0) want = DragDropEffects.Copy;
        else if ((e.KeyStates & DragDropKeyStates.ShiftKey) != 0) want = DragDropEffects.Move;
        else if (intoArchive) want = DragDropEffects.Copy; // оригиналы остаются: архив — обычно копия
        else
        {
            // Как в Проводнике: на том же диске — перенос, на другой — копия.
            bool sameDrive = string.Equals(Path.GetPathRoot(files[0]), Path.GetPathRoot(targetDir), StringComparison.OrdinalIgnoreCase);
            want = sameDrive ? DragDropEffects.Move : DragDropEffects.Copy;
        }
        if ((e.AllowedEffects & want) != 0) return want;
        return (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private async void DropFiles(DragEventArgs e, string targetDir)
    {
        if (targetDir == Places.Trash)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] trash) DropToTrash(trash);
            return;
        }
        var effect = DropEffectFor(e, targetDir);
        if (_archiveDrag is { } drag)
        {
            e.Effects = effect;
            if (effect != DragDropEffects.None) await PlaceArchived(drag.Archive, drag.Inner, targetDir, effect == DragDropEffects.Move);
            return;
        }
        if (effect == DragDropEffects.None || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        e.Effects = effect;
        if (ArchivePath.TrySplit(targetDir, out var archive, out var inner))
        {
            // Оригиналы при переносе убираем сами и только после записи архива: услышав «перенос», отдающая программа удалила бы их сразу.
            e.Effects = DragDropEffects.Copy;
            await AddToArchive(archive, inner, files, effect == DragDropEffects.Move);
            return;
        }
        if (effect == DragDropEffects.Move) await FileOperations.Move(files, targetDir);
        else await FileOperations.Copy(files, targetDir);
        Refresh();
    }

    private void Content_DragOver(object sender, DragEventArgs e)
    {
        string dir = DropFolderAt(e, out var folder);
        e.Effects = DropEffectFor(e, dir);
        SetDropTarget(e.Effects != DragDropEffects.None ? folder : null);
        SpringOver(e.Effects != DragDropEffects.None ? folder : null);
        e.Handled = true;
    }

    private void Content_DragLeave(object sender, DragEventArgs e)
    {
        SetDropTarget(null);
        SpringOver(null);
    }

    private void Content_Drop(object sender, DragEventArgs e)
    {
        string dir = DropFolderAt(e, out _);
        SetDropTarget(null);
        SpringOver(null);
        e.Handled = true;
        DropFiles(e, dir);
    }

    /// <summary>Папку бросили на пустое место боковой панели — добавляем в "Избранное".</summary>
    private void Sidebar_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetData(DataFormats.FileDrop) is string[] f && f.Any(Directory.Exists) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private void Sidebar_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (var f in files.Where(Directory.Exists)) AddFavorite(f);
    }

    // =====================================================================
    //  Быстрый просмотр (пробел)
    // =====================================================================

    private QuickLookWindow? _quickLook;

    private FileEntry? QuickLookTarget => _focus is { IsSelected: true } f && Pane.Contains(f) ? f : Selected.FirstOrDefault();

    private void ToggleQuickLook()
    {
        if (_quickLook is { IsVisible: true })
        {
            _quickLook.Close();
            return;
        }
        if (QuickLookTarget is not { } entry) return;
        _quickLook = new QuickLookWindow(this);
        _quickLook.Closed += (_, _) =>
        {
            _quickLook = null;
            Activate();
            UpdateSelectionBrushes();
        };
        _quickLook.ShowEntry(entry);
        _quickLook.Show();
    }

    private void UpdateQuickLook()
    {
        if (_quickLook is { IsVisible: true } && QuickLookTarget is { } entry) _quickLook.ShowEntry(entry);
    }
}
