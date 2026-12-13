using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Archives;

/// <summary>Запись центрального каталога ZIP — все поля, чтобы при правке архива переписать её без потерь.</summary>
internal sealed class ZipItem
{
    public ushort MadeBy, Needed, Flags, Method, InternalAttributes;
    public uint DosTime, Crc, ExternalAttributes;
    public long Packed, Size, Offset;
    public byte[] NameBytes = Array.Empty<byte>(), Extra = Array.Empty<byte>(), Comment = Array.Empty<byte>();
    public string Name = "";

    public bool Encrypted => (Flags & 1) != 0;
    public bool HasDescriptor => (Flags & 8) != 0;
    private bool Unix => MadeBy >> 8 is 3 or 19; // Linux, macOS
    private int UnixType => Unix ? (int)(ExternalAttributes >> 16) & 0xF000 : 0;
    public bool IsLink => UnixType == 0xA000 || (ExternalAttributes & (uint)FileAttributes.ReparsePoint) != 0 && !Unix;
    public bool IsFolder => Name.EndsWith('/') || Name.EndsWith('\\') || UnixType == 0x4000 || !Unix && Size == 0 && (ExternalAttributes & 0x10) != 0;
}

/// <summary>
/// Оглавление ZIP. System.IO.Compression.ZipArchive не отдаёт сжатые данные как есть и не умеет пароли,
/// а при правке перечитывает архив в память — поэтому контейнер разбираем сами (сжатие — по-прежнему из .NET).
/// </summary>
internal sealed class ZipDirectory
{
    public const uint LocalSignature = 0x04034b50, CentralSignature = 0x02014b50, EndSignature = 0x06054b50,
        Zip64EndSignature = 0x06064b50, Zip64LocatorSignature = 0x07064b50, DescriptorSignature = 0x08074b50;
    private const int MaxDirectory = 1 << 30;

    public List<ZipItem> Items { get; } = new();
    public byte[] Comment { get; private set; } = Array.Empty<byte>();

    public static ZipDirectory Read(Stream s, CancellationToken ct = default)
    {
        var (dir, end) = FindEnd(s);
        ct.ThrowIfCancellationRequested();

        int disk = U16(end.Data, end.Pos + 4);
        long count = U16(end.Data, end.Pos + 10), size = U32(end.Data, end.Pos + 12), offset = U32(end.Data, end.Pos + 16);
        long directoryEnd = end.FileOffset;

        if (end.FileOffset >= 20)
        {
            var loc = ReadAt(s, end.FileOffset - 20, 20);
            if (U32(loc, 0) == Zip64LocatorSignature)
            {
                long pos = (long)U64(loc, 8);
                // Если перед архивом что-то приписано (самораспаковка), указатель сдвинут — ищем запись прямо перед локатором.
                if (pos < 0 || pos > s.Length - 56 || U32(ReadAt(s, pos, 4), 0) != Zip64EndSignature) pos = end.FileOffset - 20 - 56;
                if (pos >= 0 && ReadAt(s, pos, 56) is var z && U32(z, 0) == Zip64EndSignature)
                {
                    disk = (int)U32(z, 16);
                    count = (long)U64(z, 32);
                    size = (long)U64(z, 40);
                    offset = (long)U64(z, 48);
                    directoryEnd = pos;
                }
            }
        }
        if (disk != 0 && disk != 0xFFFF) throw new ArchiveException(L.T("Это часть многотомного архива — такие архивы не поддерживаются."));
        if (size < 0 || offset < 0 || size > directoryEnd) throw Damaged();
        if (size > MaxDirectory) throw new ArchiveException(L.T("В архиве слишком много файлов."));

        long start = directoryEnd - size, shift = start - offset;
        if (shift != 0 && offset + 4 <= s.Length && size > 0 && U32(ReadAt(s, offset, 4), 0) == CentralSignature)
        {
            start = offset;
            shift = 0;
        }
        var data = ReadAt(s, start, (int)size);
        int p = 0;
        while (p < data.Length)
        {
            if ((dir.Items.Count & 1023) == 0) ct.ThrowIfCancellationRequested();
            if (p + 46 > data.Length || U32(data, p) != CentralSignature)
            {
                if (dir.Items.Count >= count) break; // после каталога бывает цифровая подпись
                throw Damaged();
            }
            int n = U16(data, p + 28), x = U16(data, p + 30), c = U16(data, p + 32);
            if (p + 46 + n + x + c > data.Length) throw Damaged();
            var item = new ZipItem
            {
                MadeBy = U16(data, p + 4), Needed = U16(data, p + 6), Flags = U16(data, p + 8), Method = U16(data, p + 10),
                DosTime = U32(data, p + 12), Crc = U32(data, p + 16), Packed = U32(data, p + 20), Size = U32(data, p + 24),
                InternalAttributes = U16(data, p + 36), ExternalAttributes = U32(data, p + 38), Offset = U32(data, p + 42),
                NameBytes = data.AsSpan(p + 46, n).ToArray(), Extra = data.AsSpan(p + 46 + n, x).ToArray(),
                Comment = data.AsSpan(p + 46 + n + x, c).ToArray(),
            };
            ReadZip64(item);
            item.Offset += shift;
            if (item.Size < 0 || item.Packed < 0 || item.Offset < 0 || item.Packed > s.Length || item.Offset > s.Length - 30) throw Damaged();
            dir.Items.Add(item);
            p += 46 + n + x + c;
        }
        DecodeNames(dir.Items);
        return dir;
    }

