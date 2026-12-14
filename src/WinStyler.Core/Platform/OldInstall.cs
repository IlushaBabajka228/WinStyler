using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using WinStyler.Core.Optimizer;

namespace WinStyler.Core.Platform;

/// <summary>
/// Переход со старой установки (до v0.12 WinStyler ставился в папку пользователя) на Program Files.
/// Старую копию удаляем, только когда новая на месте и проверена, и с правами самого пользователя: её файлы мог изменить кто угодно,
/// поэтому запускать их с правами администратора нельзя. Настройки лежат отдельно (%APPDATA%\WinStyler) и остаются.
/// Прервали посередине — при следующем запуске повторим.
/// </summary>
public static class OldInstall
{
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F1C2B7A-4E3D-4B8E-9C1A-57A0D3E2B9F4}_is1";

    public enum Result { Nothing, Removed, Postponed, Failed }

    /// <summary>Есть ли старая копия у этого пользователя. Чтение одного ключа — можно при каждом запуске.</summary>
    public static bool Exists(string key = UninstallKey)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key);
        return k != null;
    }

    /// <summary>Убрать старую копию, если новая (из этой папки) защищена и цела.</summary>
    public static Result Migrate()
    {
        if (!Exists()) return Result.Nothing;
        if (InstallGuard.Check(AppContext.BaseDirectory) is { } why) return Log(Result.Postponed, "new copy is not protected: " + why);
        if (AdminClient.WhyUnavailable() != null) return Log(Result.Postponed, "new copy is not complete");
        // Установщик запустили «от имени администратора» — оставим до обычного запуска программы.
        if (ProcessIdentity.IsElevatedByUac) return Log(Result.Postponed, "elevated process");

        bool autostart = AutoStart.IsEnabled();
        string? dir = OldFolder(UninstallKey);
        var r = Remove(UninstallKey, TimeSpan.FromSeconds(60));
        // Старый деинсталлятор убирает и автозапуск — возвращаем, уже с новым путём.
        if (autostart) AutoStart.Set(true);
        return Log(r, "old copy " + dir);

        static Result Log(Result r, string text)
        {
            SecurityLog.Write(r is Result.Failed ? SecurityLog.Event.OperationFailed : SecurityLog.Event.Installed, $"Migration to Program Files: {r}; {SecurityLog.Clean(text)}");
            return r;
        }
    }

    private static string? OldFolder(string key)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key);
        return k?.GetValue("InstallLocation") is string { Length: > 0 } d && Path.IsPathFullyQualified(d) ? Path.GetFullPath(d).TrimEnd('\\') : null;
    }

    /// <summary>Запустить старый деинсталлятор и дождаться, пока запись о программе исчезнет.</summary>
    internal static Result Remove(string key, TimeSpan wait)
    {
        string? dir = OldFolder(key);
        if (dir == null) return Result.Failed;
        if (!Directory.Exists(dir))
        {
            // Папку уже удалили руками, осталась одна запись.
            Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
            return Result.Removed;
        }
        string command;
        using (var k = Registry.CurrentUser.OpenSubKey(key)) command = k?.GetValue("UninstallString") as string ?? "";
        string file = CommandRunner.Split(command).File;
        // Только деинсталлятор из самой старой папки: запись в реестре могла показывать на что угодно.
        if (!Path.IsPathFullyQualified(file) || !string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)), dir, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(file).StartsWith("unins", StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) return Result.Failed;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file)
            {
                UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory, ArgumentList = { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" },
            });
            // Деинсталлятор работает из своей копии во временной папке, поэтому ждём не процесс, а исчезновения записи.
            for (var sw = Stopwatch.StartNew(); sw.Elapsed < wait; Thread.Sleep(200)) if (!Exists(key)) return Result.Removed;
        }
        catch (System.ComponentModel.Win32Exception) { /* файл повреждён или запуск запрещён */ }
        return Result.Failed;
    }
}
