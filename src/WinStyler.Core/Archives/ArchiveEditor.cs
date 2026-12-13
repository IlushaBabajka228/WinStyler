using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Archives;

public sealed class EditResult
{
    /// <summary>Пути внутри архива, которые появились, — чтобы их выделить.</summary>
    public List<string> Created { get; } = new();
    public List<string> Problems { get; } = new();

    /// <summary>Исходные файлы, которые попали в архив целиком (при «вырезать» только их можно убрать).</summary>
    public List<string> Added { get; } = new();
}

/// <summary>
/// Создание и правка ZIP. Любая правка — это новый файл рядом с архивом, который подменяет старый одним действием
/// Windows. Отмена, ошибка или выключение компьютера в любой момент оставляют старый архив целым.
/// </summary>
public static class ArchiveEditor
{
    // Две правки одного архива одновременно затёрли бы друг друга — ставим их в очередь.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(StringComparer.OrdinalIgnoreCase);

    // =====================================================================
    //  Операции
    // =====================================================================

    /// <summary>Создать архив из файлов и папок. Если такой файл уже есть — заменяется (спросить должен вызывающий).</summary>
    public static EditResult Create(string zip, IReadOnlyCollection<string> sources, CompressionLevel level, ArchiveProgress progress, CancellationToken ct) =>
        Locked(zip, ct, file =>
        {
            var result = new EditResult();
            var plan = new ZipPlan { Level = level };
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in sources.Select(Path.GetFullPath))
            {
                string name = SourceName(source), top = name;
                for (int i = 2; !taken.Add(top); i++) top = Numbered(name, i); // одинаковые имена из разных папок
                Collect(source, top, file, plan.Add, result.Problems, ct);
                result.Created.Add(top);
            }
            if (plan.Add.Count == 0) throw new ArchiveException(result.Problems.FirstOrDefault() ?? L.T("Нечего сжимать."));
            progress.Reset(plan.Add.Sum(a => a.Size));
            Commit(file, null, plan, result, progress, ct);
            return result;
        });

    /// <summary>Добавить файлы и папки в архив. Папки с тем же именем объединяются, о совпавших файлах спрашиваем.</summary>
    public static EditResult Add(string zip, string folder, IReadOnlyCollection<string> sources, CompressionLevel level, ConflictResolver? conflicts,
        ArchiveProgress progress, CancellationToken ct) =>
        Edit(zip, progress, ct, (index, old, result) =>
        {
            if (index.Find(folder) is not { IsFolder: true }) throw Gone(folder);
            zip = index.File;
            var additions = new List<ZipAddition>();
            foreach (var source in sources.Select(Path.GetFullPath))
            {
                if (Same(source, zip)) throw new ArchiveException(L.T("Нельзя положить архив в самого себя."));
                int before = result.Problems.Count;
                Collect(source, Join(folder, SourceName(source)), zip, additions, result.Problems, ct);
                result.Created.Add(Join(folder, SourceName(source)));
                // Папку, в которой лежит сам архив, целиком перенести нельзя — её исходник не трогаем.
                if (result.Problems.Count == before && !IsInside(zip, source)) result.Added.Add(source);
            }

            var replaced = new HashSet<int>();
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var plan = new ZipPlan { Level = level, Comment = old.Comment };
            foreach (var a in additions)
            {
                string path = a.Name.TrimEnd('/').Replace('/', '\\');
                var existing = index.Find(path);
                if (a.Source == null)
                {
                    if (existing is { IsFolder: false })
                        throw new ArchiveException(L.F("В архиве уже есть файл с именем «{0}», папку с таким именем добавить нельзя.", path));
                    if (existing == null && taken.Add(path)) plan.Add.Add(a);
                    continue;
                }
                var action = ConflictAction.KeepBoth;
                if (conflicts != null && existing is { IsFolder: false } && !taken.Contains(path))
                    action = conflicts.Resolve(new FileConflict(path, existing.Size, existing.Modified, a.Size, a.Modified));
                if (action == ConflictAction.Skip)
                {
                    result.Added.RemoveAll(s => IsInside(a.Source, s)); // остался только на диске — исходник не убирать
                    continue;
                }
                if (action == ConflictAction.Replace) replaced.UnionWith(existing!.Indexes);
                else if (existing != null || taken.Contains(path)) path = index.Unique(path, taken.Contains);
                taken.Add(path);
                plan.Add.Add(a.WithName(path.Replace('\\', '/')));
            }
            if (plan.Add.Count == 0) return null;
            KeepExcept(old, replaced, plan);
            return plan;
        });

    /// <summary>Удалить файлы и папки из архива (папки — со всем содержимым).</summary>
    public static EditResult Delete(string zip, IReadOnlyCollection<string> inner, ArchiveProgress progress, CancellationToken ct) =>
        Edit(zip, progress, ct, (index, old, _) =>
        {
            if (inner.Count == 0) return null; // пустой список для Select — «весь архив», здесь это было бы катастрофой
            var nodes = ArchiveExtractor.Select(index, inner);
            var plan = new ZipPlan { Comment = old.Comment };
            KeepExcept(old, nodes.SelectMany(n => n.SelfAndDescendants()).SelectMany(n => n.Indexes).ToHashSet(), plan);
            KeepParents(index, nodes, plan);
            return plan;
        });

    public static EditResult Rename(string zip, string inner, string newName, ArchiveProgress progress, CancellationToken ct) =>
        Edit(zip, progress, ct, (index, old, result) =>
        {
            if (inner.Length == 0 || index.Find(inner) is not { } node) throw Gone(inner);
            if (ArchivePath.Sanitize(newName) is not { } clean || clean != newName || clean.Contains('\\'))
                throw new ArchiveException(L.T("Такое имя Windows не разрешает."));
            string target = Join(ArchivePath.Parent(node.Path), newName);
            if (index.Find(target) is { } other && other != node) throw new ArchiveException(L.F("«{0}» уже существует.", newName));
            result.Created.Add(target);
            return Relocate(old, new() { [node] = target }, copy: false);
        });

    /// <summary>Переместить или скопировать внутри того же архива — без распаковки и повторного сжатия.</summary>
    public static EditResult Transfer(string zip, IReadOnlyCollection<string> inner, string folder, bool move, ArchiveProgress progress, CancellationToken ct) =>
        Edit(zip, progress, ct, (index, old, result) =>
        {
            if (index.Find(folder) is not { IsFolder: true } target) throw Gone(folder);
            if (inner.Count == 0) return null;
            var map = new Dictionary<ArchiveNode, string>();
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in ArchiveExtractor.Select(index, inner))
            {
                if (n == target || target.Path.StartsWith(n.Path + "\\", StringComparison.OrdinalIgnoreCase))
                    throw new ArchiveException(L.T("Нельзя поместить папку внутрь неё самой."));
                if (move && Same(ArchivePath.Parent(n.Path), target.Path)) continue;
                // Имя занято — кладём рядом с номером: ничего не затираем и не спрашиваем.
                string path = Join(target.Path, n.Name);
                if (index.Find(path) != null || taken.Contains(path)) path = index.Unique(path, taken.Contains);
                taken.Add(path);
                map[n] = path;
                result.Created.Add(path);
            }
            if (map.Count == 0) return null;
            var plan = Relocate(old, map, copy: !move);
            if (move) KeepParents(index, map.Keys, plan);
            return plan;
        });

    /// <summary>Новая папка; её путь — в Created.</summary>
    public static EditResult NewFolder(string zip, string folder, string name, ArchiveProgress progress, CancellationToken ct) =>
        Edit(zip, progress, ct, (index, old, result) =>
        {
            if (index.Find(folder) is not { IsFolder: true }) throw Gone(folder);
            string path = Join(folder, name);
            for (int i = 2; index.Find(path) != null; i++) path = Join(folder, $"{name} {i}");
            result.Created.Add(path);
            var plan = new ZipPlan { Comment = old.Comment };
            KeepExcept(old, new(), plan);
            plan.Add.Add(FolderEntry(path, DateTime.Now));
            return plan;
        });

    // =====================================================================
    //  Запись
    // =====================================================================

    private static T Locked<T>(string zip, CancellationToken ct, Func<string, T> work)
    {
        string file = Path.GetFullPath(zip); // один архив — одна запись в очереди, как бы ни записали путь
        var gate = Locks.GetOrAdd(file, _ => new SemaphoreSlim(1, 1));
        gate.Wait(ct);
        try { return work(file); }
        finally { gate.Release(); }
    }

    private static EditResult Edit(string zip, ArchiveProgress progress, CancellationToken ct, Func<ArchiveIndex, ZipDirectory, EditResult, ZipPlan?> build) =>
        Locked(zip, ct, file =>
        {
            var result = new EditResult();
            var index = ArchiveCache.Get(file, ct);
            if (!index.CanEdit) throw new ArchiveException(L.T("Этот архив можно только читать."));
            using var old = ZipArchiveReader.OpenFile(file);
            var directory = ZipDirectory.Read(old, ct);
            if (directory.Items.Count != index.Entries.Count) throw Changed();
            if (build(index, directory, result) is not { } plan) return result;
            progress.Reset(plan.Keep.Sum(k => k.Item.Packed) + plan.Add.Sum(a => a.Size));
            Commit(file, old, plan, result, progress, ct, index.Stamp);
            return result;
        });

    private static void Commit(string zip, FileStream? old, ZipPlan plan, EditResult result, ArchiveProgress progress, CancellationToken ct,
        (long, DateTime)? expected = null)
    {
        string dir = Path.GetDirectoryName(zip)!, name = Path.GetFileName(zip);
        RemoveLeftovers(dir, name);
        ArchiveExtractor.CheckFreeSpace(dir, plan.Keep.Sum(k => k.Item.Packed), reserve: 0);
        string temp = Path.Combine(dir, $"~{name}.{Guid.NewGuid().ToString("N")[..8]}.wstmp");
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 17))
            {
                File.SetAttributes(temp, FileAttributes.Hidden);
                var failed = ZipWriter.Write(old, output, plan, progress, ct);
                foreach (var (source, error) in failed)
                {
                    result.Problems.Add($"{source}: {error}");
                    result.Added.RemoveAll(s => IsInside(source, s));
                }
                output.Flush(flushToDisk: true);
                // Прежде чем заменить старый архив, убеждаемся, что новый читается и в нём всё на месте.
                if (ZipDirectory.Read(output, ct).Items.Count != plan.Keep.Count + plan.Add.Count - failed.Count) throw ZipDirectory.Damaged();
            }
            ct.ThrowIfCancellationRequested();
            old?.Dispose();
            if (expected is { } stamp && ArchiveIndex.StampOf(zip) != stamp) throw Changed();
            Swap(temp, zip);
        }
        catch
        {
            try { File.Delete(temp); } catch { /* уберётся при следующей правке */ }
            throw;
        }
        finally
        {
            ArchiveCache.Forget(zip);
        }
    }

    private static void Swap(string temp, string zip)
    {
        const int SharingViolation = unchecked((int)0x80070020);
        if (!File.Exists(zip))
        {
            File.SetAttributes(temp, FileAttributes.Normal);
            File.Move(temp, zip);
            return;
        }
        var attributes = File.GetAttributes(zip);
        try
        {
            // ReplaceFile сохраняет дату создания, права доступа и пометку «из интернета».
            File.Replace(temp, zip, null, ignoreMetadataErrors: true);
        }
        catch (IOException ex) when (ex.HResult != SharingViolation && File.Exists(temp) && File.Exists(zip))
        {
            File.Move(temp, zip, overwrite: true); // сетевые и нестандартные диски
        }
        try { File.SetAttributes(zip, attributes); } catch { /* не критично */ }
    }

    /// <summary>Остатки правки, прерванной выключением компьютера. Те, что пишутся прямо сейчас, Windows удалить не даст.</summary>
    private static void RemoveLeftovers(string dir, string name)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "~*.wstmp", new EnumerationOptions { AttributesToSkip = 0 }))
                if (Path.GetFileName(f).StartsWith($"~{name}.", StringComparison.OrdinalIgnoreCase))
                    try { File.Delete(f); } catch { /* занят */ }
        }
        catch { /* ignore */ }
    }

    // =====================================================================
    //  Составление плана
    // =====================================================================

    private static void KeepExcept(ZipDirectory old, HashSet<int> removed, ZipPlan plan)
    {
        for (int i = 0; i < old.Items.Count; i++)
            if (!removed.Contains(i)) plan.Keep.Add((old.Items[i], null));
    }

    /// <summary>Новые имена для выбранных узлов и всего, что внутри них.</summary>
    private static ZipPlan Relocate(ZipDirectory old, Dictionary<ArchiveNode, string> map, bool copy)
    {
        var names = new Dictionary<int, string>();
        foreach (var (node, target) in map)
            foreach (var n in node.SelfAndDescendants())
                foreach (int i in n.Indexes)
                    names[i] = (target + n.Path[node.Path.Length..]).Replace('\\', '/') + (n.IsFolder ? "/" : "");
        var plan = new ZipPlan { Comment = old.Comment };
        for (int i = 0; i < old.Items.Count; i++)
        {
            bool moved = names.TryGetValue(i, out var name);
            if (!moved || copy) plan.Keep.Add((old.Items[i], null));
            if (moved) plan.Keep.Add((old.Items[i], name));
        }
        return plan;
    }

    /// <summary>
    /// Если из папки убрали последнее, а своей записи у неё не было, она исчезла бы из архива —
    /// вместе с местом, где сейчас стоит пользователь. Оставляем её пустой.
    /// </summary>
    private static void KeepParents(ArchiveIndex index, IReadOnlyCollection<ArchiveNode> removed, ZipPlan plan)
    {
        var gone = removed.ToHashSet();
        foreach (var path in removed.Select(n => ArchivePath.Parent(n.Path)).Distinct(StringComparer.OrdinalIgnoreCase))
            if (path.Length > 0 && index.Find(path) is { Entry: null } parent && parent.Children.All(gone.Contains)
                && !removed.Any(n => path.StartsWith(n.Path + "\\", StringComparison.OrdinalIgnoreCase)))
                plan.Add.Add(FolderEntry(parent.Path, DateTime.Now));
    }

    private static ZipAddition FolderEntry(string path, DateTime modified) =>
        new() { Name = path.Replace('\\', '/') + "/", Modified = modified, Attributes = FileAttributes.Directory };

    /// <summary>Файл или папка с содержимым → список того, что положить в архив.</summary>
    private static void Collect(string source, string target, string zip, List<ZipAddition> into, List<string> problems, CancellationToken ct)
    {
        if (File.Exists(source))
        {
            into.Add(FileEntry(new FileInfo(source), target));
            return;
        }
        if (!Directory.Exists(source)) throw new ArchiveException(L.F("«{0}» не найден — возможно, его переместили или удалили.", source));
        var stack = new Stack<(DirectoryInfo Dir, string Name)>();
        stack.Push((new DirectoryInfo(source), target));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, name) = stack.Pop();
            into.Add(FolderEntry(name, dir.LastWriteTime));
            try
            {
                foreach (var info in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
                {
                    string child = name + "\\" + info.Name;
                    if (info is FileInfo f)
                    {
                        // Архив, который сейчас пишем, и его черновик могут лежать внутри сжимаемой папки.
                        if (Same(f.FullName, zip) || f.Name.EndsWith(".wstmp", StringComparison.OrdinalIgnoreCase)) continue;
                        into.Add(FileEntry(f, child));
                    }
                    // Ссылки на папки не обходим: они могут вести по кругу или на другой диск.
                    else if (info.LinkTarget != null) problems.Add(L.F("{0}: ссылка пропущена.", info.FullName));
                    else stack.Push(((DirectoryInfo)info, child));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{dir.FullName}: {ArchiveErrors.Describe(ex)}");
            }
        }
    }

    private static ZipAddition FileEntry(FileInfo f, string name) => new()
    {
        Name = name.Replace('\\', '/'), Source = f.FullName, Size = f.Length, Modified = f.LastWriteTime, Attributes = f.Attributes,
    };

    private static string SourceName(string source)
    {
        string name = Path.GetFileName(source.TrimEnd('\\'));
        return name.Length > 0 ? name : L.F("Диск {0}", source[..1]); // диск целиком
    }

    private static string Numbered(string name, int i)
    {
        string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
        return stem.Length == 0 ? $"{name} ({i})" : $"{stem} ({i}){ext}";
    }

    private static string Join(string folder, string name) => folder.Length == 0 ? name : folder + "\\" + name;
    private static bool Same(string a, string b) => string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    private static bool IsInside(string path, string root) => Same(path, root) || path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    private static ArchiveException Gone(string inner) => new(L.F("«{0}» больше нет в архиве.", ArchivePath.NameOf(inner)));
    private static ArchiveException Changed() => new(L.T("Архив изменила другая программа. Обновите папку и попробуйте снова."));
}
