using System.IO;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Settings;

public enum ThemeMode { Auto, Light, Dark }
public enum AccentColor { Blue, Purple, Pink, Red, Orange, Yellow, Green, Graphite }
public enum IconStyle { MacOS, Windows }
public enum IconTone { Auto, Light, Dark }
public enum DockPosition { Left, Bottom, Right, Top }

/// <summary>Чем залит фон панели (Dock, строки меню, Проводника).</summary>
public enum SurfaceMode { Default, Glass, Solid, Gradient, Image, Wallpaper, Transparent }
public enum BorderMode { Default, None, Accent, Custom }
public enum TextMode { Auto, Light, Dark, Custom }

/// <summary>Оформление одной панели: фон, картинка, рамка.</summary>
public sealed class SurfaceStyle
{
    public SurfaceMode Mode { get; set; } = SurfaceMode.Default;
    public string Color1 { get; set; } = "#1E2A4A";
    public string Color2 { get; set; } = "#6A3FA0";
    public double GradientAngle { get; set; } = 135;
    /// <summary>Насколько плотный цвет/градиент (меньше — сквозь него видно стекло).</summary>
    public double Opacity { get; set; } = 0.85;
    /// <summary>Режим "Прозрачный": 0 — плотная подложка, 1 — совсем прозрачная (без размытия).</summary>
    public double Transparency { get; set; } = 0.75;

    public string? ImagePath { get; set; }
    /// <summary>Видимость картинки 0..1.</summary>
    public double ImageOpacity { get; set; } = 0.8;
    /// <summary>Размытие картинки 0..1.</summary>
    public double ImageBlur { get; set; } = 0.25;
    /// <summary>Слой цвета темы поверх картинки — для читаемости текста, 0..1.</summary>
    public double Tint { get; set; } = 0.35;

    public BorderMode Border { get; set; } = BorderMode.Default;
    public string BorderColor { get; set; } = "#FFFFFF";
    public double BorderWidth { get; set; } = 1;
    /// <summary>Мягкое цветное свечение вокруг (Dock).</summary>
    public bool Glow { get; set; }
    /// <summary>Скругление углов 0..1 (Dock), -1 — как по умолчанию.</summary>
    public double Corner { get; set; } = -1;

    // ----- Текст -----
    public TextMode TextMode { get; set; } = TextMode.Auto;
    public string TextColor { get; set; } = "#FFFFFF";
    /// <summary>Шрифт (пусто — как в системе).</summary>
    public string FontFamily { get; set; } = "";
    /// <summary>Размер текста относительно обычного (1 — как есть).</summary>
    public double FontScale { get; set; } = 1;
    /// <summary>Normal, Medium, SemiBold, Bold.</summary>
    public string FontWeight { get; set; } = "Normal";

    public SurfaceStyle Clone() => (SurfaceStyle)MemberwiseClone();
}

/// <summary>Что делает своя кнопка / горячая клавиша.</summary>
public sealed class CustomAction
{
    public string Title { get; set; } = "";
    /// <summary>Текст или эмодзи на кнопке в строке меню.</summary>
    public string Label { get; set; } = "";
    /// <summary>Файл, программа, папка, ссылка или команда.</summary>
    public string Target { get; set; } = "";
    public string? Arguments { get; set; }
    /// <summary>Горячая клавиша, например "Ctrl+Alt+T" (пусто — нет).</summary>
    public string Hotkey { get; set; } = "";
    public bool ShowInMenuBar { get; set; } = true;
}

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
    public StartSettings Start { get; set; } = new();
    public OptimizerSettings Optimizer { get; set; } = new();
}

/// <summary>Windows Optimizer. Сама история изменений — в optimizer-history.json.</summary>
public sealed class OptimizerSettings
{
    /// <summary>Рекомендации, которые попросили больше не показывать.</summary>
    public List<string> Dismissed { get; set; } = new();
}

/// <summary>Общее оформление — применяется ко всем модулям.</summary>
public sealed class AppearanceSettings
{
    /// <summary>Язык интерфейса: "auto" — как в Windows, "ru", "en".</summary>
    public string Language { get; set; } = "auto";

    public ThemeMode Theme { get; set; } = ThemeMode.Auto;
    public AccentColor Accent { get; set; } = AccentColor.Blue;

    /// <summary>Размытие фона под панелями ("стекло").</summary>
    public bool Glass { get; set; } = true;

    /// <summary>0 — плотный фон, 1 — максимально прозрачный.</summary>
    public double Transparency { get; set; } = 0.5;

    public IconStyle IconStyle { get; set; } = IconStyle.MacOS;
    public IconTone IconTone { get; set; } = IconTone.Auto;
    /// <summary>Кнопки окон WinStyler: mac — цветные кружки слева, windows — как в Windows, справа.</summary>
    public string WindowButtons { get; set; } = "mac";
}

