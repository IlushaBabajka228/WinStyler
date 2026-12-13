using System.IO;
using System.IO.Compression;
using System.Text;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Archives;

/// <summary>Что положить в архив: файл с диска или пустая папка (<see cref="Source"/> = null).</summary>
internal sealed class ZipAddition
{
    /// <summary>Имя в архиве через «/», у папки — с «/» на конце.</summary>
    public required string Name { get; init; }
    public string? Source { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    public FileAttributes Attributes { get; init; }

    public ZipAddition WithName(string name) => new() { Name = name, Source = Source, Size = Size, Modified = Modified, Attributes = Attributes };
}

/// <summary>План нового содержимого архива: что оставить (возможно, под другим именем) и что добавить.</summary>
internal sealed class ZipPlan
{
    /// <summary>Записи старого архива и их новые имена (null — имя прежнее).</summary>
    public List<(ZipItem Item, string? NewName)> Keep { get; } = new();
    public List<ZipAddition> Add { get; } = new();
    public byte[] Comment { get; init; } = Array.Empty<byte>();
    public CompressionLevel Level { get; init; } = CompressionLevel.Optimal;
}

/// <summary>
/// Пишет ZIP. Нетронутые файлы копируются сжатыми, как есть: быстро, без потери качества сжатия, дат, полей и шифрования.
/// Пишем всегда в новый файл — исходный архив никто не трогает, пока новый не готов.
/// </summary>
internal static class ZipWriter
{
    /// <summary>Эти файлы уже сжаты: повторное сжатие тратит время и почти ничего не даёт.</summary>
    private static readonly HashSet<string> Compressed = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".avif",
        ".mp3", ".m4a", ".aac", ".ogg", ".opus", ".flac", ".wma", ".mp4", ".m4v", ".mov", ".mkv", ".avi", ".webm", ".wmv",
        ".docx", ".xlsx", ".pptx", ".epub", ".jar", ".apk", ".msix", ".appx", ".cab", ".msi", ".woff2",
    };

    /// <summary>Записать архив. Возвращает файлы, которые не удалось прочитать (заняты, нет доступа).</summary>
    public static List<(string Source, string Error)> Write(Stream? old, Stream output, ZipPlan plan, ArchiveProgress progress, CancellationToken ct)
    {
        var failed = new List<(string, string)>();
        var directory = new List<ZipItem>();
        var buffer = new byte[1 << 17];
        foreach (var (item, newName) in plan.Keep)
        {
            ct.ThrowIfCancellationRequested();
            progress.Current = newName ?? item.Name;
            directory.Add(CopyRaw(old!, output, item, newName, buffer, progress, ct));
        }
        foreach (var add in plan.Add)
        {
            ct.ThrowIfCancellationRequested();
            progress.Current = add.Name;
            long start = output.Position, before = progress.Done;
            try
            {
                directory.Add(AddNew(output, add, plan.Level, buffer, progress, ct));
            }
            catch (SourceFileException ex)
            {
                // Файл с диска не прочитался — убираем его начатую запись и продолжаем с остальными.
                output.SetLength(start);
                output.Position = start;
                progress.Add(before + add.Size - progress.Done);
                failed.Add((add.Source!, ArchiveErrors.Describe(ex.InnerException!)));
            }
        }
        WriteDirectory(output, directory, plan.Comment);
        return failed;
    }