    private static (ZipDirectory Dir, (byte[] Data, int Pos, long FileOffset) End) FindEnd(Stream s)
    {
        if (s.Length == 0) throw new ArchiveException(L.T("Файл архива пустой (0 байт)."));
        int tail = (int)Math.Min(s.Length, 65557);
        var buf = ReadAt(s, s.Length - tail, tail);
        for (int i = tail - 22; i >= 0; i--)
        {
            if (U32(buf, i) != EndSignature) continue;
            int comment = U16(buf, i + 20);
            if (i + 22 + comment > tail) continue;
            var dir = new ZipDirectory { Comment = buf.AsSpan(i + 22, comment).ToArray() };
            return (dir, (buf, i, s.Length - tail + i));
        }
        bool zip = s.Length >= 4 && U32(ReadAt(s, 0, 4), 0) == LocalSignature;
        throw new ArchiveException(zip ? L.T("Архив повреждён или скачан не полностью.") : L.T("Это не ZIP-архив, или он повреждён."));
    }

    /// <summary>Размеры больше 4 ГБ лежат в дополнительном поле 0x0001.</summary>
    private static void ReadZip64(ZipItem e)
    {
        if (e.Size != uint.MaxValue && e.Packed != uint.MaxValue && e.Offset != uint.MaxValue) return;
        if (FindExtra(e.Extra, 0x0001) is not { } x) return;
        int p = 0;
        long Next()
        {
            if (p + 8 > x.Length) throw Damaged();
            long v = (long)U64(x.Span, p);
            p += 8;
            return v;
        }
        if (e.Size == uint.MaxValue) e.Size = Next();
        if (e.Packed == uint.MaxValue) e.Packed = Next();
        if (e.Offset == uint.MaxValue) e.Offset = Next();
    }

    internal static ReadOnlyMemory<byte>? FindExtra(byte[] extra, ushort id)
    {
        for (int p = 0; p + 4 <= extra.Length;)
        {
            int len = U16(extra, p + 2);
            if (p + 4 + len > extra.Length) return null;
            if (U16(extra, p) == id) return extra.AsMemory(p + 4, len);
            p += 4 + len;
        }
        return null;
    }

    /// <summary>Дополнительные поля без указанных (перед перезаписью).</summary>
    internal static byte[] WithoutExtra(byte[] extra, params ushort[] ids)
    {
        using var ms = new MemoryStream(extra.Length);
        int p = 0;
        while (p + 4 <= extra.Length)
        {
            int len = U16(extra, p + 2);
            if (p + 4 + len > extra.Length) break;
            if (!ids.Contains(U16(extra, p))) ms.Write(extra, p, 4 + len);
            p += 4 + len;
        }
        return ms.ToArray();
    }

    // =====================================================================
    //  Кодировка имён
    // =====================================================================

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    static ZipDirectory() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>
    /// Имя с флагом UTF-8 читаем как UTF-8. Без флага бывает по-разному: «Сжатая папка» Windows и старые
    /// архиваторы пишут в DOS-кодировке (866 для русского), а macOS — в UTF-8, но флаг не ставит.
    /// Настоящая кириллица в 866 никогда не содержит байтов C2–DF (там рамки), а в UTF-8 они есть всегда.
    /// </summary>
    private static void DecodeNames(List<ZipItem> items)
    {
        Encoding oem = Oem();
        foreach (var e in items)
        {
            if ((e.Flags & 0x800) != 0) { e.Name = Encoding.UTF8.GetString(e.NameBytes); continue; }
            if (e.NameBytes.All(b => b < 128)) { e.Name = Encoding.ASCII.GetString(e.NameBytes); continue; }
            if (UnicodePath(e) is { } unicode) { e.Name = unicode; continue; }
            bool unix = e.MadeBy >> 8 is 3 or 19;
            if (unix || e.NameBytes.Any(b => b is >= 0xC2 and <= 0xDF))
                try { e.Name = StrictUtf8.GetString(e.NameBytes); continue; }
                catch (DecoderFallbackException) { /* не UTF-8 */ }
            e.Name = oem.GetString(e.NameBytes);
        }
    }

    /// <summary>Поле Info-ZIP «Unicode Path» (0x7075) — имя в UTF-8; верно, если совпала контрольная сумма обычного имени.</summary>
    private static string? UnicodePath(ZipItem e)
    {
        if (FindExtra(e.Extra, 0x7075) is not { Length: > 5 } x || x.Span[0] != 1) return null;
        return U32(x.Span, 1) == Crc32.Compute(e.NameBytes) ? Encoding.UTF8.GetString(x.Span[5..]) : null;
    }

