using System.IO;

namespace WinStyler.Dock.Services;

/// <summary>
/// Помогает понять, что закреплённая иконка и открытое окно — одно и то же приложение.
/// </summary>
internal static class AppIdentity
{
    public const string AppsFolderPrefix = @"shell:AppsFolder\";

    /// <summary>
    /// Классические exe-шники, которые на Windows 11 на самом деле запускают Store-версию.
    /// </summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["notepad.exe"] = "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App",
        ["calc.exe"] = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App",
        ["mspaint.exe"] = "Microsoft.Paint_8wekyb3d8bbwe!App",
        ["wt.exe"] = "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App",
        ["snippingtool.exe"] = "Microsoft.ScreenSketch_8wekyb3d8bbwe!App",
    };

    private static readonly Dictionary<string, string?> ShortcutCache = new(StringComparer.OrdinalIgnoreCase);

    public static HashSet<string> KeysFor(string path)
    {
        var keys = new HashSet<string>();
        if (string.IsNullOrWhiteSpace(path)) return keys;

        if (path.StartsWith(AppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            keys.Add("aumid:" + path[AppsFolderPrefix.Length..].ToLowerInvariant());
            return keys;
        }

        string target = path;
        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            target = ResolveShortcut(path) ?? path;

        try
        {
            keys.Add("exe:" + Path.GetFullPath(target).ToLowerInvariant());
        }
        catch
        {
            keys.Add("exe:" + target.ToLowerInvariant());
        }

        if (Aliases.TryGetValue(Path.GetFileName(target), out var aumid))
            keys.Add("aumid:" + aumid.ToLowerInvariant());

        return keys;
    }

    /// <summary>Куда ведёт ярлык (.lnk).</summary>
    public static string? ResolveShortcut(string lnk)
    {
        if (ShortcutCache.TryGetValue(lnk, out var cached)) return cached;
        string? result = null;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type != null)
            {
                dynamic shell = Activator.CreateInstance(type)!;
                dynamic shortcut = shell.CreateShortcut(lnk);
                string t = shortcut.TargetPath;
                if (!string.IsNullOrWhiteSpace(t)) result = t;
            }
        }
        catch
        {
            // Не получилось — значит будем сравнивать по самому ярлыку.
        }
        ShortcutCache[lnk] = result;
        return result;
    }

    public static bool IsLaunchable(string file)
    {
        string ext = Path.GetExtension(file).ToLowerInvariant();
        return ext is ".exe" or ".lnk" or ".url" or ".appref-ms" || Directory.Exists(file);
    }
}