    private static ZipItem CopyRaw(Stream old, Stream output, ZipItem e, string? newName, byte[] buffer, ArchiveProgress progress, CancellationToken ct)
    {
        var (dataStart, header, nameAndExtra) = ZipDirectory.ReadLocal(old, e);
        int nameLength = ZipDirectory.U16(header, 26);
        byte[] name = nameAndExtra[..nameLength], extra = nameAndExtra[nameLength..];
        var copy = new ZipItem
        {
            MadeBy = e.MadeBy, Needed = e.Needed, Flags = e.Flags, Method = e.Method, InternalAttributes = e.InternalAttributes,
            DosTime = e.DosTime, Crc = e.Crc, ExternalAttributes = e.ExternalAttributes, Packed = e.Packed, Size = e.Size,
            Offset = output.Position, NameBytes = e.NameBytes, Extra = e.Extra, Comment = e.Comment, Name = e.Name,
        };
        if (newName != null)
        {
            name = copy.NameBytes = NameBytes(newName);
            copy.Name = newName;
            // Старое имя могло быть в DOS-кодировке. Комментарий файла она тоже касается — переводить его незачем, он почти не встречается.
            copy.Flags |= 0x800;
            extra = ZipDirectory.WithoutExtra(extra, 0x7075);
            copy.Extra = ZipDirectory.WithoutExtra(copy.Extra, 0x7075);
        }
        var w = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        w.Write(header, 0, 6);
        w.Write(copy.Flags);
        w.Write(header, 8, 18);
        w.Write((ushort)name.Length);
        w.Write((ushort)extra.Length);
        w.Write(name);
        w.Write(extra);

        old.Position = dataStart;
        for (long left = e.Packed; left > 0;)
        {
            ct.ThrowIfCancellationRequested();
            int n = old.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
            if (n == 0) throw ZipDirectory.Damaged();
            output.Write(buffer, 0, n);
            left -= n;
            progress.Add(n);
        }
        // Флаг «размеры после данных» оставляем (от него зависит проверка пароля), поэтому и саму запись пишем.
        if (e.HasDescriptor)
        {
            w.Write(ZipDirectory.DescriptorSignature);
            w.Write(e.Crc);
            if (ZipDirectory.FindExtra(extra, 0x0001) != null) { w.Write(e.Packed); w.Write(e.Size); }
            else { w.Write((uint)e.Packed); w.Write((uint)e.Size); }
        }
        return copy;
    }

    /// <summary>Не прочитался исходный файл (а не записался архив) — такую ошибку можно пережить.</summary>
    private sealed class SourceFileException(Exception inner) : Exception(inner.Message, inner);

    private static ZipItem AddNew(Stream output, ZipAddition add, CompressionLevel level, byte[] buffer, ArchiveProgress progress, CancellationToken ct)
    {
        FileStream? source = null;
        try
        {
            if (add.Source != null)
                // Открытые в программах документы тоже читаем.
                source = Guard(() => new FileStream(add.Source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan));
            long expected = source == null ? 0 : Guard(() => source.Length);
            bool store = expected == 0 || level == CompressionLevel.NoCompression
                         || level != CompressionLevel.SmallestSize && Compressed.Contains(Path.GetExtension(add.Name));
            bool big = expected >= 0xF000_0000; // с запасом: несжимаемые данные в архиве чуть больше исходных

            var name = NameBytes(add.Name);
            var time = TimeExtra(add.Modified);
            var e = new ZipItem
            {
                MadeBy = 45, Needed = (ushort)(big ? 45 : 20), Flags = (ushort)(name.Any(b => b > 127) ? 0x800 : 0), Method = (ushort)(store ? 0 : 8),
                DosTime = ZipDirectory.ToDosTime(add.Modified), NameBytes = name, Name = add.Name, Extra = time, Offset = output.Position,
                ExternalAttributes = (uint)add.Attributes & 0x27 | (add.Source == null ? 0x10u : 0),
            };
            WriteLocal(output, e, big);
            long dataStart = output.Position;

            if (source != null)
            {
                Stream target = store ? output : new DeflateStream(output, level, leaveOpen: true);
                try
                {
                    int n;
                    while ((n = Guard(() => source.Read(buffer, 0, buffer.Length))) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        e.Crc = Crc32.Append(e.Crc, buffer.AsSpan(0, n));
                        e.Size += n;
                        target.Write(buffer, 0, n);
                        progress.Add(n);
                    }
                }
                finally
                {
                    if (!store) target.Dispose();
                }
            }
            long end = output.Position;
            e.Packed = end - dataStart;
            if (!big && (e.Size >= uint.MaxValue || e.Packed >= uint.MaxValue))
                throw new SourceFileException(new ArchiveException(L.T("Файл вырос во время сжатия.")));
            // Теперь размеры и сумма известны — возвращаемся и вписываем их в заголовок.
            output.Position = e.Offset;
            WriteLocal(output, e, big);
            output.Position = end;
            return e;
        }
        finally
        {
            source?.Dispose();
        }
    }

