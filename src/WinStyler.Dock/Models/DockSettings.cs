using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinStyler.Dock.Models;

public enum DockPosition { Left, Bottom, Right }
public enum IconStyle { MacOS, Windows }
public enum DockTheme { Dark, Light }

public sealed class DockEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string? Arguments { get; set; }
}

/// <summary>Настройки дока. Хранятся в %APPDATA%\WinStyler\dock.json</summary>
public sealed class DockSettings
{
    /// <summary>Обычный размер иконки, 32..96.</summary>
    public double IconSize { get; set; } = 52;

    /// <summary>Сила увеличения под курсором, 0 (выкл.) .. 1 (большое).</summary>
    public double Magnification { get; set; } = 0.6;

    /// <summary>На сколько иконок в каждую сторону расходится "волна" увеличения.</summary>
    public double MagnifyRange { get; set; } = 3;

    public DockPosition Position { get; set; } = DockPosition.Bottom;
    public DockTheme Theme { get; set; } = DockTheme.Dark;
    public IconStyle IconStyle { get; set; } = IconStyle.MacOS;

    public bool AutoHide { get; set; }
    public bool AnimateLaunch { get; set; } = true;
    public bool ShowIndicators { get; set; } = true;
    public bool ShowRunningApps { get; set; } = true;
    public bool ShowStartButton { get; set; } = true;
    public bool ShowTrash { get; set; } = true;
    public bool ReplaceTaskbar { get; set; }

    /// <summary>Закреплённые приложения в порядке отображения.</summary>
    public List<DockEntry> Items { get; set; } = new();

    /// <summary>Свои иконки: путь приложения (в нижнем регистре) → путь к картинке.</summary>
    public Dictionary<string, string> CustomIcons { get; set; } = new();

    // Служебное: чтобы вернуть панель задач как было, даже после аварийного завершения.
    public bool TaskbarHiddenByUs { get; set; }
    public bool OriginalTaskbarAutoHide { get; set; }

    public static readonly string Dir = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinStyler");

    public static string FilePath => System.IO.Path.Combine(Dir, "dock.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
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
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // Не критично: попробуем в следующий раз.
        }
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
