using System.IO;

namespace WinStyler.Core.Settings;

public enum ThemeMode { Auto, Light, Dark }
public enum AccentColor { Blue, Purple, Pink, Red, Orange, Yellow, Green, Graphite }
public enum IconStyle { MacOS, Windows }
public enum IconTone { Auto, Light, Dark }
public enum DockPosition { Left, Bottom, Right }

/// <summary>
/// Все настройки WinStyler. Каждый модуль (Dock, строка меню, в будущем Проводник и т.д.)
/// хранит свой раздел. Файл: %APPDATA%\WinStyler\settings.json
/// </summary>
public sealed class AppSettings
{
    public int Version { get; set; } = 2;
    public AppearanceSettings Appearance { get; set; } = new();
    public DockSettings Dock { get; set; } = new();
    public MenuBarSettings MenuBar { get; set; } = new();
    public WindowsSettings Windows { get; set; } = new();
    public ExplorerSettings Explorer { get; set; } = new();
}

/// <summary>Общее оформление — применяется ко всем модулям.</summary>
public sealed class AppearanceSettings
{
    public ThemeMode Theme { get; set; } = ThemeMode.Auto;
    public AccentColor Accent { get; set; } = AccentColor.Blue;

    /// <summary>Размытие фона под панелями ("стекло").</summary>
    public bool Glass { get; set; } = true;

    /// <summary>0 — плотный фон, 1 — максимально прозрачный.</summary>
    public double Transparency { get; set; } = 0.5;

    public IconStyle IconStyle { get; set; } = IconStyle.MacOS;
    public IconTone IconTone { get; set; } = IconTone.Auto;
}

public sealed class DockEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string? Arguments { get; set; }
}

public sealed class DockSettings
{
    public double IconSize { get; set; } = 52;
    public double Magnification { get; set; } = 0.6;
    public double MagnifyRange { get; set; } = 3;
    public DockPosition Position { get; set; } = DockPosition.Bottom;
    public bool AutoHide { get; set; }
    /// <summary>Через сколько секунд после ухода курсора Dock прячется (при автоскрытии).</summary>
    public double AutoHideDelay { get; set; } = 1.0;
    public bool AnimateLaunch { get; set; } = true;
    public bool ShowIndicators { get; set; } = true;
    public bool ShowRunningApps { get; set; } = true;
    public bool ShowStartButton { get; set; } = true;
    public bool ShowTrash { get; set; } = true;
    public List<DockEntry> Items { get; set; } = new();

    /// <summary>Свои иконки: путь приложения (в нижнем регистре) → путь к картинке.</summary>
    public Dictionary<string, string> CustomIcons { get; set; } = new();
}

public sealed class MenuBarSettings
{
    public bool Enabled { get; set; } = true;
    public bool ShowAppName { get; set; } = true;
    public bool ShowClock { get; set; } = true;
    public bool ClockShowDate { get; set; } = true;
    public bool ClockShowWeekday { get; set; } = true;
    public bool ClockShowSeconds { get; set; }
    public bool ShowVolume { get; set; } = true;
    public bool ShowNetwork { get; set; } = true;
    public bool ShowBluetooth { get; set; } = true;
    public bool ShowBattery { get; set; } = true;
    public bool ShowKeyboardLayout { get; set; } = true;
    public bool ShowAppsPanel { get; set; } = true;
}

public sealed class WindowsSettings
{
    public bool ReplaceTaskbar { get; set; }

    // Служебное: чтобы вернуть панель задач как было, даже после аварийного завершения.
    public bool TaskbarHiddenByUs { get; set; }
    public bool OriginalTaskbarAutoHide { get; set; }
}

/// <summary>Заготовка под собственный Проводник.</summary>
public sealed class ExplorerSettings
{
    public bool Enabled { get; set; }
}

/// <summary>Набор приложений, которые кладём в Dock при первом запуске.</summary>
public static class DefaultApps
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

        AddFile("Проводник", Path.Combine(win, "explorer.exe"));
        AddFile("Microsoft Edge", Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"),
                                  Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"));
        AddFile("Google Chrome", Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"),
                                 Path.Combine(local, @"Google\Chrome\Application\chrome.exe"));
        AddFile("Firefox", Path.Combine(pf, @"Mozilla Firefox\firefox.exe"));

        if (File.Exists(Path.Combine(local, @"Microsoft\WindowsApps\wt.exe")))
            list.Add(new DockEntry { Name = "Терминал", Path = @"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App" });

        AddFile("Блокнот", Path.Combine(sys, "notepad.exe"));
        AddFile("Калькулятор", Path.Combine(sys, "calc.exe"));
        AddFile("Диспетчер задач", Path.Combine(sys, "taskmgr.exe"));
        list.Add(new DockEntry
        {
            Name = "Параметры",
            Path = @"shell:AppsFolder\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
        });
        return list;
    }
}
