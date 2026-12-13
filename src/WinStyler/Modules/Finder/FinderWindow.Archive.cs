using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using WinStyler.Core.Archives;
using WinStyler.Core.Controls;
using WinStyler.Core.Interop;
using WinStyler.Core.Localization;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;

namespace WinStyler.Modules.Finder;

/// <summary>
/// Архивы как папки: открыть, посмотреть, распаковать, добавить, удалить, переименовать.
/// Путь внутри архива — продолжение пути к нему (<c>C:\Загрузки\Отчёты.zip\2026</c>), поэтому история,
/// строка пути и все виды работают сами. Чтение и запись — в <c>Core/Archives</c>, здесь только окно.
/// </summary>
public partial class FinderWindow
{
    private const string ZipGlyph = "\uF012", FolderGlyph = "\uE8B7";

    // =====================================================================
    //  Где мы
    // =====================================================================

    /// <summary>Архив, открытый из другого архива, лежит во временной папке. Здесь — где он находится на самом деле.</summary>
    private static readonly Dictionary<string, string> NestedOrigin = new(StringComparer.OrdinalIgnoreCase);

    private bool InArchive => ArchivePath.IsInArchive(CurrentFolder);

    /// <summary>Путь, который показываем человеку.</summary>
    private static string Shown(string path) =>
        ArchivePath.TrySplit(path, out var file, out var inner) && NestedOrigin.TryGetValue(file, out var origin) ? ArchivePath.Combine(origin, inner) : path;

    /// <summary>Папка уровнем выше; из вложенного архива — в тот, где он лежит.</summary>
    private static string? FolderAbove(string path) =>
        Path.GetDirectoryName(NestedOrigin.GetValueOrDefault(path, path).TrimEnd('\\'));

    /// <summary>Настоящая папка на диске, в которой лежит архив (даже если он сам был в архиве).</summary>
    private static string DiskFolderOf(string archive) =>
        Path.GetDirectoryName(ArchivePath.TrySplit(Shown(archive), out var file, out _) ? file : archive)!;

    private static string? GlyphOf(string path) =>
        ArchivePath.TrySplit(path, out _, out var inner) ? inner.Length == 0 ? ZipGlyph : null : Places.GlyphFor(path);

    private static bool CanEditArchive(string file) =>
        ArchivePath.IsZipName(file) && !ArchiveTemp.Contains(file) && ArchiveCache.Peek(file)?.CanEdit != false;

    private static List<FileEntry> EnumerateArchive(string file, string inner, CancellationToken ct)
    {
        var index = ArchiveCache.Get(file, ct);
        if (index.Find(inner) is not { IsFolder: true } folder)
            throw new ArchiveException(L.F("Папки «{0}» больше нет в архиве.", ArchivePath.NameOf(inner)));
        // Скрытые файлы показываем всегда (полупрозрачными): иначе непонятно, что именно распакуется или удалится.
        return folder.Children.Select(n => FileEntry.FromArchive(file, n)).ToList();
    }