/// <summary>Своё меню «Пуск» и поиск в стиле Spotlight.</summary>
public sealed class StartSettings
{
    /// <summary>Клавиша Windows открывает меню WinStyler вместо «Пуска» Windows.</summary>
    public bool ReplaceStartMenu { get; set; } = true;

    /// <summary>Ctrl+Esc тоже открывает наше меню.</summary>
    public bool CtrlEsc { get; set; } = true;

    public bool ShowRecent { get; set; } = true;

    /// <summary>"menu" — окно над Dock, "full" — на весь экран (как Launchpad).</summary>
    public string Layout { get; set; } = "menu";

    /// <summary>Прозрачность фона «Пуска»: 0 — плотный, 1 — почти прозрачный.</summary>
    public double Transparency { get; set; } = 0.3;

    /// <summary>Виджеты на главной: система, быстрые действия, группы.</summary>
    public bool ShowWidgets { get; set; } = true;

    /// <summary>Группы программ (папки «Игры», «Работа»…). null — собираем сами по типу программ.</summary>
    public List<StartGroup>? Groups { get; set; }

    /// <summary>Закреплённые программы (идентификаторы из shell:AppsFolder). null — подобрать самим.</summary>
    public List<string>? Pinned { get; set; }

    public bool SpotlightEnabled { get; set; } = true;
    public string SpotlightHotkey { get; set; } = "Alt+Space";
    /// <summary>Углы окна поиска: none — прямые, small — чуть скруглённые, normal — как у окон Windows, large — сильно, pill — капсула.</summary>
    public string SpotlightCorners { get; set; } = "normal";
    /// <summary>Рамка окна поиска: system — тонкая как у окон, none — без рамки, accent — цветная.</summary>
    public string SpotlightBorder { get; set; } = "system";
    /// <summary>Прозрачность окна поиска: 0 — плотное, 1 — почти прозрачное (по умолчанию — как раньше, полупрозрачное стекло).</summary>
    public double SpotlightTransparency { get; set; } = 0.35;

    /// <summary>Искать файлы через индекс Windows.</summary>
    public bool SearchFiles { get; set; } = true;

    /// <summary>google, yandex, bing, duckduckgo.</summary>
    public string WebEngine { get; set; } = "google";

    /// <summary>Сколько раз запускали программу из «Пуска» и поиска — частые выше в результатах.</summary>
    public Dictionary<string, int> Launches { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Группа программ в «Пуске».</summary>
public sealed class StartGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#0A84FF";
    /// <summary>Идентификаторы программ (как в shell:AppsFolder или путь к exe).</summary>
    public List<string> Apps { get; set; } = new();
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
    /// <summary>Где Dock стоит вдоль своего края: 0 — в начале (слева / сверху), 0,5 — по центру, 1 — в конце.</summary>
    public double AlongEdge { get; set; } = 0.5;
    /// <summary>Насколько Dock отодвинут от края: 0 — у самого края, 1 — у противоположного края экрана.</summary>
    public double FromEdge { get; set; }
    public bool AutoHide { get; set; }
    /// <summary>Через сколько секунд после ухода курсора Dock прячется (при автоскрытии).</summary>
    public double AutoHideDelay { get; set; } = 1.0;
    public bool AnimateLaunch { get; set; } = true;
    public bool ShowIndicators { get; set; } = true;
    public bool ShowRunningApps { get; set; } = true;
    public bool ShowStartButton { get; set; } = true;
    public bool ShowTrash { get; set; } = true;
    /// <summary>В полноэкранных программах Dock прячется, но выезжает, если довести курсор до края экрана.</summary>
    public bool RevealInFullscreen { get; set; } = true;
    /// <summary>
    /// В полноэкранных программах Dock и строка меню выезжают от края экрана.
    /// Выключено — только по клавише Win (в играх курсор при обзоре мышью упирается в край).
    /// </summary>
    public bool EdgeRevealInFullscreen { get; set; }
    /// <summary>Клик по программе с несколькими окнами показывает их миниатюры (иначе — переключает по очереди).</summary>
    public bool WindowPicker { get; set; } = true;
    public List<DockEntry> Items { get; set; } = new();

    /// <summary>Свои иконки: путь приложения (в нижнем регистре) → путь к картинке.</summary>
    public Dictionary<string, string> CustomIcons { get; set; } = new();

    public SurfaceStyle Style { get; set; } = new();
}

public sealed class MenuBarSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>Строка меню спрятана и выезжает, когда курсор касается верхнего края экрана.</summary>
    public bool AutoHide { get; set; }
    /// <summary>Как выезжает спрятанная строка: hover — от верхнего края, hotkey — по сочетанию клавиш, both — и так, и так.</summary>
    public string RevealMode { get; set; } = "hover";
    /// <summary>Сочетание, которое показывает и прячет строку меню (при автоскрытии).</summary>
    public string RevealHotkey { get; set; } = "Ctrl+Alt+B";
    /// <summary>У какого края экрана строка меню (по умолчанию — сверху, как в macOS).</summary>
    public DockPosition Position { get; set; } = DockPosition.Top;
    /// <summary>Часы в 12-часовом формате (1:05 PM) вместо 24-часового (13:05).</summary>
    public bool Clock12h { get; set; }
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

