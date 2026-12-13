using System.IO;
using System.Runtime.InteropServices;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Archives;

/// <summary>
/// 7z, RAR и TAR — только чтение, через libarchive, который встроен в Windows (archiveint.dll, на нём работает tar.exe).
/// 7z и RAR понимает Windows 11; в старых Windows 10 — только TAR, тогда пользователь увидит понятную ошибку.
/// Библиотека умеет идти лишь от начала к концу, поэтому нужные файлы собираем за один проход.
/// </summary>
internal static unsafe class LibArchive
{
    private const string Dll = "archiveint.dll";
    private const int Ok = 0, Eof = 1, Warn = -20;

    public static ArchiveIndex ReadIndex(string file, (long Length, DateTime) stamp, CancellationToken ct)
    {
        if (stamp.Length == 0) throw new ArchiveException(L.T("Файл архива пустой (0 байт)."));
        var entries = new List<ArchiveEntry>();
        Walk(file, ct, (a, e, i) =>
        {
            int type = archive_entry_filetype(e);
            bool folder = type == 0x4000;
            entries.Add(new ArchiveEntry
            {
                Index = i, RawName = NameOf(e), IsFolder = folder,
                Size = folder ? 0 : Math.Max(0, archive_entry_size(e)),
                Modified = TimeOf(e), Encrypted = archive_entry_is_encrypted(e) != 0,
                // Всё, что не файл и не папка (ссылки, устройства), не распаковываем.
                IsLink = !folder && type != 0x8000 || archive_entry_hardlink_w(e) != null,
            });
            return true;
        });
        string format = file.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) ? "7z"
            : file.EndsWith(".rar", StringComparison.OrdinalIgnoreCase) ? "RAR" : "TAR";
        return new ArchiveIndex(file, format, entries, stamp);
    }

    public static void Read(string file, IReadOnlyCollection<int> wanted, CancellationToken ct, Action<int, Func<Stream>> sink)
    {
        var set = wanted.ToHashSet();
        int left = set.Count;
        if (left == 0) return;
        Walk(file, ct, (a, e, i) =>
        {
            if (!set.Contains(i)) return true;
            bool encrypted = archive_entry_is_encrypted(e) != 0;
            long size = archive_entry_size_is_set(e) != 0 ? archive_entry_size(e) : -1;
            sink(i, () =>
            {
                if (encrypted) throw Encrypted();
                var data = new DataStream(a);
                return size >= 0 ? new CheckedStream(data, size, null) : data;
            });
            return --left > 0;
        });
    }

    private delegate bool Visitor(IntPtr archive, IntPtr entry, int index);

    private static void Walk(string file, CancellationToken ct, Visitor visit)
    {
        using (File.OpenRead(file)) { } // «занят» и «нет доступа» — обычными ошибками .NET, а не текстом libarchive
        IntPtr a = archive_read_new();
        if (a == IntPtr.Zero) throw new OutOfMemoryException();
        try
        {
            // Только нужные форматы. «filter_all» нельзя: он включает сжатия, ради которых libarchive запускает чужие программы.
            archive_read_support_filter_gzip(a);
            archive_read_support_filter_bzip2(a);
            archive_read_support_filter_xz(a);
            Optional(() => archive_read_support_filter_zstd(a));
            archive_read_support_format_tar(a);
            Optional(() => archive_read_support_format_7zip(a));
            Optional(() => archive_read_support_format_rar(a));
            Optional(() => archive_read_support_format_rar5(a));
            archive_read_set_options(a, "hdrcharset=UTF-8"); // имена в tar — почти всегда UTF-8
            if (archive_read_open_filename_w(a, file, 1 << 17) < Warn) throw Failure(a);
            for (int i = 0; ; i++)
            {
                ct.ThrowIfCancellationRequested();
                int r = archive_read_next_header(a, out IntPtr e);
                if (r == Eof) return;
                if (r < Warn) throw Failure(a);
                if (!visit(a, e, i)) return;
            }
        }
        finally
        {
            archive_read_free(a);
        }
    }

    /// <summary>В старых Windows части форматов нет — остальные при этом должны работать.</summary>
    private static void Optional(Func<int> enable)
    {
        try { enable(); }
        catch (EntryPointNotFoundException) { }
    }

    private static ArchiveException Encrypted() => new(L.T("Архив с паролем: такие файлы открываются только из ZIP."));

    private static ArchiveException Failure(IntPtr a)
    {
        string text = Marshal.PtrToStringUTF8(archive_error_string(a)) ?? "";
        if (text.Contains("ncrypt", StringComparison.Ordinal)) return Encrypted();
        if (text.Contains("Unrecognized", StringComparison.OrdinalIgnoreCase)) return new(L.T("Формат архива не распознан: файл повреждён или эта версия Windows его не поддерживает."));
        if (text.Contains("nsupported", StringComparison.Ordinal)) return new(L.T("Этот архив сжат способом, который не поддерживается."));
        return new(L.T("Архив повреждён или скачан не полностью."), new InvalidDataException(text));
    }

    private static string NameOf(IntPtr e)
    {
        char* w = archive_entry_pathname_w(e);
        if (w != null) return new string(w);
        return Marshal.PtrToStringUTF8(archive_entry_pathname_utf8(e)) ?? Marshal.PtrToStringUTF8(archive_entry_pathname(e)) ?? "_";
    }

    private static DateTime TimeOf(IntPtr e)
    {
        if (archive_entry_mtime_is_set(e) == 0) return default;
        try { return DateTimeOffset.FromUnixTimeSeconds(archive_entry_mtime(e)).LocalDateTime; }
        catch (ArgumentOutOfRangeException) { return default; }
    }

    /// <summary>Данные текущей записи.</summary>
    private sealed class DataStream(IntPtr archive) : ForwardStream
    {
        public override int Read(Span<byte> buffer)
        {
            fixed (byte* p = buffer)
            {
                nint n = archive_read_data(archive, p, (nuint)buffer.Length);
                if (n < 0) throw Failure(archive);
                return (int)n;
            }
        }
    }

    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern IntPtr archive_read_new();
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int archive_read_free(IntPtr a);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int archive_read_support_filter_gzip(IntPtr a);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int archive_read_support_filter_bzip2(IntPtr a);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int archive_read_support_filter_xz(IntPtr a);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int archive_read_support_filter_zstd(IntPtr a);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int archive_read_support_format_tar(IntPtr a);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int archive_read_support_format_7zip(IntPtr a);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int archive_read_support_format_rar(IntPtr a);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int archive_read_support_format_rar5(IntPtr a);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int archive_read_set_options(IntPtr a, [MarshalAs(UnmanagedType.LPStr)] string options);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int archive_read_open_filename_w(IntPtr a, [MarshalAs(UnmanagedType.LPWStr)] string file, nuint block);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int archive_read_next_header(IntPtr a, out IntPtr entry);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint archive_read_data(IntPtr a, byte* buffer, nuint size);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern IntPtr archive_error_string(IntPtr a);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern char* archive_entry_pathname_w(IntPtr e);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern IntPtr archive_entry_pathname_utf8(IntPtr e);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern IntPtr archive_entry_pathname(IntPtr e);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern char* archive_entry_hardlink_w(IntPtr e);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern ushort archive_entry_filetype(IntPtr e);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern long archive_entry_size(IntPtr e);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int archive_entry_size_is_set(IntPtr e);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern long archive_entry_mtime(IntPtr e);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int archive_entry_mtime_is_set(IntPtr e);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int archive_entry_is_encrypted(IntPtr e);
}