    private static T Guard<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { throw new SourceFileException(ex); }
    }

    private static void WriteLocal(Stream output, ZipItem e, bool zip64)
    {
        var w = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        w.Write(ZipDirectory.LocalSignature);
        w.Write(e.Needed);
        w.Write(e.Flags);
        w.Write(e.Method);
        w.Write(e.DosTime);
        w.Write(e.Crc);
        w.Write(zip64 ? uint.MaxValue : (uint)e.Packed);
        w.Write(zip64 ? uint.MaxValue : (uint)e.Size);
        w.Write((ushort)e.NameBytes.Length);
        w.Write((ushort)(e.Extra.Length + (zip64 ? 20 : 0)));
        w.Write(e.NameBytes);
        if (zip64)
        {
            w.Write((ushort)1);
            w.Write((ushort)16);
            w.Write(e.Size);
            w.Write(e.Packed);
        }
        w.Write(e.Extra);
    }

    private static void WriteDirectory(Stream output, List<ZipItem> items, byte[] comment)
    {
        long start = output.Position;
        var w = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        foreach (var e in items)
        {
            bool bigSize = e.Size >= uint.MaxValue, bigPacked = e.Packed >= uint.MaxValue, bigOffset = e.Offset >= uint.MaxValue;
            var rest = ZipDirectory.WithoutExtra(e.Extra, 0x0001);
            int zip64 = (bigSize ? 8 : 0) + (bigPacked ? 8 : 0) + (bigOffset ? 8 : 0);
            w.Write(ZipDirectory.CentralSignature);
            w.Write(e.MadeBy);
            w.Write(zip64 > 0 ? Math.Max(e.Needed, (ushort)45) : e.Needed);
            w.Write(e.Flags);
            w.Write(e.Method);
            w.Write(e.DosTime);
            w.Write(e.Crc);
            w.Write(bigPacked ? uint.MaxValue : (uint)e.Packed);
            w.Write(bigSize ? uint.MaxValue : (uint)e.Size);
            w.Write((ushort)e.NameBytes.Length);
            w.Write((ushort)(rest.Length + (zip64 > 0 ? zip64 + 4 : 0)));
            w.Write((ushort)e.Comment.Length);
            w.Write((ushort)0);
            w.Write(e.InternalAttributes);
            w.Write(e.ExternalAttributes);
            w.Write(bigOffset ? uint.MaxValue : (uint)e.Offset);
            w.Write(e.NameBytes);
            if (zip64 > 0)
            {
                w.Write((ushort)1);
                w.Write((ushort)zip64);
                if (bigSize) w.Write(e.Size);
                if (bigPacked) w.Write(e.Packed);
                if (bigOffset) w.Write(e.Offset);
            }
            w.Write(rest);
            w.Write(e.Comment);
        }
        long end = output.Position, size = end - start;
        if (items.Count >= 0xFFFF || size >= uint.MaxValue || start >= uint.MaxValue)
        {
            w.Write(ZipDirectory.Zip64EndSignature);
            w.Write(44L);
            w.Write((ushort)45);
            w.Write((ushort)45);
            w.Write(0);
            w.Write(0);
            w.Write((long)items.Count);
            w.Write((long)items.Count);
            w.Write(size);
            w.Write(start);
            w.Write(ZipDirectory.Zip64LocatorSignature);
            w.Write(0);
            w.Write(end);
            w.Write(1);
        }
        ushort count = (ushort)Math.Min(items.Count, 0xFFFF);
        w.Write(ZipDirectory.EndSignature);
        w.Write(0);
        w.Write(count);
        w.Write(count);
        w.Write((uint)Math.Min(size, uint.MaxValue));
        w.Write((uint)Math.Min(start, uint.MaxValue));
        w.Write((ushort)comment.Length);
        w.Write(comment);
    }

    private static byte[] NameBytes(string name)
    {
        var b = Encoding.UTF8.GetBytes(name);
        return b.Length <= ushort.MaxValue ? b : throw new PathTooLongException();
    }

    /// <summary>Точное время изменения (UTC, до секунды): само поле DOS — местное время с шагом 2 с.</summary>
    private static byte[] TimeExtra(DateTime modified)
    {
        long unix = new DateTimeOffset(modified == default ? DateTime.Now : modified).ToUnixTimeSeconds();
        if (unix is < 0 or > int.MaxValue) return Array.Empty<byte>();
        var x = new byte[] { 0x55, 0x54, 5, 0, 1, 0, 0, 0, 0 };
        BitConverter.TryWriteBytes(x.AsSpan(5), (int)unix);
        return x;
    }
}
