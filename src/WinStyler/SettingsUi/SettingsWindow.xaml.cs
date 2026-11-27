using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WinStyler.Core.Controls;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;

namespace WinStyler.SettingsUi;

/// <summary>Окно настроек в стиле "Системных настроек" macOS.</summary>
public partial class SettingsWindow : Window
{
    private sealed record Page(string Id, string Glyph, string Color, string Title, Func<FrameworkElement> Build);

    private readonly List<Page> _pages;
    private static AppSettings S => SettingsStore.Current;
    private static void Changed() => SettingsStore.NotifyChanged();

    public SettingsWindow()
    {
        InitializeComponent();
        _pages = new()
        {
            new("appearance", "", "#8E8E93", "Оформление", AppearancePage),
            new("style", "\uE790", "#FF375F", "Стиль", () => new StylePage()),
            new("dock", "", "#0A84FF", "Dock", DockPage),
            new("menubar", "", "#5E5CE6", "Строка меню", MenuBarPage),
            new("taskbar", "", "#30B0C7", "Панель задач", TaskbarPage),
            new("explorer", "", "#FF9F0A", "Проводник", ExplorerPage),
            new("about", "", "#8E8E93", "О программе", AboutPage),
        };
        foreach (var p in _pages) Nav.Items.Add(NavItem(p));
        Nav.SelectedIndex = 0;

        SourceInitialized += (_, _) => ApplyFrame();
        SettingsStore.Changed += ApplyFrame;
        Closed += (_, _) => SettingsStore.Changed -= ApplyFrame;
        // В развёрнутом виде WindowChrome вылезает за край экрана — компенсируем.
        StateChanged += (_, _) => Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
    }

