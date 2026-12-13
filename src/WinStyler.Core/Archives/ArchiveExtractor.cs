using System.IO;
using System.Text;
using WinStyler.Core.Localization;
using WinStyler.Core.Platform;

namespace WinStyler.Core.Archives;

public enum ConflictAction { Replace, Skip, KeepBoth }

/// <summary>Файл с таким именем уже есть. Даты и размеры — чтобы человек мог решить, какой новее.</summary>
public sealed record FileConflict(string Name, long OldSize, DateTime OldModified, long NewSize, DateTime NewModified);

/// <summary>Вопрос «заменить?» с ответом «и для остальных». Спрашивает из рабочего потока; отмена — OperationCanceledException.</summary>
public sealed class ConflictResolver(Func<FileConflict, (ConflictAction Action, bool All)> ask)
{
    private ConflictAction? _all;

    public ConflictAction Resolve(FileConflict c)
    {
        if (_all is { } a) return a;
        var (action, all) = ask(c);
        if (all) _all = action;
        return action;
    }
}

public sealed class ExtractResult
{
    public int Files { get; internal set; }

    /// <summary>Сколько файлов пропустили по просьбе пользователя («такой файл уже есть»).</summary>
    public int Skipped { get; internal set; }

    /// <summary>Распаковано всё до последнего файла — только тогда при переносе можно убрать оригиналы.</summary>
    public bool Complete => Skipped == 0 && Problems.Count == 0;

    /// <summary>Что появилось в папке назначения (верхний уровень) — чтобы это выделить.</summary>
    public List<string> Created { get; } = new();

    /// <summary>Что не получилось и почему, строками для пользователя.</summary>
    public List<string> Problems { get; } = new();
}

/// <summary>Распаковка и проверка архива.</summary>
public static class ArchiveExtractor
{
    /// <summary>С какого размера (после распаковки) проверять степень сжатия и какая степень подозрительна.</summary>
    public static long SuspiciousSize { get; set; } = 1_000_000_000;
    public static double SuspiciousRatio { get; set; } = 200;

    /// <summary>Сколько файлов — уже повод переспросить.</summary>
    public static int SuspiciousCount { get; set; } = 300_000;

    /// <summary>Сколько места на диске всегда оставляем свободным.</summary>
    public static long FreeSpaceReserve { get; set; } = 200_000_000;

    /// <summary>Похоже ли это на «zip-бомбу». null — всё обычно, иначе текст предупреждения.</summary>
    public static string? Suspicion(ArchiveIndex index, IReadOnlyCollection<ArchiveNode> nodes)
    {
        if (index.Overlapping) return L.T("Этот архив устроен как «zip-бомба»: одни и те же данные распаковываются много раз.");
        long size = 0, packed = 0;
        int count = 0;
        foreach (var n in nodes)
        {
            size = ArchiveIndex.Sum(size, n.Size);
            packed = ArchiveIndex.Sum(packed, n.PackedSize);
            count += n.FileCount;
        }
        // У 7z, RAR и TAR сжатый размер отдельных файлов неизвестен — берём размер самого архива.
        if (packed == 0) packed = index.Stamp.Length;
        if (size > SuspiciousSize && size / (double)Math.Max(1, packed) > SuspiciousRatio)
            return L.F("Из {0} получится {1} — так бывает у вредоносных архивов.", FileOperations.FormatSize(packed), FileOperations.FormatSize(size));
        return count > SuspiciousCount ? L.F("В архиве очень много файлов: {0:N0}.", count) : null;
    }

    /// <summary>Узлы по путям; пустой список — весь архив.</summary>
    public static List<ArchiveNode> Select(ArchiveIndex index, IReadOnlyCollection<string> inner)
    {
        if (inner.Count == 0) return index.Root.Children.ToList();
        return inner.Select(p => index.Find(p) ?? throw new ArchiveException(L.F("«{0}» больше нет в архиве.", ArchivePath.NameOf(p)))).ToList();
    }

