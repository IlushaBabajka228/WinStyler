using System.IO;
using WinStyler.Core.Localization;
using WinStyler.Core.Settings;

namespace WinStyler.Core.Archives;

/// <summary>Ошибка работы с архивом; текст уже понятен пользователю — его можно показывать как есть.</summary>
public class ArchiveException : IOException
{
    public ArchiveException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Для чтения нужен пароль (он ещё не введён).</summary>
public sealed class ArchivePasswordException : ArchiveException
{
    public ArchivePasswordException() : base(L.T("Архив защищён паролем.")) { }
}

/// <summary>Перевод ошибок Windows и .NET на человеческий язык + технические подробности в журнал.</summary>
public static class ArchiveErrors
{
    private const int DiskFull = unchecked((int)0x80070070), HandleDiskFull = unchecked((int)0x80070027);
    private const int SharingViolation = unchecked((int)0x80070020), LockViolation = unchecked((int)0x80070021);

    public static bool IsDiskFull(Exception ex) => ex is IOException && ex.HResult is DiskFull or HandleDiskFull;

    /// <summary>Понятный текст ошибки (без стека вызовов).</summary>
    public static string Describe(Exception ex) => ex switch
    {
        ArchiveException => ex.Message,
        _ when IsDiskFull(ex) => L.T("На диске не хватает места."),
        _ when ex.HResult is SharingViolation or LockViolation => L.T("Файл занят другой программой. Закройте её и попробуйте снова."),
        UnauthorizedAccessException => L.T("Нет доступа: Windows не разрешает записать или прочитать этот файл."),
        FileNotFoundException or DirectoryNotFoundException => L.T("Файл не найден — возможно, его переместили или удалили."),
        InvalidDataException or EndOfStreamException => L.T("Архив повреждён или скачан не полностью."),
        PathTooLongException => L.T("Слишком длинный путь к файлу."),
        DllNotFoundException or EntryPointNotFoundException => L.T("Эта версия Windows не умеет открывать такие архивы."),
        _ => ex.Message,
    };

    /// <summary>Куда писать подробности: %APPDATA%\WinStyler\errors.log, туда же пишет App при сбоях. Тесты подставляют свой файл.</summary>
    public static string LogFile { get; set; } = Path.Combine(SettingsStore.Dir, "errors.log");

    public static void Log(string what, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
            File.AppendAllText(LogFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {what}: {ex}\n\n");
        }
        catch { /* ignore */ }
    }
}

/// <summary>Ход операции: рабочий поток пишет, окно читает по таймеру (событий нет — не забиваем поток интерфейса).</summary>
public sealed class ArchiveProgress
{
    private long _done;
    private volatile string _current = "";

    /// <summary>Всего байт; 0 — неизвестно.</summary>
    public long Total { get; set; }
    public long Done => Interlocked.Read(ref _done);
    public string Current { get => _current; set => _current = value; }
    public void Add(long bytes) => Interlocked.Add(ref _done, bytes);
    public void Reset(long total)
    {
        Interlocked.Exchange(ref _done, 0);
        Total = total;
    }
}
