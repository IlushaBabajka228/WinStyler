using System.IO;
using System.IO.Compression;
using System.Text;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Archives;

/// <summary>Чтение ZIP: оглавление и отдельные файлы, без распаковки всего архива.</summary>
internal static class ZipArchiveReader
{
    private const ushort Stored = 0, Deflate = 8, Deflate64 = 9, Aes = 99;

    internal static FileStream OpenFile(string file) =>
        new(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16, FileOptions.RandomAccess);

    public static ArchiveIndex ReadIndex(string file, (long, DateTime) stamp, CancellationToken ct)
    {
        using var fs = OpenFile(file);
        var dir = ZipDirectory.Read(fs, ct);
        var entries = dir.Items.Select((e, i) => new ArchiveEntry
        {
            Index = i, RawName = e.Name, IsFolder = e.IsFolder, Size = e.Size, PackedSize = e.Packed, Modified = ZipDirectory.TimeOf(e),
            Method = MethodName(e), Encrypted = e.Encrypted, IsLink = e.IsLink, Crc = e.Crc,
            // Атрибуты DOS/Windows лежат в младшем байте; «системный» не переносим.
            Attributes = (FileAttributes)(e.ExternalAttributes & 0x03),
        }).ToList();
        string comment = "";
        try { comment = Encoding.UTF8.GetString(dir.Comment).Trim(); } catch { /* ignore */ }
        return new ArchiveIndex(file, "ZIP", entries, stamp) { Comment = comment, Overlapping = dir.HasOverlaps() };
    }

    /// <summary>Прочитать выбранные записи. <paramref name="sink"/> сам открывает поток — ошибка в одном файле не мешает остальным.</summary>
    public static void Read(string file, IReadOnlyCollection<int> wanted, byte[]? password, CancellationToken ct, Action<int, Func<Stream>> sink)
    {
        using var fs = OpenFile(file);
        var dir = ZipDirectory.Read(fs, ct);
        ZipArchive? fallback = null;
        try
        {
            // По порядку в файле: диск читается подряд.
            foreach (int i in wanted.Where(i => i < dir.Items.Count).OrderBy(i => dir.Items[i].Offset))
            {
                ct.ThrowIfCancellationRequested();
                sink(i, () => Open(fs, dir.Items[i], password, () =>
                {
                    // Deflate64 (так «Сжатая папка» Windows пакует большие файлы) .NET умеет только внутри ZipArchive.
                    fallback ??= new ZipArchive(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete), ZipArchiveMode.Read);
                    return fallback.Entries[i].Open();
                }));
            }
        }
        finally
        {
            fallback?.Dispose();
        }
    }

    internal static Stream Open(Stream fs, ZipItem e, byte[]? password, Func<Stream>? deflate64 = null)
    {
        if (e.IsLink) throw new ArchiveException(L.T("Это ссылка, а не файл — её не распаковываем."));
        var (start, _, _) = ZipDirectory.ReadLocal(fs, e);
        Stream raw = new SliceStream(fs, start, e.Packed);
        ushort method = e.Method;
        uint? crc = e.Crc;
        Action? atEnd = null;

        if (e.Encrypted)
        {
            if ((e.Flags & 0x40) != 0) throw Unsupported(e);
            if (password == null) throw new ArchivePasswordException();
            if (method == Aes)
            {
                if (ZipDirectory.FindExtra(e.Extra, 0x9901) is not { Length: >= 7 } x) throw ZipDirectory.Damaged();
                method = ZipDirectory.U16(x.Span, 5);
                if (ZipDirectory.U16(x.Span, 0) == 2) crc = null; // AE-2: вместо CRC — подпись HMAC
                var aes = new ZipAesStream(raw, e.Packed, password, x.Span[4]);
                atEnd = aes.Verify;
                raw = aes;
            }
            else raw = new ZipCryptoStream(raw, password, (byte)(e.HasDescriptor ? e.DosTime >> 8 : e.Crc >> 24));
        }

        Stream data = method switch
        {
            Stored => raw,
            Deflate => new DeflateStream(raw, CompressionMode.Decompress),
            Deflate64 when !e.Encrypted && deflate64 != null => deflate64(),
            _ => throw Unsupported(e),
        };
        return new CheckedStream(data, e.Size, crc, atEnd);
    }

    private static ArchiveException Unsupported(ZipItem e) => new(L.F("Способ сжатия «{0}» не поддерживается.", MethodName(e)));

    private static string MethodName(ZipItem e)
    {
        int method = e.Method;
        if (method == Aes && ZipDirectory.FindExtra(e.Extra, 0x9901) is { Length: >= 7 } x) method = ZipDirectory.U16(x.Span, 5);
        string name = method switch
        {
            Stored => L.T("Без сжатия"), Deflate => "Deflate", Deflate64 => "Deflate64", 12 => "BZip2", 14 => "LZMA", 93 => "Zstandard", 95 => "XZ", 98 => "PPMd",
            _ => "№" + method,
        };
        return e.Encrypted ? name + (e.Method == Aes ? " + AES" : " + ZipCrypto") : name;
    }

    /// <summary>Подобрать кодировку пароля и проверить его. null — пароль неверный.</summary>
    public static byte[]? TryPassword(string file, string password, CancellationToken ct)
    {
        using var fs = OpenFile(file);
        var dir = ZipDirectory.Read(fs, ct);
        // Проверяем на самом маленьком файле: его можно распаковать целиком и сверить сумму.
        var probe = dir.Items.Where(i => i.Encrypted && !i.IsLink && i.Size > 0).MinBy(i => i.Packed) ?? dir.Items.FirstOrDefault(i => i.Encrypted && !i.IsLink);
        if (probe == null) return Array.Empty<byte>();
        // Архиваторы пишут русские пароли в разных кодировках.
        foreach (var bytes in new[] { 65001, 866, 1251 }.Select(cp => Encoding.GetEncoding(cp).GetBytes(password)).DistinctBy(Convert.ToHexString))
        {
            try
            {
                using var s = Open(fs, probe, bytes);
                var buf = new byte[1 << 16];
                long total = 0;
                int n;
                while (total < 32_000_000 && (n = s.Read(buf)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    total += n;
                }
                return bytes;
            }
            catch (WrongPasswordException) { }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException || ex.GetType() == typeof(ArchiveException) && probe.Method is Stored or Deflate)
            {
                // ZipCrypto проверяет пароль всего одним байтом: каждый 256-й неверный «проходит», но распаковывается мусор.
            }
        }
        return null;
    }
}

/// <summary>Введённые пароли — только в памяти, до закрытия программы.</summary>
public static class ArchivePasswords
{
    private static readonly Dictionary<string, byte[]> Known = new(StringComparer.OrdinalIgnoreCase);

    internal static byte[]? Get(string file)
    {
        lock (Known) return Known.GetValueOrDefault(file);
    }

    public static bool IsKnown(string file) => Get(file) != null;

    /// <summary>Проверить пароль и запомнить, если он подошёл.</summary>
    public static bool TryUnlock(string file, string password, CancellationToken ct = default)
    {
        if (ZipArchiveReader.TryPassword(file, password, ct) is not { } bytes) return false;
        lock (Known) Known[file] = bytes;
        return true;
    }

    public static void Forget(string file)
    {
        lock (Known) Known.Remove(file);
    }
}