    /// <summary>
    /// Распаковать узлы в папку. Структура папок сохраняется, верхний уровень — сами выбранные объекты.
    /// Каждый файл пишется под временным именем и встаёт на место только целиком и после проверки контрольной суммы.
    /// <paramref name="conflicts"/> = null — ничего не заменять, совпавшие имена получают номер.
    /// </summary>
    public static ExtractResult Extract(ArchiveIndex index, IReadOnlyCollection<ArchiveNode> nodes, string targetDir, ConflictResolver? conflicts,
        ArchiveProgress progress, CancellationToken ct, bool readOnly = false)
    {
        var result = new ExtractResult();
        var files = new Dictionary<int, (ArchiveNode Node, string Relative)>();
        var folders = new List<(ArchiveNode Node, string Relative)>();
        long total = 0;
        foreach (var top in nodes)
        {
            int cut = top.Path.Length - top.Name.Length;
            foreach (var n in top.SelfAndDescendants())
            {
                string relative = n.Path[cut..];
                if (n.IsFolder) folders.Add((n, relative));
                else if (n.Entry!.IsLink) result.Problems.Add(L.F("{0}: ссылка пропущена.", relative));
                else
                {
                    files[n.Entry.Index] = (n, relative);
                    total = ArchiveIndex.Sum(total, n.Size);
                }
            }
        }
        if (index.UnsafeCount > 0 && nodes.Count == index.Root.Children.Count && nodes.All(index.Root.Children.Contains))
            result.Problems.Add(L.F("Пропущено объектов с опасными путями: {0}.", index.UnsafeCount));

        targetDir = Path.GetFullPath(targetDir);
        CheckFreeSpace(targetDir, total);
        progress.Reset(total);
        Directory.CreateDirectory(targetDir);
        string? mark = ReadWebMark(index.File);

        // Папка получает другое имя, если под её именем в месте назначения уже лежит файл.
        var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string Place(string relative)
        {
            int i = relative.IndexOf('\\');
            string top = i < 0 ? relative : relative[..i];
            string now = moved.GetValueOrDefault(top, top);
            return ArchivePath.SafeDestination(targetDir, i < 0 ? now : now + relative[i..]);
        }
        foreach (var (_, relative) in folders)
        {
            ct.ThrowIfCancellationRequested();
            if (!relative.Contains('\\') && File.Exists(Path.Combine(targetDir, relative)))
                moved[relative] = FileOperations.UniqueName(targetDir, relative);
            try { Directory.CreateDirectory(Place(relative)); }
            catch (Exception ex) when (Survivable(ex)) { result.Problems.Add($"{relative}: {ArchiveErrors.Describe(ex)}"); }
        }

        var buffer = new byte[1 << 17];
        Read(index, files.Keys, ct, (i, open) =>
        {
            var (node, relative) = files[i];
            progress.Current = relative;
            long before = progress.Done;
            try
            {
                string dest = Place(relative);
                if (File.Exists(dest) || Directory.Exists(dest))
                {
                    var action = ConflictAction.KeepBoth; // в том числе когда под этим именем лежит папка
                    if (conflicts != null && File.Exists(dest))
                    {
                        var old = new FileInfo(dest);
                        action = conflicts.Resolve(new FileConflict(relative, old.Length, old.LastWriteTime, node.Size, node.Modified));
                    }
                    if (action == ConflictAction.Skip)
                    {
                        progress.Add(node.Size);
                        result.Skipped++;
                        return;
                    }
                    if (action == ConflictAction.KeepBoth) dest = FreeName(dest);
                }
                WriteFile(open, dest, node, mark, readOnly, buffer, progress, ct);
                result.Files++;
                if (!relative.Contains('\\')) result.Created.Add(dest);
            }
            catch (Exception ex) when (Survivable(ex))
            {
                if (result.Problems.Count < 5) ArchiveErrors.Log($"{index.File} → {node.Entry!.RawName}", ex); // дальше обычно то же самое
                result.Problems.Add($"{relative}: {ArchiveErrors.Describe(ex)}");
                progress.Add(before + node.Size - progress.Done);
            }
        });

        // Даты папок — в самом конце: запись файлов внутрь их меняет.
        foreach (var (n, relative) in folders.AsEnumerable().Reverse())
        {
            string dir = Place(relative);
            if (n.Entry != null && n.Modified != default)
                try { Directory.SetLastWriteTime(dir, n.Modified); } catch { /* не критично */ }
            if (!relative.Contains('\\')) result.Created.Insert(0, dir);
        }
        return result;
    }

