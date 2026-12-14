using System.IO;
using System.Windows;
using System.Windows.Interop;
using WinStyler.Core.Controls;
using WinStyler.Core.Platform;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Finder;

/// <summary>
/// Корзина внутри нашего Проводника (без окна Проводника Windows),
/// меню дисков и системные пункты меню («Другие параметры»).
/// </summary>
public partial class FinderWindow
{
    private bool InTrash => _path == Places.Trash && !IsSearching;

    internal bool ShowsTrash => _path == Places.Trash;

    internal void ReloadIfTrash()
    {
        if (_path == Places.Trash && _ready) Reload();
    }

    private IntPtr Hwnd => new WindowInteropHelper(this).Handle;

    // =====================================================================
    //  Корзина
    // =====================================================================

    /// <summary>Показать / спрятать панель Корзины и обновить подпись на ней.</summary>
    private void UpdateTrashBar()
    {
        TrashBar.Visibility = InTrash ? Visibility.Visible : Visibility.Collapsed;
        if (!InTrash) return;
        long total = _items.Where(i => i.Size > 0).Sum(i => i.Size);
        TrashText.Text = _items.Count == 0
            ? L.T("Корзина пуста")
            : $"{FileOperations.Plural(_items.Count, L.T("объект"), L.T("объекта"), L.T("объектов"))}, {FileOperations.FormatSize(total)}";
        EmptyTrashButton.IsEnabled = _items.Count > 0;
        RestoreButton.IsEnabled = _items.Any(i => i.IsSelected);
        EmptyTrashButton.Opacity = EmptyTrashButton.IsEnabled ? 1 : 0.4;
        RestoreButton.Opacity = RestoreButton.IsEnabled ? 1 : 0.4;
    }

    private void Restore_Click(object sender, RoutedEventArgs e) => RestoreSelection();

    private void EmptyTrash_Click(object sender, RoutedEventArgs e) => EmptyTrash();

    internal void EmptyTrash()
    {
        int count = InTrash ? _items.Count : RecycleBin.Enumerate().Count;
        if (count == 0) return;
        if (!MacDialog.Confirm(this, L.T("Удалить всё из Корзины навсегда?"),
                L.F("{0} будут удалены. Это действие нельзя отменить.", FileOperations.Plural(count, L.T("объект"), L.T("объекта"), L.T("объектов"))),
                L.T("Очистить"), destructive: true))
            return;
        RunTrashOp(RecycleBin.Empty);
    }

    /// <summary>Вернуть выбранное на место (кнопка «Вернуть», пункт меню).</summary>
    private void RestoreSelection()
    {
        var sel = Selected.Where(e => e.IsTrashed).ToList();
        if (sel.Count == 0) return;
        _selectIndexAfterLoad = Pane.IndexOf(sel[0]);
        var errors = new List<string>();
        RunTrashOp(() =>
        {
            foreach (var e in sel)
            {
                try
                {
                    if (RecycleBin.FromDataPath(e.Path) is { } item) RecycleBin.Restore(item);
                }
                catch (Exception ex)
                {
                    errors.Add($"{e.Name}: {ex.Message}");
                }
            }
        }, errors);
    }

    /// <summary>Удалить выбранное из Корзины навсегда (Delete в Корзине).</summary>
    private void DeleteForever()
    {
        var sel = Selected.Where(e => e.IsTrashed).ToList();
        if (sel.Count == 0) return;
        string what = sel.Count == 1 ? $"«{sel[0].Name}»" : FileOperations.Plural(sel.Count, L.T("объект"), L.T("объекта"), L.T("объектов"));
        if (!MacDialog.Confirm(this, L.F("Удалить {0} навсегда?", what), L.T("Это действие нельзя отменить."), L.T("Удалить"), destructive: true))
            return;
        _selectIndexAfterLoad = Pane.IndexOf(sel[0]);
        var errors = new List<string>();
        RunTrashOp(() =>
        {
            foreach (var e in sel)
            {
                try
                {
                    if (RecycleBin.FromDataPath(e.Path) is { } item) RecycleBin.Delete(item);
                }
                catch (Exception ex)
                {
                    errors.Add($"{e.Name}: {ex.Message}");
                }
            }
        }, errors);
    }