    private void ApplyFrame()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        Glass.PrepareTransparent(this);
        Glass.SetDarkFrame(hwnd, ThemeManager.IsDark);
        Glass.SetRoundCorners(hwnd, true);
        // Системное "стекло" Windows 11 (акрил) под боковой панелью.
        Glass.SetBackdrop(hwnd, S.Appearance.Glass ? 3 : 1);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private static FrameworkElement NavItem(Page p)
    {
        var icon = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(ThemeManager.Hex(p.Color)),
            Margin = new Thickness(0, 0, 10, 0),
            Child = new TextBlock
            {
                Text = p.Glyph, FontSize = 12, Foreground = Brushes.White,
                FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Tag = p.Id };
        sp.Children.Add(icon);
        // Пункт лежит в Nav.Items напрямую, поэтому его логический родитель — сам ListBox,
        // и цвет по наследству шёл бы от него, а не от строки. Берём цвет строки явно:
        // тогда у выбранного пункта текст белый на акцентном фоне в любой теме.
        var title = new TextBlock { Text = p.Title, VerticalAlignment = VerticalAlignment.Center };
        title.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(Control.Foreground))
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(ListBoxItem), 1),
        });
        sp.Children.Add(title);
        return sp;
    }

    public void Navigate(string id)
    {
        int i = _pages.FindIndex(p => p.Id == id);
        if (i >= 0) Nav.SelectedIndex = i;
    }

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedIndex < 0) return;
        var page = _pages[Nav.SelectedIndex].Build();
        page.Opacity = 0;
        page.RenderTransform = new TranslateTransform(0, 8);
        PageHost.Content = page;

        var d = TimeSpan.FromMilliseconds(220);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
        page.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, d) { EasingFunction = ease });
    }

    // =====================================================================
    //  Страницы
    // =====================================================================

    private static FrameworkElement AppearancePage()
    {
        var a = S.Appearance;
        return new SettingsPage("Оформление", Changed)
            .Card(c => c
                .Picker("Тема", new[] { ("Как в системе", ThemeMode.Auto), ("Светлая", ThemeMode.Light), ("Тёмная", ThemeMode.Dark) },
                    () => a.Theme, v => a.Theme = v)
                .Accent("Акцентный цвет", () => a.Accent, v => a.Accent = v))
            .Section("Стекло")
            .Card(c => c
                .Toggle("Эффект стекла", () => a.Glass, v => a.Glass = v,
                    "Размытие того, что под Dock, строкой меню и всплывающими панелями — как в macOS")
                .Slider("Прозрачность", new[] { "Меньше", "Больше" }, () => a.Transparency, v => a.Transparency = v))
            .Section("Иконки")
            .Card(c => c
                .Picker("Стиль иконок", new[] { ("macOS (скруглённые плитки)", IconStyle.MacOS), ("Windows (как есть)", IconStyle.Windows) },
                    () => a.IconStyle, v => a.IconStyle = v)
                .Picker("Оттенок иконок", new[] { ("Как тема", IconTone.Auto), ("Светлые", IconTone.Light), ("Тёмные", IconTone.Dark) },
                    () => a.IconTone, v => a.IconTone = v,
                    "Тёмные — как в macOS Sequoia: плитки становятся тёмными, а значки — цветными"))
            .Build();
    }

    private static FrameworkElement DockPage()
    {
        var d = S.Dock;
        return new SettingsPage("Dock", Changed)
            .Card(c => c
                .Sliders(
                    ("Размер", new[] { "Мелкий", "Крупный" }, () => (d.IconSize - 32) / 48.0, v => d.IconSize = Math.Round(32 + v * 48)),
                    ("Увеличение", new[] { "Выкл.", "Мелкое", "Крупное" }, () => d.Magnification, v => d.Magnification = v))
                .Picker("Положение на экране", new[] { ("Слева", DockPosition.Left), ("Снизу", DockPosition.Bottom), ("Справа", DockPosition.Right) },
                    () => d.Position, v => d.Position = v)
                .Toggle("Автоматически показывать и скрывать Dock", () => d.AutoHide, v => d.AutoHide = v)
                .Picker("Задержка перед скрытием",
                    new[] { ("Сразу", 0.0), ("0,5 секунды", 0.5), ("1 секунда", 1.0), ("1,5 секунды", 1.5), ("2 секунды", 2.0), ("3 секунды", 3.0), ("5 секунд", 5.0) },
                    () => d.AutoHideDelay, v => d.AutoHideDelay = v,
                    "Сколько Dock ждёт после того, как курсор ушёл, прежде чем спрятаться")
                .Toggle("Анимировать открытие программ", () => d.AnimateLaunch, v => d.AnimateLaunch = v)
                .Toggle("Показывать индикаторы открытых программ", () => d.ShowIndicators, v => d.ShowIndicators = v)
                .Toggle("Показывать открытые незакреплённые программы", () => d.ShowRunningApps, v => d.ShowRunningApps = v))
            .Section("Значки")
            .Card(c => c
                .Toggle("Кнопка «Пуск»", () => d.ShowStartButton, v => d.ShowStartButton = v)
                .Toggle("Корзина", () => d.ShowTrash, v => d.ShowTrash = v))
            .Hint("Перетаскивайте иконки, чтобы поменять порядок. Открытая программа, поставленная среди закреплённых, закрепится на этом месте. Утащите иконку вверх из Dock — она открепится. Бросьте файл или ярлык на Dock — он закрепится. Правый клик по иконке — меню.")
            .Build();
    }

    private static FrameworkElement MenuBarPage()
    {
        var m = S.MenuBar;
        return new SettingsPage("Строка меню", Changed)
            .Card(c => c
                .Toggle("Показывать строку меню вверху экрана", () => m.Enabled, v => m.Enabled = v)
                .Toggle("Название активной программы", () => m.ShowAppName, v => m.ShowAppName = v))
            .Section("Часы")
            .Card(c => c
                .Toggle("Показывать часы", () => m.ShowClock, v => m.ShowClock = v)
                .Toggle("День недели", () => m.ClockShowWeekday, v => m.ClockShowWeekday = v)
                .Toggle("Дата", () => m.ClockShowDate, v => m.ClockShowDate = v)
                .Toggle("Секунды", () => m.ClockShowSeconds, v => m.ClockShowSeconds = v))
            .Section("Значки справа")
            .Card(c => c
                .Toggle("Запущенные программы", () => m.ShowAppsPanel, v => m.ShowAppsPanel = v, "Список открытых и фоновых программ с кнопкой «Завершить»")
                .Toggle("Раскладка клавиатуры", () => m.ShowKeyboardLayout, v => m.ShowKeyboardLayout = v)
                .Toggle("Bluetooth", () => m.ShowBluetooth, v => m.ShowBluetooth = v)
                .Toggle("Сеть (Wi-Fi / Ethernet)", () => m.ShowNetwork, v => m.ShowNetwork = v)
                .Toggle("Звук", () => m.ShowVolume, v => m.ShowVolume = v)
                .Toggle("Аккумулятор", () => m.ShowBattery, v => m.ShowBattery = v, "Только на ноутбуках"))
            .Section("Виджеты")
            .Card(c => c
                .Toggle("Сейчас играет", () => m.WidgetNowPlaying, v => m.WidgetNowPlaying = v, "Трек из Spotify, браузера, плеера — клик открывает управление")
                .Toggle("Загрузка процессора", () => m.WidgetCpu, v => m.WidgetCpu = v)
                .Toggle("Занятая память", () => m.WidgetRam, v => m.WidgetRam = v)
                .Toggle("Скорость сети", () => m.WidgetNetSpeed, v => m.WidgetNetSpeed = v)
                .Toggle("Свободно на диске C:", () => m.WidgetDisk, v => m.WidgetDisk = v))
            .Section("Свои кнопки и бинды")
            .Custom(new ActionsList())
            .Hint("Кнопка появится в строке меню слева от виджетов. Горячая клавиша работает в любой программе, даже если строка меню выключена.")
            .Build();
    }

    private static FrameworkElement TaskbarPage()
    {
        var w = S.Windows;
        return new SettingsPage("Панель задач", Changed)
            .Card(c => c
                .Toggle("Заменить панель задач Windows на Dock", () => w.ReplaceTaskbar, v => w.ReplaceTaskbar = v,
                    "Стандартная панель прячется. При выходе из WinStyler она вернётся как была.")
                .Toggle("Запускать WinStyler при входе в Windows", AutoStart.IsEnabled, AutoStart.Set))
            .Build();
    }

    private static FrameworkElement ExplorerPage()
    {
        var x = S.Explorer;
        return new SettingsPage("Проводник", Changed)
            .Card(c => c
                .Button("Проводник в стиле Finder", "Открыть", () => Modules.Finder.Finder.Open(),
                    "Боковая панель, три вида (значки, список, колонки), быстрый просмотр по пробелу")
                .Toggle("Открывать из Dock вместо Проводника Windows", () => x.ReplaceInDock, v => x.ReplaceInDock = v,
                    "Иконка «Проводник» и закреплённые папки в Dock откроются здесь. Проводник Windows — в меню иконки."))
            .Section("Вид")
            .Card(c => c
                .Picker("Вид по умолчанию", new[] { ("Значки", FinderView.Icons), ("Список", FinderView.List), ("Колонки", FinderView.Columns) },
                    () => x.View, v => x.View = v)
                .Picker("Новое окно открывает", new[] { ("Домашнюю папку", "home"), ("Рабочий стол", "desktop"), ("Загрузки", "downloads"), ("Документы", "documents"), ("Этот компьютер", "computer") },
                    () => x.StartFolder, v => x.StartFolder = v)
                .Toggle("Показывать расширения файлов", () => x.ShowExtensions, v => x.ShowExtensions = v)
                .Toggle("Показывать скрытые файлы", () => x.ShowHidden, v => x.ShowHidden = v)
                .Toggle("Папки — в начале списка", () => x.FoldersFirst, v => x.FoldersFirst = v))
            .Hint("Пробел — быстрый просмотр. Enter — открыть, F2 — переименовать, Delete — в корзину. " +
                  "Ctrl+1/2/3 — вид, Ctrl+F — поиск, Ctrl+L — перейти к папке, Ctrl+Shift+N — новая папка, " +
                  "Alt+← / Alt+→ — назад и вперёд, Ctrl+Shift+. — скрытые файлы. Папку можно перетащить в боковую панель.")
            .Build();
    }

    private static FrameworkElement AboutPage()
    {
        var v = Assembly.GetEntryAssembly()?.GetName().Version;
        return new SettingsPage("О программе", Changed)
            .Card(c => c
                .Info("Версия", v == null ? "—" : $"{v.Major}.{v.Minor}.{v.Build}")
                .Info("Файл настроек", SettingsStore.FilePath)
                .Button("Папка настроек", "Открыть", () => ShellActions.Open(SettingsStore.Dir))
                .Button("Выйти из WinStyler", "Выйти", Shell.Exit, "Dock и строка меню закроются, панель задач Windows вернётся"))
            .Build();
    }
}