    private static IEnumerable<FileEntry> SearchArchive(string file, string inner, string query, CancellationToken ct) =>
        ArchiveCache.Get(file, ct).Find(inner)?.SelfAndDescendants().Skip(1)
            .Where(n => n.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .Select(n => FileEntry.FromArchive(file, n, Shown(ArchivePath.Combine(file, ArchivePath.Parent(n.Path)))))
        ?? Enumerable.Empty<FileEntry>();

    /// <summary>Полоска над содержимым: это архив, что в нём и кнопка «Распаковать».</summary>
    private void UpdateArchiveBar()
    {
        bool on = ArchivePath.TrySplit(CurrentFolder, out var file, out _);
        ArchiveBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        var index = ArchiveCache.Peek(file);
        var parts = new List<string> { L.F("Архив {0}", index?.Format ?? Path.GetExtension(file).TrimStart('.').ToUpperInvariant()) };
        if (index != null)
        {
            parts.Add($"{FileOperations.Plural(index.FileCount, L.T("файл"), L.T("файла"), L.T("файлов"))}, {FileOperations.FormatSize(index.TotalSize)}");
            if (!index.CanEdit) parts.Add(L.T("только чтение"));
            if (index.HasEncrypted) parts.Add(L.T("с паролем"));
            if (index.UnsafeCount > 0) parts.Add(L.F("скрыто опасных объектов: {0}", index.UnsafeCount));
        }
        ArchiveText.Text = string.Join(" · ", parts);
        ArchiveButton.Content = Pane.Any(e => e.IsSelected) ? L.T("Распаковать выбранное…") : L.T("Распаковать…");
        ArchiveButton.IsEnabled = index is { FileCount: > 0 } or { FolderCount: > 0 };
        ArchiveButton.Opacity = ArchiveButton.IsEnabled ? 1 : 0.4;
    }

    private void ArchiveExtract_Click(object sender, RoutedEventArgs e) => ExtractSelected();

    /// <summary>Введённый вручную путь: папка, файл, архив или что-то внутри архива.</summary>
    private async void GoToPath(string target)
    {
        if (ArchivePath.TrySplit(target, out var file, out var inner))
        {
            var index = inner.Length > 0 ? await ReadArchive(file) : null;
            if (index?.Find(inner) is { IsFolder: false } node)
                Navigate(ArchivePath.Combine(file, ArchivePath.Parent(node.Path)), select: target);
            else Navigate(target);
        }
        else if (File.Exists(target)) Navigate(Path.GetDirectoryName(target)!, select: target);
        else Navigate(target);
    }

    // =====================================================================
    //  Общее для всех операций
    // =====================================================================

    /// <summary>Выполнить в фоне с окошком хода. null — отменили или не получилось (сообщение уже показано).</summary>
    private async Task<T?> RunJob<T>(string title, string archive, Func<ArchiveProgress, CancellationToken, T> work) where T : class
    {
        try
        {
            return await ArchiveJobs.Run(this, title, work);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            ArchiveErrors.Log($"{title} ({archive})", ex);
            MacDialog.Alert(this, L.T("Не получилось"), $"{Path.GetFileName(archive)}: {ArchiveErrors.Describe(ex)}");
            return null;
        }
    }

    private Task<ArchiveIndex?> ReadArchive(string archive) => RunJob(L.T("Чтение архива"), archive, (_, ct) => ArchiveCache.Get(archive, ct));

    private static bool NeedsPassword(string archive, IEnumerable<ArchiveNode> nodes) =>
        ArchivePath.IsZipName(archive) && !ArchivePasswords.IsKnown(archive) &&
        nodes.Any(n => n.SelfAndDescendants().Any(x => x.Entry is { IsFolder: false, Encrypted: true }));

    /// <summary>Если выбранное зашифровано — спросить пароль, пока не подойдёт. false — передумали.</summary>
    private async Task<bool> Unlock(string archive, IReadOnlyCollection<ArchiveNode> nodes)
    {
        string text = L.T("Чтобы открыть файлы, введите пароль. Он нигде не сохраняется.");
        while (NeedsPassword(archive, nodes))
        {
            if (MacDialog.Password(this, L.F("«{0}» защищён паролем", Path.GetFileName(archive)), text, L.T("Открыть")) is not { } password) return false;
            if (await RunJob(L.T("Проверка пароля"), archive, (_, ct) => new StrongBox<bool>(ArchivePasswords.TryUnlock(archive, password, ct))) is not { } ok) return false;
            if (!ok.Value) text = L.T("Пароль не подошёл. Попробуйте ещё раз.");
        }
        return true;
    }

    /// <summary>Вопрос «такой файл уже есть». Задаёт его рабочий поток, а показываем — в потоке окна.</summary>
    private ConflictResolver AskConflicts() => new(c =>
    {
        var (choice, all) = Dispatcher.Invoke(() => MacDialog.Choose(this, L.F("«{0}» уже есть", ArchivePath.NameOf(c.Name)),
            L.F("Сейчас здесь: {0}, изменён {1}", FileOperations.FormatSize(c.OldSize), FileOperations.FormatDate(c.OldModified)) + "\n" +
            L.F("Новый: {0}, изменён {1}", FileOperations.FormatSize(c.NewSize), FileOperations.FormatDate(c.NewModified)),
            new[] { L.T("Отмена"), L.T("Пропустить"), L.T("Заменить"), L.T("Оставить оба") }, L.T("Так же поступить с остальными")));
        return (choice switch
        {
            1 => ConflictAction.Skip,
            2 => ConflictAction.Replace,
            3 => ConflictAction.KeepBoth,
            _ => throw new OperationCanceledException(),
        }, all);
    });

    private void ReportProblems(IReadOnlyList<string> problems)
    {
        if (problems.Count == 0) return;
        string text = string.Join("\n", problems.Take(8));
        if (problems.Count > 8) text += "\n" + L.F("…и ещё {0}", problems.Count - 8);
        MacDialog.Alert(this, L.T("Не всё получилось"), text);
    }

    /// <summary>Что выделить, когда папка перечитается (несколько объектов сразу).</summary>
    private HashSet<string>? _selectPaths;
    private bool _closed;

    /// <summary>Забрать <see cref="_selectPaths"/>, если эти объекты уже в списке.</summary>
    private bool TakeSelection(IReadOnlyCollection<FileEntry> list)
    {
        if (_selectPaths is not { } want || !list.Any(e => want.Contains(e.Path))) return false;
        _selectPaths = null;
        foreach (var e in list) e.IsSelected = want.Contains(e.Path);
        return true;
    }

    private void ReloadAndSelect(IEnumerable<string> paths)
    {
        if (_closed) return;
        if (IsSearching)
        {
            RunSearch();
            return;
        }
        _selectPaths = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Effective == FinderView.Columns) RefreshColumn(ActiveColumn);
        else LoadFolder(keepSelection: true);
    }

