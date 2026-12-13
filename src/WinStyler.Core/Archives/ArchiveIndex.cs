using System.IO;

namespace WinStyler.Core.Archives;

/// <summary>Запись архива (файл или папка) — то, что известно без распаковки.</summary>
public sealed class ArchiveEntry
{
    /// <summary>Порядковый номер в архиве.</summary>
    public required int Index { get; init; }

    /// <summary>Имя, как записано в архиве (верить ему нельзя — см. <see cref="ArchivePath.Sanitize"/>).</summary>
    public required string RawName { get; init; }
    public bool IsFolder { get; init; }
    public long Size { get; init; }
    public long PackedSize { get; init; }
    public DateTime Modified { get; init; }
    public string Method { get; init; } = "";
    public bool Encrypted { get; init; }

    /// <summary>Символическая ссылка: не распаковываем — она могла бы указывать куда угодно.</summary>
    public bool IsLink { get; init; }
    public FileAttributes Attributes { get; init; }
    public uint Crc { get; init; }
}

/// <summary>Файл или папка в дереве архива. У папки, для которой нет своей записи, <see cref="Entry"/> — null.</summary>
public sealed class ArchiveNode
{
    /// <summary>Безопасный путь внутри архива через «\».</summary>
    public required string Path { get; init; }
    public required bool IsFolder { get; init; }
    public ArchiveEntry? Entry { get; internal set; }
    public string Name => ArchivePath.NameOf(Path);

    /// <summary>У папки — сумма по всему содержимому.</summary>
    public long Size { get; internal set; }
    public long PackedSize { get; internal set; }
    public DateTime Modified { get; internal set; }

    /// <summary>Сколько файлов внутри (у файла — 1).</summary>
    public int FileCount { get; internal set; }
    internal readonly List<ArchiveNode> ChildList = new();

    /// <summary>Номера всех записей этого узла (о папке в архиве бывает и по две записи).</summary>
    internal readonly List<int> Indexes = new();
    public IReadOnlyList<ArchiveNode> Children => ChildList;

    /// <summary>Сам узел и всё, что внутри.</summary>
    public IEnumerable<ArchiveNode> SelfAndDescendants()
    {
        var stack = new Stack<ArchiveNode>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            yield return n;
            for (int i = n.ChildList.Count - 1; i >= 0; i--) stack.Push(n.ChildList[i]);
        }
    }
}

/// <summary>Содержимое архива: снимок оглавления, разложенный по папкам. Неизменяемый, файл архива не держит.</summary>
public sealed class ArchiveIndex
{
    private readonly Dictionary<string, ArchiveNode> _nodes = new(StringComparer.OrdinalIgnoreCase);

    public string File { get; }
    public string Format { get; }
    public ArchiveNode Root { get; } = new() { Path = "", IsFolder = true };
    public IReadOnlyList<ArchiveEntry> Entries { get; }

    /// <summary>Записей с опасными путями («..\», «C:\»): их не показываем и не распаковываем.</summary>
    public int UnsafeCount { get; }
    public int FileCount => Root.FileCount;
    public int FolderCount { get; }
    public long TotalSize => Root.Size;
    public string Comment { get; init; } = "";
    public bool HasEncrypted { get; }

    /// <summary>Данные записей наложены друг на друга — так устроены «zip-бомбы».</summary>
    public bool Overlapping { get; init; }

    /// <summary>Размер и время файла архива в момент чтения — по ним видно, что его изменили.</summary>
    public (long Length, DateTime Written) Stamp { get; }

    /// <summary>Менять можно только ZIP, и только если сам файл не «только чтение».</summary>
    public bool CanEdit => Format == "ZIP" && !IsReadOnlyFile(File);

    public ArchiveIndex(string file, string format, IReadOnlyList<ArchiveEntry> entries, (long, DateTime) stamp)
    {
        File = file;
        Format = format;
        Entries = entries;
        Stamp = stamp;
        _nodes[""] = Root;
        foreach (var e in entries)
        {
            if (ArchivePath.Sanitize(e.RawName) is not { } path)
            {
                // «./» в tar — просто корень, а не опасный путь.
                if (e.RawName.Replace('\\', '/').Trim('/', '.').Length > 0 || e.RawName.Contains("..")) UnsafeCount++;
                continue;
            }
            if (e.Encrypted) HasEncrypted = true;
            string parent = Folder(ArchivePath.Parent(path)).Path;
            path = Join(parent, ArchivePath.NameOf(path));
            if (_nodes.TryGetValue(path, out var existing))
            {
                if (e.IsFolder && existing.IsFolder)
                {
                    existing.Entry ??= e;
                    existing.Indexes.Add(e.Index);
                    existing.Modified = e.Modified;
                    continue;
                }
                path = Unique(path); // два файла с одним именем: показываем оба, ничего не теряем
            }
            var node = new ArchiveNode
            {
                Path = path, IsFolder = e.IsFolder, Entry = e, Modified = e.Modified,
                Size = e.IsFolder ? 0 : e.Size, PackedSize = e.IsFolder ? 0 : e.PackedSize, FileCount = e.IsFolder ? 0 : 1,
            };
            node.Indexes.Add(e.Index);
            Attach(node);
        }
        FolderCount = _nodes.Values.Count(n => n.IsFolder) - 1;
        Summarize();
    }