    /// <summary>Прочитать все файлы архива и сверить контрольные суммы, ничего не записывая.</summary>
    public static ExtractResult Test(ArchiveIndex index, ArchiveProgress progress, CancellationToken ct)
    {
        var result = new ExtractResult();
        var files = index.Root.SelfAndDescendants().Where(n => !n.IsFolder && !n.Entry!.IsLink).ToDictionary(n => n.Entry!.Index);
        progress.Reset(index.TotalSize);
        var buffer = new byte[1 << 17];
        Read(index, files.Keys, ct, (i, open) =>
        {
            var node = files[i];
            progress.Current = node.Path;
            long before = progress.Done;
            try
            {
                using var s = open();
                int n;
                while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    progress.Add(n);
                }
                result.Files++;
            }
            catch (Exception ex) when (Survivable(ex))
            {
                result.Problems.Add($"{node.Path}: {ArchiveErrors.Describe(ex)}");
                progress.Add(before + node.Size - progress.Done);
            }
        });
        return result;
    }

    /// <summary>Ошибка касается одного файла — продолжаем с остальными. Отмена, нужен пароль, кончился диск — прекращаем всё.</summary>
    private static bool Survivable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException
        && ex is not ArchivePasswordException && !ArchiveErrors.IsDiskFull(ex);

    private static void Read(ArchiveIndex index, IReadOnlyCollection<int> wanted, CancellationToken ct, Action<int, Func<Stream>> sink)
    {
        // Номера записей верны только для того файла, по которому построено оглавление.
        if (ArchiveIndex.StampOf(index.File) != index.Stamp)
            throw new ArchiveException(L.T("Архив изменила другая программа. Обновите папку и попробуйте снова."));
        if (index.Format == "ZIP") ZipArchiveReader.Read(index.File, wanted, ArchivePasswords.Get(index.File), ct, sink);
        else LibArchive.Read(index.File, wanted, ct, sink);
    }

    private static void WriteFile(Func<Stream> open, string dest, ArchiveNode node, string? mark, bool readOnly, byte[] buffer,
        ArchiveProgress progress, CancellationToken ct)
    {
        using var input = open(); // сначала открываем: если пароль или метод не подходит, ничего не создаём
        string dir = Path.GetDirectoryName(dest)!;
        Directory.CreateDirectory(dir);
        string temp = Path.Combine(dir, $"~{Guid.NewGuid():N}.wstmp");
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
            {
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, n);
                    progress.Add(n);
                }
            }
            // Архив скачан из интернета — значит, и файлы из него тоже: SmartScreen и Office должны об этом знать.
            if (mark != null)
                try { File.WriteAllText(temp + ":Zone.Identifier", mark, Encoding.ASCII); } catch { /* не NTFS */ }
            if (node.Modified != default)
                try { File.SetLastWriteTime(temp, node.Modified); } catch { /* не критично */ }
            if (File.Exists(dest)) File.SetAttributes(dest, FileAttributes.Normal); // «только чтение» мешает замене
            File.Move(temp, dest, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch { /* ignore */ }
            throw;
        }
        var attributes = node.Entry!.Attributes | (readOnly ? FileAttributes.ReadOnly : 0);
        if (attributes != 0)
            try { File.SetAttributes(dest, attributes); } catch { /* не критично */ }
    }

    private static string FreeName(string path)
    {
        string dir = Path.GetDirectoryName(path)!;
        return Path.Combine(dir, FileOperations.UniqueName(dir, Path.GetFileNameWithoutExtension(path), Path.GetExtension(path)));
    }

    internal static void CheckFreeSpace(string dir, long needed, long? reserve = null)
    {
        long free;
        try { free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!).AvailableFreeSpace; }
        catch { return; } // сетевая папка — узнаем по ходу дела
        if (needed > free - (reserve ?? FreeSpaceReserve))
            throw new ArchiveException(L.F("Не хватает места: нужно {0}, свободно {1}.", FileOperations.FormatSize(needed), FileOperations.FormatSize(free)));
    }

    private static string? ReadWebMark(string file)
    {
        try { return File.Exists(file + ":Zone.Identifier") ? File.ReadAllText(file + ":Zone.Identifier") : null; }
        catch { return null; }
    }

    /// <summary>
    /// Куда распаковать «одним нажатием»: если в архиве один объект и такого рядом ещё нет — прямо в папку
    /// (без лишней вложенности), иначе — в новую папку с именем архива.
    /// </summary>
    public static string SmartTarget(ArchiveIndex index, string dir)
    {
        if (index.Root.Children is [var only])
        {
            string path = Path.Combine(dir, only.Name);
            if (!File.Exists(path) && !Directory.Exists(path)) return dir;
        }
        return Path.Combine(dir, FileOperations.UniqueName(dir, ArchivePath.Stem(index.File)));
    }
}