    private static Encoding Oem()
    {
        // 437/850/65001 ничего не говорят о языке архива — тогда кириллица (866), как и раньше.
        uint cp = GetOEMCP();
        try { return Encoding.GetEncoding(cp is 437 or 850 or 65001 ? 866 : (int)cp); }
        catch { return Encoding.GetEncoding(866); }
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    // =====================================================================

    public static DateTime TimeOf(ZipItem e)
    {
        try
        {
            if (FindExtra(e.Extra, 0x000A) is { Length: >= 32 } ntfs && U16(ntfs.Span, 4) == 1)
                return DateTime.FromFileTime((long)U64(ntfs.Span, 8));
            if (FindExtra(e.Extra, 0x5455) is { Length: >= 5 } unix && (unix.Span[0] & 1) != 0)
                return DateTimeOffset.FromUnixTimeSeconds((int)U32(unix.Span, 1)).LocalDateTime;
            uint d = e.DosTime >> 16, t = e.DosTime & 0xFFFF;
            return d == 0 ? default : new DateTime((int)(d >> 9) + 1980, (int)(d >> 5) & 15, (int)d & 31, (int)(t >> 11), (int)(t >> 5) & 63, Math.Min(59, (int)(t & 31) * 2));
        }
        catch (ArgumentException)
        {
            return default; // выдуманная дата
        }
    }

    public static uint ToDosTime(DateTime t)
    {
        if (t.Year < 1980) return 0x00210000; // 1 января 1980
        if (t.Year > 2107) t = new DateTime(2107, 12, 31);
        return (uint)((t.Year - 1980) << 25 | t.Month << 21 | t.Day << 16 | t.Hour << 11 | t.Minute << 5 | t.Second / 2);
    }

    /// <summary>Накладываются ли данные записей друг на друга (приём «zip-бомб»: один кусок распаковывается тысячи раз).</summary>
    public bool HasOverlaps()
    {
        long end = 0;
        foreach (var e in Items.OrderBy(i => i.Offset))
        {
            if (e.Offset < end) return true;
            end = e.Offset + 30 + e.NameBytes.Length + e.Packed;
        }
        return false;
    }

    /// <summary>Где в файле начинаются сжатые данные записи.</summary>
    public static (long DataStart, byte[] Header, byte[] NameAndExtra) ReadLocal(Stream s, ZipItem e)
    {
        var h = ReadAt(s, e.Offset, 30);
        if (U32(h, 0) != LocalSignature) throw Damaged();
        int n = U16(h, 26), x = U16(h, 28);
        long start = e.Offset + 30 + n + x;
        if (start + e.Packed > s.Length) throw Damaged();
        return (start, h, ReadAt(s, e.Offset + 30, n + x));
    }

    public static ArchiveException Damaged() => new(L.T("Архив повреждён или скачан не полностью."));

    internal static byte[] ReadAt(Stream s, long pos, int count)
    {
        if (pos < 0 || pos + count > s.Length) throw Damaged();
        var buf = new byte[count];
        s.Position = pos;
        s.ReadExactly(buf);
        return buf;
    }

    internal static ushort U16(ReadOnlySpan<byte> b, int p) => BinaryPrimitives.ReadUInt16LittleEndian(b[p..]);
    internal static uint U32(ReadOnlySpan<byte> b, int p) => BinaryPrimitives.ReadUInt32LittleEndian(b[p..]);
    internal static ulong U64(ReadOnlySpan<byte> b, int p) => BinaryPrimitives.ReadUInt64LittleEndian(b[p..]);
}

/// <summary>CRC-32 (в .NET он только в отдельном пакете). Считает по 8 байт за раз — быстрее, чем распаковка.</summary>
internal static class Crc32
{
    internal static readonly uint[][] Tables = Build();

    private static uint[][] Build()
    {
        var t = Enumerable.Range(0, 8).Select(_ => new uint[256]).ToArray();
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            t[0][i] = c;
        }
        for (int i = 0; i < 256; i++)
            for (int k = 1; k < 8; k++) t[k][i] = t[0][t[k - 1][i] & 255] ^ (t[k - 1][i] >> 8);
        return t;
    }

    public static uint Compute(ReadOnlySpan<byte> data) => Append(0, data);

    /// <summary>Продолжить подсчёт: <paramref name="crc"/> — сумма предыдущих кусков.</summary>
    public static uint Append(uint crc, ReadOnlySpan<byte> data)
    {
        var t = Tables;
        uint c = ~crc;
        while (data.Length >= 8)
        {
            uint a = BinaryPrimitives.ReadUInt32LittleEndian(data) ^ c, b = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            c = t[7][a & 255] ^ t[6][(a >> 8) & 255] ^ t[5][(a >> 16) & 255] ^ t[4][a >> 24]
              ^ t[3][b & 255] ^ t[2][(b >> 8) & 255] ^ t[1][(b >> 16) & 255] ^ t[0][b >> 24];
            data = data[8..];
        }
        foreach (byte x in data) c = t[0][(c ^ x) & 255] ^ (c >> 8);
        return ~c;
    }
}