    /// <summary>Операция с Корзиной в фоне, затем обновить все окна, где открыта Корзина.</summary>
    private async void RunTrashOp(Action op, List<string>? errors = null)
    {
        IsEnabled = false;
        try { await Task.Run(op); }
        catch (Exception ex) { errors?.Add(ex.Message); }
        finally { IsEnabled = true; }
        Finder.RefreshTrash();
        if (errors is { Count: > 0 })
            MacDialog.Alert(this, L.T("Не всё получилось"), string.Join("\n", errors.Take(8)));
    }

    /// <summary>Меню объекта в Корзине.</summary>
    private void ShowTrashItemMenu()
    {
        var sel = Selected.Where(s => s.IsTrashed).ToList();
        if (sel.Count == 0) return;
        var e = sel[0];
        var m = new MacMenu();
        m.Item(L.T("Вернуть"), RestoreSelection);
        m.Item(L.T("Быстрый просмотр"), ToggleQuickLook, L.T("Пробел"));
        if (sel.Count == 1 && Directory.Exists(e.Extra))
            m.Item(L.T("Открыть папку, откуда удалён"), () => Finder.Open(e.Extra!));
        m.Separator();
        m.Item(L.T("Удалить навсегда…"), DeleteForever, "Delete");
        m.Separator();
        m.Item(L.T("Очистить Корзину…"), EmptyTrash);
        m.ShowAtCursor(ContentHost);
    }

    /// <summary>Файлы бросили на «Корзину» в боковой панели.</summary>
    private async void DropToTrash(string[] files)
    {
        var list = files.Where(f => f.TrimEnd('\\').Length > 2).ToList(); // диск целиком в корзину не кладём
        if (list.Count == 0) return;
        await FileOperations.RunSta(() => ShellActions.MoveToRecycleBin(list));
        Refresh();
        Finder.RefreshTrash();
    }

    // =====================================================================
    //  Диски
    // =====================================================================