    public ArchiveNode? Find(string inner) => _nodes.GetValueOrDefault(inner.Trim('\\'));

    /// <summary>Свободное имя: «файл (2).txt».</summary>
    public string Unique(string path, Func<string, bool>? alsoTaken = null)
    {
        string parent = ArchivePath.Parent(path), name = ArchivePath.NameOf(path);
        string stem = System.IO.Path.GetFileNameWithoutExtension(name), ext = System.IO.Path.GetExtension(name);
        if (stem.Length == 0) (stem, ext) = (name, "");
        for (int i = 2; ; i++)
        {
            string candidate = Join(parent, $"{stem} ({i}){ext}");
            if (!_nodes.ContainsKey(candidate) && alsoTaken?.Invoke(candidate) != true) return candidate;
        }
    }

    private static string Join(string parent, string name) => parent.Length == 0 ? name : parent + "\\" + name;

    private void Attach(ArchiveNode node)
    {
        _nodes[node.Path] = node;
        _nodes[ArchivePath.Parent(node.Path)].ChildList.Add(node);
    }

    /// <summary>Папка по пути; недостающие создаются (в архивах часто нет отдельных записей о папках).</summary>
    private ArchiveNode Folder(string path)
    {
        if (_nodes.TryGetValue(path, out var n))
        {
            if (n.IsFolder) return n;
            path = Unique(path); // файл и папка с одним именем
        }
        // Вложенность задаёт архив, и она может быть огромной — поэтому цикл, а не рекурсия.
        var node = Root;
        foreach (var part in path.Split('\\'))
        {
            string p = Join(node.Path, part);
            if (!_nodes.TryGetValue(p, out var next) || !next.IsFolder)
            {
                if (next != null) p = Unique(p);
                next = new ArchiveNode { Path = p, IsFolder = true };
                Attach(next);
            }
            node = next;
        }
        return node;
    }

    private void Summarize()
    {
        foreach (var n in Root.SelfAndDescendants().Reverse())
        {
            if (!n.IsFolder || n == Root && n.ChildList.Count == 0) continue;
            long size = 0, packed = 0;
            foreach (var c in n.ChildList)
            {
                size = Sum(size, c.Size);
                packed = Sum(packed, c.PackedSize);
                n.FileCount += c.FileCount;
                if (n.Entry == null && c.Modified > n.Modified) n.Modified = c.Modified;
            }
            n.Size = size;
            n.PackedSize = packed;
        }
    }

    /// <summary>Сложение без переполнения: размеры в архиве могут быть выдуманными.</summary>
    public static long Sum(long a, long b) => a > long.MaxValue - b ? long.MaxValue : a + b;

    public static (long, DateTime) StampOf(string file)
    {
        var fi = new FileInfo(file);
        if (!fi.Exists) throw new ArchiveException(Localization.L.T("Архив не найден — возможно, его переместили или удалили."));
        return (fi.Length, fi.LastWriteTimeUtc);
    }

    private static bool IsReadOnlyFile(string file)
    {
        try { return (System.IO.File.GetAttributes(file) & FileAttributes.ReadOnly) != 0; }
        catch { return true; }
    }
}

/// <summary>Последние открытые архивы: оглавление перечитывается, только если файл изменился.</summary>
public static class ArchiveCache
{
    private const int Capacity = 6;
    private static readonly LinkedList<ArchiveIndex> Recent = new();

    public static ArchiveIndex Get(string file, CancellationToken ct = default)
    {
        file = Path.GetFullPath(file);
        var stamp = ArchiveIndex.StampOf(file);
        lock (Recent)
            if (Recent.FirstOrDefault(i => Same(i.File, file)) is { } hit && hit.Stamp == stamp)
            {
                Recent.Remove(hit);
                Recent.AddFirst(hit);
                return hit;
            }
        var index = ArchivePath.IsZipName(file) ? ZipArchiveReader.ReadIndex(file, stamp, ct) : LibArchive.ReadIndex(file, stamp, ct);
        lock (Recent)
        {
            Forget(file);
            Recent.AddFirst(index);
            while (Recent.Count > Capacity) Recent.RemoveLast();
        }
        return index;
    }

    /// <summary>Оглавление, если оно уже прочитано (без обращения к диску за содержимым).</summary>
    public static ArchiveIndex? Peek(string file)
    {
        lock (Recent) return Recent.FirstOrDefault(i => Same(i.File, file));
    }

    public static void Forget(string file)
    {
        lock (Recent)
            for (var n = Recent.First; n != null;)
            {
                var next = n.Next;
                if (Same(n.Value.File, file)) Recent.Remove(n);
                n = next;
            }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