    // ----- Виджеты -----
    public bool WidgetNowPlaying { get; set; } = true;
    /// <summary>Кнопки «назад / пауза / вперёд» прямо в строке меню.</summary>
    public bool NowPlayingButtons { get; set; } = true;
    /// <summary>Обложка трека (из Spotify, браузера, плеера).</summary>
    public bool NowPlayingCover { get; set; } = true;
    public bool WidgetCpu { get; set; }
    public bool WidgetRam { get; set; }
    public bool WidgetNetSpeed { get; set; }
    public bool WidgetDisk { get; set; }

    /// <summary>Свои кнопки и горячие клавиши.</summary>
    public List<CustomAction> Actions { get; set; } = new();

    public SurfaceStyle Style { get; set; } = new();
}

public sealed class WindowsSettings
{
    public bool ReplaceTaskbar { get; set; }

    // Служебное: чтобы вернуть панель задач как было, даже после аварийного завершения.
    public bool TaskbarHiddenByUs { get; set; }
    public bool OriginalTaskbarAutoHide { get; set; }
}

/// <summary>Свой Проводник в стиле Finder.</summary>
public sealed class ExplorerSettings
{
    /// <summary>Устарело (заготовка из ранних версий), не используется.</summary>
    public bool Enabled { get; set; }

    /// <summary>Иконка "Проводник" в Dock открывает Проводник WinStyler вместо стандартного.</summary>
    public bool ReplaceInDock { get; set; } = true;

    /// <summary>Win+E открывает Проводник WinStyler вместо Проводника Windows.</summary>
    public bool ReplaceWinE { get; set; } = true;

    /// <summary>Окна Проводника Windows, которые открывают другие программы («Показать в папке»), открываются здесь.</summary>
    public bool ReplaceSystemWindows { get; set; } = true;

    public FinderView View { get; set; } = FinderView.Icons;
    public double IconSize { get; set; } = 64;
    public FinderSort SortBy { get; set; } = FinderSort.Name;
    public bool SortDescending { get; set; }
    public bool FoldersFirst { get; set; } = true;
    public bool ShowExtensions { get; set; } = true;
    public bool ShowHidden { get; set; }

    /// <summary>С какой папки открывается новое окно: home, desktop, downloads, documents, computer.</summary>
    public string StartFolder { get; set; } = "home";

    public double SidebarWidth { get; set; } = 200;
    public double ColName { get; set; } = 300;
    public double ColDate { get; set; } = 170;
    public double ColSize { get; set; } = 90;
    public double ColKind { get; set; } = 170;

    /// <summary>Папки, которые пользователь добавил в "Избранное".</summary>
    public List<string> Favorites { get; set; } = new();

    /// <summary>Стандартные папки, которые пользователь убрал из "Избранного".</summary>
    public List<string> HiddenFavorites { get; set; } = new();

    /// <summary>Панель сведений справа (Ctrl+Shift+P).</summary>
    public bool ShowInfoPane { get; set; }
    public double InfoPaneWidth { get; set; } = 270;

    /// <summary>Считать размеры папок в виде "Список" (Проводник Windows так не умеет).</summary>
    public bool FolderSizes { get; set; } = true;

    /// <summary>Свёрнутые разделы боковой панели.</summary>
    public List<string> CollapsedSections { get; set; } = new();

    /// <summary>Положение и размер окна (null — по умолчанию).</summary>
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 1080;
    public double WindowHeight { get; set; } = 680;
    public bool WindowMaximized { get; set; }

    public SurfaceStyle Style { get; set; } = new();
}

public enum FinderView { Icons, List, Columns }
public enum FinderSort { Name, Modified, Size, Kind }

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

        AddFile(L.T("Проводник"), Path.Combine(win, "explorer.exe"));
        AddFile("Microsoft Edge", Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"),
                                  Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"));
        AddFile("Google Chrome", Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"),
                                 Path.Combine(local, @"Google\Chrome\Application\chrome.exe"));
        AddFile("Firefox", Path.Combine(pf, @"Mozilla Firefox\firefox.exe"));

        if (File.Exists(Path.Combine(local, @"Microsoft\WindowsApps\wt.exe")))
            list.Add(new DockEntry { Name = L.T("Терминал"), Path = @"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App" });

        AddFile(L.T("Блокнот"), Path.Combine(sys, "notepad.exe"));
        AddFile(L.T("Калькулятор"), Path.Combine(sys, "calc.exe"));
        AddFile(L.T("Диспетчер задач"), Path.Combine(sys, "taskmgr.exe"));
        list.Add(new DockEntry
        {
            Name = L.T("Параметры"),
            Path = @"shell:AppsFolder\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
        });
        return list;
    }
}
