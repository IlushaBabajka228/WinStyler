using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WinStyler.Dock.Models;

public sealed class DockEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string? Arguments { get; set; }
}

/// <summary>Настройки дока. Хранятся в %APPDATA%\WinStyler\dock.json</summary>
public sealed class DockSettings
{
    /// <summary>Обычный размер иконки.</summary>
    public double IconSize { get; set; } = 52;

    /// <summary>Размер иконки прямо под курсором.</summary>
    public double MaxIconSize { get; set; } = 96;

    /// <summary>На сколько иконок в каждую сторону расходится "волна" увеличения.</summary>
    public double MagnifyRange { get; set; } = 3;

    public List<DockEntry> Items { get; set; } = new();

    private static readonly string Dir = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinStyler");

    public static string FilePath => System.IO.Path.Combine(Dir, "dock.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // чтобы кириллица была читаемой
    };

    public static DockSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<DockSettings>(File.ReadAllText(FilePath), JsonOptions);
                if (s != null) return s;
            }
        }
        catch
        {
            // Битый файл — начнём с настроек по умолчанию.
        }

        var defaults = new DockSettings { Items = DefaultApps.Detect() };
        defaults.Save();
        return defaults;
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
    }
}

/// <summary>Набор приложений, которые кладём в док при первом запуске.</summary>
internal static class DefaultApps
{
    public static List<DockEntry> Detect()
    {
        var list = new List<DockEntry>();
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string sys = Environment.SystemDirectory;
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        void AddFile(string name, params string[] candidates)
        {
            var found = candidates.FirstOrDefault(File.Exists);
            if (found != null) list.Add(new DockEntry { Name = name, Path = found });
        }

        AddFile("Проводник", System.IO.Path.Combine(win, "explorer.exe"));
        AddFile("Microsoft Edge", System.IO.Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"),
                                  System.IO.Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"));
        AddFile("Google Chrome", System.IO.Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"),
                                 System.IO.Path.Combine(local, @"Google\Chrome\Application\chrome.exe"));
        AddFile("Firefox", System.IO.Path.Combine(pf, @"Mozilla Firefox\firefox.exe"));

        if (File.Exists(System.IO.Path.Combine(local, @"Microsoft\WindowsApps\wt.exe")))
            list.Add(new DockEntry { Name = "Терминал", Path = @"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App" });

        AddFile("Блокнот", System.IO.Path.Combine(sys, "notepad.exe"));
        AddFile("Калькулятор", System.IO.Path.Combine(sys, "calc.exe"));
        AddFile("Диспетчер задач", System.IO.Path.Combine(sys, "taskmgr.exe"));
        list.Add(new DockEntry
        {
            Name = "Параметры",
            Path = @"shell:AppsFolder\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
        });
        return list;
    }
}