    // =====================================================================
    //  Открытие файлов прямо из архива
    // =====================================================================

    private static readonly HashSet<string> ProgramExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".com", ".scr", ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".hta", ".jar", ".reg", ".lnk", ".url", ".cpl", ".msix", ".appx",
    };

    /// <summary>Открыть файл из архива: копия во временной папке, «только чтение» — чтобы правки не потерялись молча.</summary>
    private async Task OpenArchived(FileEntry entry, bool newWindow)
    {
        if (!ArchivePath.TrySplit(entry.Path, out var archive, out var inner)) return;
        if (ProgramExt.Contains(entry.Extension))
        {
            var (choice, _) = MacDialog.Choose(this, L.F("Запустить «{0}» из архива?", entry.Name),
                L.T("Программе часто нужны соседние файлы, и без них она не запустится. Надёжнее сначала распаковать архив."),
                new[] { L.T("Отмена"), L.T("Всё равно запустить"), L.T("Распаковать…") });
            if (choice == 2) ExtractWithDialog(archive, Array.Empty<string>());
            if (choice != 1) return;
        }
        string from = CurrentFolder;
        string dir = ArchiveTemp.NewFolder();
        if (await Extract(archive, new[] { inner }, _ => dir, ask: false, readOnly: true, show: false) is not { } result) return;
        ReportProblems(result.Problems);
        if (result.Created.Count == 0) return;
        string file = result.Created[0];
        if (!ArchivePath.IsArchiveName(file))
        {
            Launch(file, entry.Name);
            return;
        }
        NestedOrigin[file] = Shown(entry.Path);
        if (newWindow) Finder.Open(file);
        else if (!_closed && Places.Same(from, CurrentFolder)) Navigate(file);
    }

    // =====================================================================
    //  Распаковка
    // =====================================================================

    /// <summary>Распаковать (пустой список — всё). Спрашивает пароль, предупреждает о «бомбах», сообщает, что не вышло.</summary>
    private async Task<ExtractResult?> Extract(string archive, IReadOnlyCollection<string> inner, Func<ArchiveIndex, string> target,
        bool ask = true, bool readOnly = false, bool show = true)
    {
        var plan = await RunJob(L.T("Чтение архива"), archive, (_, ct) =>
        {
            var i = ArchiveCache.Get(archive, ct);
            var selected = ArchiveExtractor.Select(i, inner);
            return Tuple.Create(i, selected, ArchiveExtractor.Suspicion(i, selected));
        });
        if (plan == null) return null;
        var (index, nodes, danger) = plan;
        if (danger != null && !MacDialog.Confirm(this, L.T("Этот архив выглядит подозрительно"), danger, L.T("Всё равно распаковать"), destructive: true)) return null;
        if (!await Unlock(archive, nodes)) return null;

        string dir = target(index);
        var result = await RunJob(L.F("Распаковка «{0}»", Path.GetFileName(archive)), archive,
            (progress, ct) => ArchiveExtractor.Extract(index, nodes, dir, ask ? AskConflicts() : null, progress, ct, readOnly));
        FolderSizes.Forget(dir);
        if (result is { Files: 0, Problems.Count: > 0 }) ArchivePasswords.Forget(archive); // вдруг дело в пароле — в следующий раз спросим снова
        if (!show) return result;
        // После отмены часть файлов уже на месте — их тоже надо увидеть.
        var created = result?.Created ?? new List<string>();
        if (Places.Same(dir, CurrentFolder)) ReloadAndSelect(created);
        else if (!_closed && Places.Same(Path.GetDirectoryName(dir) ?? "", CurrentFolder)) ReloadAndSelect(new[] { dir });
        if (result != null) ReportProblems(result.Problems);
        return result;
    }

    /// <summary>«Распаковать» одним нажатием — рядом с архивом, без лишней вложенности.</summary>
    private void ExtractSmart(string archive) =>
        _ = Extract(archive, Array.Empty<string>(), i => ArchiveExtractor.SmartTarget(i, DiskFolderOf(archive)));

    private async void ExtractToOwnFolders(List<string> archives)
    {
        foreach (var a in archives)
            if (await Extract(a, Array.Empty<string>(), _ => OwnFolder(a)) == null) return;
    }

    /// <summary>Папка с именем архива рядом с ним.</summary>
    private static string OwnFolder(string archive)
    {
        string dir = DiskFolderOf(archive), path = Path.Combine(dir, ArchivePath.Stem(archive));
        return File.Exists(path) ? Path.Combine(dir, FileOperations.UniqueName(dir, ArchivePath.Stem(archive))) : path;
    }

    private async void ExtractWithDialog(string archive, IReadOnlyCollection<string> inner)
    {
        if (await ReadArchive(archive) is not { } index) return;
        List<ArchiveNode> nodes;
        try { nodes = ArchiveExtractor.Select(index, inner); }
        catch (ArchiveException ex) { Alert(ex.Message); return; }

        string home = DiskFolderOf(archive), from = CurrentFolder;
        string name = nodes.Count == 1 && inner.Count == 1 ? nodes[0].Name : Path.GetFileName(archive);
        var dlg = new ExtractDialog(this, index, nodes, name, inner.Count == 0 ? ArchiveExtractor.SmartTarget(index, home) : home);
        if (dlg.ShowDialog() != true) return;
        if (await Extract(archive, inner, _ => dlg.Destination) is not { } result || !dlg.OpenAfter) return;
        string? first = result.Created.FirstOrDefault();
        if (_closed || !Places.Same(from, CurrentFolder)) Finder.Open(dlg.Destination); // уже ушли в другую папку — не мешаем
        else if (!Places.Same(dlg.Destination, CurrentFolder)) Navigate(dlg.Destination, select: first);
    }

    /// <summary>Распаковать выделенное в открытом архиве; ничего не выделено — весь архив.</summary>
    private void ExtractSelected()
    {
        if (!ArchivePath.TrySplit(CurrentFolder, out var archive, out _)) return;
        ExtractWithDialog(archive, Selected.Where(e => e.IsArchived).Select(e => e.Archived!.Path).ToList());
    }

    private async void TestArchive(string archive)
    {
        if (await ReadArchive(archive) is not { } index || !await Unlock(archive, index.Root.Children)) return;
        var result = await RunJob(L.F("Проверка «{0}»", Path.GetFileName(archive)), archive, (p, ct) => ArchiveExtractor.Test(index, p, ct));
        if (result == null) return;
        if (result.Problems.Count == 0)
            MacDialog.Alert(this, L.T("Архив в порядке"), L.F("Проверено файлов: {0}. Повреждений нет.", result.Files));
        else
            MacDialog.Alert(this, L.T("В архиве есть проблемы"), string.Join("\n", result.Problems.Take(8)) +
                (result.Problems.Count > 8 ? "\n" + L.F("…и ещё {0}", result.Problems.Count - 8) : ""));
    }

    // =====================================================================
    //  Сжатие
    // =====================================================================

    private static string ArchiveNameFor(IReadOnlyList<string> paths) =>
        paths.Count != 1 ? L.T("Архив")
        : Directory.Exists(paths[0]) ? Path.GetFileName(paths[0].TrimEnd('\\'))
        : Path.GetFileNameWithoutExtension(paths[0]) is { Length: > 0 } stem ? stem : Path.GetFileName(paths[0]);

    /// <summary>Сжать рядом с файлами, без вопросов.</summary>
    private void CompressHere(List<string> paths)
    {
        string dir = Path.GetDirectoryName(paths[0].TrimEnd('\\'))!;
        Compress(paths, Path.Combine(dir, FileOperations.UniqueName(dir, ArchiveNameFor(paths), ".zip")), CompressionLevel.Optimal);
    }

    private void CompressWithDialog(List<string> paths)
    {
        string dir = Path.GetDirectoryName(paths[0].TrimEnd('\\'))!, name = ArchiveNameFor(paths);
        string free = FileOperations.UniqueName(dir, name, ".zip");
        var dlg = new CompressDialog(this, paths.Count, free[..^4], dir);
        if (dlg.ShowDialog() == true) Compress(paths, dlg.Archive, dlg.Level);
    }

    private async void Compress(List<string> paths, string zip, CompressionLevel level)
    {
        var result = await RunJob(L.F("Создание «{0}»", Path.GetFileName(zip)), zip, (p, ct) => ArchiveEditor.Create(zip, paths, level, p, ct));
        if (result == null) return;
        if (Places.Same(Path.GetDirectoryName(zip)!, CurrentFolder)) ReloadAndSelect(new[] { zip });
        ReportProblems(result.Problems);
    }

    private async void AddToChosenArchive(List<string> paths)
    {
        var dlg = new OpenFileDialog { Title = L.T("В какой архив добавить"), Filter = L.T("Архивы ZIP") + "|*.zip", InitialDirectory = Path.GetDirectoryName(paths[0].TrimEnd('\\')) };
        if (dlg.ShowDialog(this) == true) await AddToArchive(dlg.FileName, "", paths, move: false);
    }

    // =====================================================================
    //  Изменение архива
    // =====================================================================

    /// <summary>Проверить, что архив можно менять. Если нет — сказать почему.</summary>
    private async Task<ArchiveIndex?> ForEdit(string archive)
    {
        if (await ReadArchive(archive) is not { } index) return null;
        if (index.CanEdit && !ArchiveTemp.Contains(archive)) return index;
        MacDialog.Alert(this, L.T("Этот архив можно только читать"),
            ArchiveTemp.Contains(archive) ? L.T("Он открыт из другого архива. Распакуйте его, чтобы изменить.")
            : index.Format != "ZIP" ? L.T("Менять можно только архивы ZIP. Файлы из этого архива можно распаковать.")
            : L.T("У файла стоит отметка «Только чтение»."));
        return null;
    }

    private async Task<EditResult?> AddToArchive(string archive, string folder, IReadOnlyCollection<string> files, bool move)
    {
        if (await ForEdit(archive) is not { } index) return null;
        if (index.HasEncrypted && !MacDialog.Confirm(this, L.T("Добавить без пароля?"),
                L.T("Файлы в этом архиве зашифрованы, но новые будут добавлены без защиты: их сможет открыть любой."), L.T("Добавить")))
            return null;
        var result = await RunJob(L.F("Добавление в «{0}»", Path.GetFileName(archive)), archive,
            (p, ct) => ArchiveEditor.Add(archive, folder, files, CompressionLevel.Optimal, AskConflicts(), p, ct));
        if (result == null) return null;
        if (move && result.Added.Count > 0)
        {
            // Оригиналы — в Корзину: так перенос в архив всегда можно отменить.
            await FileOperations.RunSta(() => ShellActions.MoveToRecycleBin(result.Added));
            Finder.RefreshTrash();
        }
        ArchiveChanged(archive, result.Created);
        ReportProblems(result.Problems);
        return result;
    }

    /// <summary>Архив изменился: показать новое. Другие окна с этим архивом обновятся сами — они следят за файлом.</summary>
    private void ArchiveChanged(string archive, IEnumerable<string> created)
    {
        if (ArchivePath.TrySplit(CurrentFolder, out var file, out _) && Places.Same(file, archive))
            ReloadAndSelect(created.Select(c => ArchivePath.Combine(archive, c)));
        else if (!_closed) Refresh();
    }

    private async Task EditArchive(string title, string archive, Func<ArchiveProgress, CancellationToken, EditResult> edit)
    {
        if (await ForEdit(archive) == null) return;
        if (await RunJob(title, archive, edit) is not { } result) return;
        ArchiveChanged(archive, result.Created);
        ReportProblems(result.Problems);
    }

    private async void RenameArchived(FileEntry entry, string name)
    {
        if (!ArchivePath.TrySplit(entry.Path, out var archive, out var inner)) return;
        await EditArchive(L.F("Переименование в «{0}»", Path.GetFileName(archive)), archive, (p, ct) => ArchiveEditor.Rename(archive, inner, name, p, ct));
    }

    private async void DeleteArchived(List<FileEntry> sel)
    {
        if (!ArchivePath.TrySplit(sel[0].Path, out var archive, out _)) return;
        if (await ForEdit(archive) == null) return;
        string what = sel.Count == 1 ? $"«{sel[0].Name}»" : FileOperations.Plural(sel.Count, L.T("объект"), L.T("объекта"), L.T("объектов"));
        if (!MacDialog.Confirm(this, L.F("Удалить {0} из архива?", what), L.T("Это действие нельзя отменить: в Корзину файлы из архива не попадают."), L.T("Удалить"), destructive: true))
            return;
        _selectIndexAfterLoad = Pane.IndexOf(sel[0]);
        await RemoveArchived(archive, sel.Select(s => s.Archived!.Path).ToList());
    }

    private Task RemoveArchived(string archive, List<string> inner) =>
        EditArchive(L.F("Удаление из «{0}»", Path.GetFileName(archive)), archive, (p, ct) => ArchiveEditor.Delete(archive, inner, p, ct));

    private async void NewArchivedFolder(string archive, string inner)
    {
        if (await ForEdit(archive) == null) return;
        var result = await RunJob(L.F("Новая папка в «{0}»", Path.GetFileName(archive)), archive, (p, ct) => ArchiveEditor.NewFolder(archive, inner, L.T("Новая папка"), p, ct));
        if (result == null) return;
        _pendingRename = ArchivePath.Combine(archive, result.Created[0]);
        ArchiveChanged(archive, result.Created);
    }

    private async void DuplicateArchived(List<FileEntry> sel)
    {
        if (!ArchivePath.TrySplit(CurrentFolder, out var archive, out var inner)) return;
        var paths = sel.Select(s => s.Archived!.Path).ToList();
        await EditArchive(L.F("Копирование в «{0}»", Path.GetFileName(archive)), archive, (p, ct) => ArchiveEditor.Transfer(archive, paths, inner, move: false, p, ct));
    }

    /// <summary>
    /// Положить объекты из архива в папку, в другой архив или в другое место того же архива.
    /// При переносе оригинал удаляется, только когда копия целиком на месте.
    /// </summary>
    private async Task PlaceArchived(string archive, List<string> inner, string targetDir, bool move)
    {
        if (ArchivePath.TrySplit(targetDir, out var targetArchive, out var targetInner))
        {
            if (Places.Same(targetArchive, archive))
            {
                await EditArchive(move ? L.F("Перенос в «{0}»", Path.GetFileName(archive)) : L.F("Копирование в «{0}»", Path.GetFileName(archive)), archive,
                    (p, ct) => ArchiveEditor.Transfer(archive, inner, targetInner, move, p, ct));
                return;
            }
            if (await ForEdit(targetArchive) == null) return;
            string temp = ArchiveTemp.NewFolder();
            try
            {
                if (await Extract(archive, inner, _ => temp, ask: false, show: false) is not { } copy) return;
                ReportProblems(copy.Problems);
                if (copy.Created.Count == 0 || await AddToArchive(targetArchive, targetInner, copy.Created, move: false) is not { } added) return;
                if (move) await FinishMove(archive, inner, copy.Complete && added.Problems.Count == 0 && added.Added.Count == copy.Created.Count);
            }
            finally
            {
                _ = Task.Run(() => ArchiveTemp.Delete(temp));
            }
            return;
        }
        if (await Extract(archive, inner, _ => targetDir) is { } result && move) await FinishMove(archive, inner, result.Complete);
    }

    private async Task FinishMove(string archive, List<string> inner, bool complete)
    {
        if (complete) await RemoveArchived(archive, inner);
        else MacDialog.Alert(this, L.T("Оригиналы остались в архиве"), L.T("Перенеслось не всё, поэтому из исходного архива ничего не удалено."));
    }

    // =====================================================================
    //  Буфер обмена
    // =====================================================================

    /// <summary>То, что скопировали из архива. Действует, пока в буфере обмена лежит именно <see cref="Data"/>.</summary>
    private sealed record ArchiveClip(DataObject Data, string Archive, List<string> Inner, bool Cut);

    private static ArchiveClip? _archiveClip;

    private static ArchiveClip? CurrentArchiveClip()
    {
        try { return _archiveClip is { } c && Clipboard.IsCurrent(c.Data) ? c : null; }
        catch { return null; }
    }

    /// <summary>Скопировать из архива. Файлы распакуются, только когда их куда-нибудь вставят.</summary>
    private async void CopyArchived(List<FileEntry> sel, bool cut)
    {
        if (!ArchivePath.TrySplit(sel[0].Path, out var archive, out _)) return;
        if (cut && !CanEditArchive(archive)) cut = false;
        var nodes = sel.Select(s => s.Archived!).ToList();
        if (!await Unlock(archive, nodes)) return;
        var bundle = new ArchiveBundle(archive, nodes, (inner, dir) => Extract(archive, inner, _ => dir, ask: false, show: false));
        var data = new DataObject(new ArchiveDataObject(bundle, extractOnRead: true));
        try { Clipboard.SetDataObject(data, false); }
        catch { return; }
        _archiveClip = new ArchiveClip(data, archive, nodes.Select(n => n.Path).ToList(), cut);
        MarkCutNow(sel, cut);
    }

    private async Task PasteArchived(ArchiveClip clip, string dir)
    {
        if (clip.Cut)
        {
            CutPaths.Clear();
            try { Clipboard.Clear(); } catch { /* ignore */ }
            _archiveClip = null;
        }
        await PlaceArchived(clip.Archive, clip.Inner, dir, clip.Cut);
    }

    // =====================================================================
    //  Перетаскивание
    // =====================================================================

    /// <summary>Что сейчас тащат из архива (между нашими окнами передаётся напрямую, без распаковки во временную папку).</summary>
    private sealed record ArchiveDrag(string Archive, List<string> Inner, bool CanMove);

    private static ArchiveDrag? _archiveDrag;

    private void DragArchived(FileEntry entry, List<FileEntry> entries)
    {
        if (!ArchivePath.TrySplit(entry.Path, out var archive, out _)) return;
        var nodes = entries.Select(e => e.Archived!).ToList();
        if (NeedsPassword(archive, nodes))
        {
            // Спрашивать посреди перетаскивания нельзя — спросим сейчас, а потянуть можно ещё раз.
            _ = Unlock(archive, nodes);
            return;
        }
        var bundle = new ArchiveBundle(archive, nodes, (inner, dir) => Extract(archive, inner, _ => dir, ask: false, show: false));
        var data = new DataObject(new ArchiveDataObject(bundle, extractOnRead: false));

        // Файлы нужны, только если их бросят в другую программу, — распаковываем в момент отпускания кнопки.
        var last = DragDropEffects.None;
        GiveFeedbackEventHandler feedback = (_, e) => last = e.Effects;
        QueryContinueDragEventHandler query = (_, e) =>
        {
            if (e.EscapePressed || (e.KeyStates & DragDropKeyStates.LeftMouseButton) != 0) return;
            if (last == DragDropEffects.None || CursorOverFinder()) return;
            ReleaseCapture(); // иначе «Отмена» в окошке хода не нажмётся
            if (bundle.Ensure()) return;
            e.Action = DragAction.Cancel;
            e.Handled = true;
        };
        ContentHost.GiveFeedback += feedback;
        ContentHost.QueryContinueDrag += query;
        _archiveDrag = new ArchiveDrag(archive, nodes.Select(n => n.Path).ToList(), CanEditArchive(archive));
        try
        {
            RunDrag(entry, entries, data);
        }
        finally
        {
            _archiveDrag = null;
            ContentHost.GiveFeedback -= feedback;
            ContentHost.QueryContinueDrag -= query;
        }
    }

    private static bool CursorOverFinder() =>
        NativeMethods.GetCursorPos(out var p) && Finder.Handles.Contains(GetAncestor(WindowFromPoint(p), 2 /* GA_ROOT */));

    /// <summary>На этот файл можно бросить другие: ZIP примет их внутрь.</summary>
    private static bool AcceptsFiles(FileEntry e) => e.IsFolder || e.IsArchiveFile && CanEditArchive(e.Path);

    /// <summary>Что будет, если бросить сюда объекты из архива.</summary>
    private static DragDropEffects EffectFor(ArchiveDrag drag, DragDropKeyStates keys, string targetDir)
    {
        if (Places.IsVirtual(targetDir)) return DragDropEffects.None;
        bool ctrl = (keys & DragDropKeyStates.ControlKey) != 0, shift = (keys & DragDropKeyStates.ShiftKey) != 0;
        if (ArchivePath.TrySplit(targetDir, out var file, out var inner))
        {
            if (!CanEditArchive(file)) return DragDropEffects.None;
            if (Places.Same(file, drag.Archive))
            {
                if (drag.Inner.Any(i => Places.Same(i, inner) || inner.StartsWith(i + "\\", StringComparison.OrdinalIgnoreCase))) return DragDropEffects.None;
                if (ctrl) return DragDropEffects.Copy;
                return drag.Inner.All(i => Places.Same(ArchivePath.Parent(i), inner)) ? DragDropEffects.None : DragDropEffects.Move;
            }
        }
        return shift && drag.CanMove ? DragDropEffects.Move : DragDropEffects.Copy;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativeMethods.POINT p);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    // =====================================================================
    //  Меню и свойства
    // =====================================================================

    /// <summary>Меню объекта внутри архива.</summary>
    private void ShowArchivedItemMenu(List<FileEntry> sel)
    {
        var e = sel[0];
        if (!ArchivePath.TrySplit(e.Path, out var archive, out _)) return;
        bool one = sel.Count == 1, edit = CanEditArchive(archive);
        var m = new MacMenu();
        m.Item(L.T("Открыть"), () => OpenSelection(), "Enter");
        if (one && e.IsFolder) m.Item(L.T("Открыть в новом окне"), () => Finder.Open(e.Path), "Ctrl+Enter");
        m.Item(L.T("Быстрый просмотр"), ToggleQuickLook, L.T("Пробел"));
        m.Separator();
        m.Item(one ? L.T("Распаковать…") : L.T("Распаковать выбранное…"), ExtractSelected);
        m.Separator();
        if (one && edit) m.Item(L.T("Переименовать"), () => BeginRename(e), "F2");
        m.Item(L.T("Копировать"), () => CopyToClipboard(cut: false), "Ctrl+C");
        if (edit)
        {
            m.Item(L.T("Вырезать"), () => CopyToClipboard(cut: true), "Ctrl+X");
            if (!IsSearching) m.Item(L.T("Вставить"), Paste, "Ctrl+V", enabled: CanWriteHere && ClipboardHasFiles());
            if (!IsSearching) m.Item(L.T("Дублировать"), Duplicate, "Ctrl+D");
        }
        m.Separator();
        if (IsSearching && one) m.Item(L.T("Показать папку с файлом"), () => Navigate(Path.GetDirectoryName(e.Path)!, select: e.Path));
        if (one) m.Item(L.T("Свойства"), () => ShowPropertiesOf(e.Path), "Alt+Enter");
        if (edit)
        {
            m.Separator();
            m.Item(L.T("Удалить из архива…"), TrashSelection, "Delete");
        }
        m.ShowAtCursor(ContentHost);
    }

    /// <summary>Раздел «Архив» в меню обычных файлов.</summary>
    private void AddArchiveSection(MacMenu m, List<FileEntry> sel)
    {
        var files = sel.Where(s => !s.IsDrive && !Places.IsVirtual(s.Path)).ToList();
        if (files.Count == 0) return;
        m.Separator().Header(L.T("Архив"));
        if (files.All(f => f.IsArchiveFile))
        {
            var archives = files.Select(f => f.Path).ToList();
            if (archives.Count == 1)
            {
                string a = archives[0];
                m.Item(L.T("Распаковать сюда"), () => _ = Extract(a, Array.Empty<string>(), _ => Path.GetDirectoryName(a)!));
                m.Item(L.F("Распаковать в «{0}»", ArchivePath.Stem(a)), () => ExtractToOwnFolders(archives));
                m.Item(L.T("Распаковать в…"), () => ExtractWithDialog(a, Array.Empty<string>()));
                m.Item(L.T("Проверить архив"), () => TestArchive(a));
            }
            else m.Item(L.T("Распаковать каждый в свою папку"), () => ExtractToOwnFolders(archives));
            return;
        }
        var paths = files.Select(f => f.Path).ToList();
        m.Item(L.T("Сжать в ZIP"), () => CompressHere(paths));
        m.Item(L.T("Создать архив…"), () => CompressWithDialog(paths));
        m.Item(L.T("Добавить в архив…"), () => AddToChosenArchive(paths));
    }

    /// <summary>Свойства: у архивов и их содержимого — свои, у остального — окно Windows.</summary>
    private async void ShowPropertiesOf(string path)
    {
        if (!ArchivePath.TrySplit(path, out var archive, out var inner))
        {
            FileOperations.ShowProperties(path);
            return;
        }
        if (await ReadArchive(archive) is not { } index)
        {
            if (inner.Length == 0) FileOperations.ShowProperties(archive); // повреждённый архив — хотя бы как файл
            return;
        }
        var node = inner.Length == 0 ? null : index.Find(inner);
        if (inner.Length > 0 && node == null) return;
        new ArchivePropertiesWindow(this, index, node, Shown(archive)).ShowDialog();
    }
}