    /// <summary>Системные пункты, которые у нас уже есть своими — их из меню Windows не берём.</summary>
    private static readonly HashSet<string> OwnVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "explore", "expand", "opennewwindow", "opennewtab", "opennewprocess", "cut", "copy", "paste", "delete",
        "rename", "properties", "link", "pintohome", "unpinfromhome", "find", "copyaspath", "eject",
    };

    private static readonly string[] OwnTexts =
    {
        L.T("Открыть"), L.T("Развернуть"), L.T("Свернуть"), L.T("Копировать"), L.T("Копир."), L.T("Вырезать"), L.T("Вставить"), L.T("Переименовать"), L.T("Переим."),
        L.T("Удалить"), L.T("Свойства"), L.T("Создать ярлык"), L.T("Открыть в новой вкладке"), L.T("Открыть в новом окне"), L.T("Извлечь"),
        L.T("Закрепить на панели быстрого доступа"), L.T("Открепить от панели быстрого доступа"), L.T("Копировать как путь"),
    };

    private ShellContextMenu? _shellMenu;

    /// <summary>Пункты из меню Windows (BitLocker, Defender, Git, архиваторы…) — в нашем стиле.</summary>
    private List<ShellContextMenu.Entry> ShellEntries(IReadOnlyList<string> paths)
    {
        _shellMenu?.Dispose();
        _shellMenu = null;
        // Объекты из разных папок (результаты поиска) Windows в одно меню не собирает — берём первый.
        var same = paths.Where(p => Places.Same(Path.GetDirectoryName(p.TrimEnd('\\')) ?? "", Path.GetDirectoryName(paths[0].TrimEnd('\\')) ?? "")).ToList();
        _shellMenu = ShellContextMenu.Create(Hwnd, same);
        return _shellMenu?.Entries.ToList() ?? new();
    }

    private static bool IsOwn(ShellContextMenu.Entry e) =>
        OwnVerbs.Contains(e.Verb) || OwnTexts.Any(t => string.Equals(t, e.Text.TrimEnd('.', '…', ' '), StringComparison.CurrentCultureIgnoreCase)
                                                    || string.Equals(t, e.Text, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Добавить в меню системные пункты (подменю открываются отдельным меню у курсора).</summary>
    private void AddShellEntries(MacMenu m, IEnumerable<ShellContextMenu.Entry> entries)
    {
        var menu = _shellMenu;
        foreach (var e in entries)
        {
            if (e.IsSeparator) { m.Separator(); continue; }
            if (IsOwn(e)) continue;
            if (e.IsSubmenu)
            {
                var children = e.Children.ToList();
                m.Item(e.Text, () => ShowShellSubmenu(children), "›");
            }
            else m.Item(e.Text, () => menu?.Invoke(e), check: e.Checked, enabled: e.Enabled);
        }
    }

    private void ShowShellSubmenu(List<ShellContextMenu.Entry> entries)
    {
        var m = new MacMenu();
        AddShellEntries(m, entries);
        if (!m.IsEmpty) m.ShowAtCursor(ContentHost);
    }

    /// <summary>Меню диска — как в Проводнике Windows, но в нашем стиле.</summary>
    private void ShowDriveMenu(FileEntry e)
    {
        string root = e.Path;
        DriveInfo? d = null;
        try { d = new DriveInfo(root); } catch { /* ignore */ }
        bool ready = d?.IsReady == true;
        bool removable = d?.DriveType is DriveType.Removable or DriveType.CDRom;
        bool system = Places.Same(root, Path.GetPathRoot(Environment.SystemDirectory) ?? "");
        string letter = root.TrimEnd('\\').TrimEnd(':');

        var m = new MacMenu();
        m.Item(L.T("Открыть"), () => Navigate(root), "Enter");
        m.Item(L.T("Открыть в новом окне"), () => Finder.Open(root), "Ctrl+Enter");
        m.Item(L.T("Быстрый просмотр"), ToggleQuickLook, L.T("Пробел"));
        if (removable) m.Item(L.T("Извлечь"), () => Eject(root));
        m.Separator();
        m.Item(L.T("Скопировать путь"), CopyPaths, "Ctrl+Shift+C");
        if (IsFavorite(root)) m.Item(L.T("Убрать из бокового меню"), () => RemoveFavorite(root));
        else m.Item(L.T("Добавить в боковое меню"), () => AddFavorite(root));
        if (ready) m.Item(L.T("Открыть в Терминале"), () => OpenTerminal(root));

        if (ready)
        {
            m.Separator().Header(L.T("Обслуживание"));
            m.Item(L.T("Очистка диска"), () => ShellActions.Open("cleanmgr.exe", $"/d {letter}"));
            m.Item(L.T("Оптимизация"), () => ShellActions.Open("dfrgui.exe"));
            m.Item(L.T("Проверить на ошибки…"), () => CheckDisk(letter));
            if (!system) m.Item(L.T("Форматировать…"), () => FormatDrive(root));
        }

        var shell = ShellEntries(new[] { root });
        if (shell.Any(s => !s.IsSeparator && !IsOwn(s)))
        {
            m.Separator().Header("Windows");
            // «Форматировать» — уже есть выше; «Поделиться» Windows 11 с дисками не работает — даём вкладку «Доступ».
            AddShellEntries(m, shell.Where(s => s.Verb is not ("format" or "Windows.Share")));
            if (shell.Any(s => s.Verb == "Windows.Share")) m.Item(L.T("Общий доступ…"), () => FileOperations.ShowProperties(root, L.T("Доступ")));
        }

        m.Separator();
        m.Item(L.T("Свойства"), () => FileOperations.ShowProperties(root), "Alt+Enter");
        m.ShowAtCursor(ContentHost);
    }

    /// <summary>Проверка диска: chkdsk в окне Терминала с правами администратора (как «Проверить» в свойствах диска).</summary>
    private static void CheckDisk(string letter)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Core.Platform.SystemExe.Cmd, $"/k chkdsk {letter}: /scan")
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory,
            });
        }
        catch { /* отменили запрос UAC */ }
    }

    private void FormatDrive(string root)
    {
        int index = char.ToUpperInvariant(root[0]) - 'A';
        if (index is < 0 or > 25) return;
        SHFormatDrive(Hwnd, (uint)index, 0xFFFF /* SHFMT_ID_DEFAULT */, 0);
        BuildSidebar();
        if (_path == Places.Computer) Reload();
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern uint SHFormatDrive(IntPtr hwnd, uint drive, uint fmtID, uint options);
}
