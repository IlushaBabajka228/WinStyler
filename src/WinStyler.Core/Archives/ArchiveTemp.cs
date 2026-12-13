using System.IO;

namespace WinStyler.Core.Archives;

/// <summary>
/// Временные файлы: то, что открыли или перетащили прямо из архива. У каждой распаковки — своя папка
/// со случайным именем. Удаляем то, что старше суток: раньше файл может быть ещё открыт в программе.
/// </summary>
public static class ArchiveTemp
{
    private static readonly TimeSpan Keep = TimeSpan.FromHours(24);

    public static string Root { get; } = Path.Combine(Path.GetTempPath(), "WinStyler", "Archives");

    public static string NewFolder()
    {
        string dir = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _ = Task.Run(CleanUp);
        return dir;
    }

    public static bool Contains(string path) => path.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase);

    public static void CleanUp()
    {
        try
        {
            if (!Directory.Exists(Root)) return;
            foreach (var dir in new DirectoryInfo(Root).EnumerateDirectories())
                if (DateTime.UtcNow - dir.CreationTimeUtc > Keep) Delete(dir.FullName);
        }
        catch { /* в следующий раз */ }
    }

    public static void Delete(string dir)
    {
        if (!Contains(dir)) return;
        try
        {
            // Файлы для просмотра помечены «только чтение» — иначе Windows их не удалит.
            foreach (var f in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }
        catch { /* файл ещё открыт в программе */ }
    }
}
