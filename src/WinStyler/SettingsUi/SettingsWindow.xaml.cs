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
using WinStyler.Core.Localization;

namespace WinStyler.SettingsUi;

/// <summary>Окно настроек в стиле "Системных настроек" macOS.</summary>
public partial class SettingsWindow : Window
{
    /// <param name="Group">Id раздела, внутри которого пункт: такие видны, только пока раздел открыт.</param>
    private sealed record Page(string Id, string Glyph, string Color, string Title, Func<FrameworkElement> Build, string Group = "");

    private readonly List<Page> _pages;
    private static AppSettings S => SettingsStore.Current;
    private static void Changed() => SettingsStore.NotifyChanged();

    /// <param name="onlyOptimizer">Тестовый запуск (--optimizer-mock): только раздел оптимизатора.</param>
    public SettingsWindow(bool onlyOptimizer = false)
    {
        InitializeComponent();
        PlaceContent();
        Caption.StyleChanged += _ => PlaceContent();
        Caption.Loaded += (_, _) => PlaceContent();
        _pages = new()
        {
            new("appearance", "", "#8E8E93", L.T("Оформление"), AppearancePage),
            new("style", "\uE790", "#FF375F", L.T("Стиль"), () => new StylePage()),
            new("dock", "", "#0A84FF", "Dock", DockPage),
            new("menubar", "", "#5E5CE6", L.T("Строка меню"), MenuBarPage),
            new("taskbar", "", "#30B0C7", L.T("Панель задач"), TaskbarPage),
            new("explorer", "", "#FF9F0A", L.T("Проводник"), ExplorerPage),
            new("start", "\uE721", "#BF5AF2", L.T("Пуск и поиск"), StartPage),
            new("optimizer", "\uE945", "#34C759", "Windows Optimizer", () => new Optimizer.DashboardPage()),
            new("optimizer-apps", "\uE71D", "#FF9F0A", L.T("Приложения"), () => new Optimizer.AppsPage(), "optimizer"),
            new("optimizer-features", "\uE74C", "#5E5CE6", L.T("Компоненты"), () => new Optimizer.FeaturesPage(), "optimizer"),
            new("optimizer-services", "\uE9F5", "#8E8E93", L.T("Службы"), () => new Optimizer.ServicesPage(), "optimizer"),
            new("optimizer-startup", "\uE7E8", "#34C759", L.T("Автозагрузка"), () => new Optimizer.StartupPage(), "optimizer"),
            new("optimizer-junk", "\uE74D", "#30B0C7", L.T("Очистка"), () => new Optimizer.JunkPage(), "optimizer"),
            new("optimizer-light", "\uE945", "#FF9F0A", L.T("Лёгкий режим"), () => new Optimizer.LightPage(), "optimizer"),
            new("optimizer-advice", "\uEA80", "#BF5AF2", L.T("Рекомендации"), () => new Optimizer.AdvicePage(), "optimizer"),
            new("optimizer-restore", "\uE81C", "#0A84FF", L.T("История"), () => new Optimizer.RestorePage(), "optimizer"),
            new("language", "\uE774", "#34C759", L.T("Язык"), LanguagePage),
            new("about", "", "#8E8E93", L.T("О программе"), AboutPage),
        };
        if (onlyOptimizer) _pages.RemoveAll(p => p.Id != "optimizer" && p.Group != "optimizer");
        foreach (var p in _pages) Nav.Items.Add(NavItem(p));
        Nav.SelectedIndex = 0;

        SourceInitialized += (_, _) => ApplyFrame();
        SettingsStore.Changed += ApplyFrame;
        Closed += (_, _) =>
        {
            SettingsStore.Changed -= ApplyFrame;
            Optimizer.OptimizerHub.Reset();
        };
        Closing += (_, e) =>
        {
            // Посреди изменений Windows окно не закрываем: там видно ход, и там же кнопка «Остановить».
            if (Optimizer.OptimizerHub.Busy) e.Cancel = true;
        };
        // В развёрнутом виде WindowChrome вылезает за край экрана — компенсируем.
        StateChanged += (_, _) => Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
    }

    private (bool Dark, bool Glass)? _frame;

    private void ApplyFrame()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        // Любой клик по настройке вызывает Changed; повторная установка того же стекла
        // заставляет DWM перерисовать фон — боковая панель «мигала». Ставим только при смене.
        var key = (ThemeManager.IsDark, S.Appearance.Glass);
        if (_frame == key) return;
        _frame = key;
        Glass.PrepareTransparent(this);
        Glass.HideSystemCaptionButtons(hwnd);
        Glass.SetDarkFrame(hwnd, ThemeManager.IsDark);
        Glass.SetRoundCorners(hwnd, true);
        // Системное "стекло" Windows 11 (акрил) под боковой панелью.
        Glass.SetBackdrop(hwnd, S.Appearance.Glass ? 3 : 1);
    }

    /// <summary>Кнопки окна в стиле Windows стоят справа сверху — страница начинается под ними.</summary>
    private void PlaceContent() => PageHost.Margin = new Thickness(0, Caption.ReservedRight > 0 ? CaptionButtons.WindowsButtonHeight : 18, 0, 0);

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
        if (p.Group.Length > 0)
        {
            icon.Width = icon.Height = 18;
            icon.CornerRadius = new CornerRadius(5);
            ((TextBlock)icon.Child).FontSize = 10;
            sp.Margin = new Thickness(18, 0, 0, 0);
            sp.Visibility = Visibility.Collapsed;
        }
        System.Windows.Automation.AutomationProperties.SetName(sp, p.Title);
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
        if (i < 0) return;
        Nav.SelectedIndex = i;
        Nav.ScrollIntoView(Nav.Items[i]);
    }

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedIndex < 0) return;
        var selected = _pages[Nav.SelectedIndex];
        string group = selected.Group.Length > 0 ? selected.Group : selected.Id;
        for (int i = 0; i < _pages.Count; i++)
            if (_pages[i].Group.Length > 0) ((FrameworkElement)Nav.Items[i]).Visibility = _pages[i].Group == group ? Visibility.Visible : Visibility.Collapsed;
        var page = selected.Build();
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
        return new SettingsPage(L.T("Оформление"), Changed)
            .Card(c => c
                .Picker(L.T("Тема"), new[] { (L.T("Как в системе"), ThemeMode.Auto), (L.T("Светлая"), ThemeMode.Light), (L.T("Тёмная"), ThemeMode.Dark) },
                    () => a.Theme, v => a.Theme = v)
                .Accent(L.T("Акцентный цвет"), () => a.Accent, v => a.Accent = v))
            .Section(L.T("Стекло"))
            .Card(c => c
                .Toggle(L.T("Эффект стекла"), () => a.Glass, v => a.Glass = v,
                    L.T("Размытие того, что под Dock, строкой меню и всплывающими панелями — как в macOS"))
                .Slider(L.T("Прозрачность"), new[] { L.T("Меньше"), L.T("Больше") }, () => a.Transparency, v => a.Transparency = v))
            .Section(L.T("Иконки"))
            .Card(c => c
                .Picker(L.T("Стиль иконок"), new[] { (L.T("macOS (скруглённые плитки)"), IconStyle.MacOS), (L.T("Windows (как есть)"), IconStyle.Windows) },
                    () => a.IconStyle, v => a.IconStyle = v)
                .Picker(L.T("Оттенок иконок"), new[] { (L.T("Как тема"), IconTone.Auto), (L.T("Светлые"), IconTone.Light), (L.T("Тёмные"), IconTone.Dark) },
                    () => a.IconTone, v => a.IconTone = v,
                    L.T("Тёмные — как в macOS Sequoia: плитки становятся тёмными, а значки — цветными")))
            .Section(L.T("Окна"))
            .Card(c => c
                .Picker(L.T("Кнопки окон"), new[] { (L.T("Как в macOS — слева"), "mac"), (L.T("Как в Windows — справа"), "windows") },
                    () => a.WindowButtons, v => a.WindowButtons = v,
                    L.T("Закрыть, свернуть и развернуть в Проводнике, настройках и других окнах WinStyler")))
            .Build();
    }

    /// <summary>Ползунок «вдоль края» прилипает к центру — по центру Dock ставят чаще всего.</summary>
    private static double Snap(double v) => Math.Abs(v - 0.5) < 0.03 ? 0.5 : v;

    private static FrameworkElement DockPage()
    {
        var d = S.Dock;
        return new SettingsPage("Dock", Changed)
            .Card(c => c
                .Sliders(
                    (L.T("Размер"), new[] { L.T("Мелкий"), L.T("Крупный") }, () => (d.IconSize - 32) / 48.0, v => d.IconSize = Math.Round(32 + v * 48)),
                    (L.T("Увеличение"), new[] { L.T("Выкл."), L.T("Мелкое"), L.T("Крупное") }, () => d.Magnification, v => d.Magnification = v))
                .Picker(L.T("Положение на экране"), new[] { (L.T("Снизу"), DockPosition.Bottom), (L.T("Сверху"), DockPosition.Top), (L.T("Слева"), DockPosition.Left), (L.T("Справа"), DockPosition.Right) },
                    () => d.Position, v => d.Position = v)
                .CenteredSlider(L.T("Место вдоль края"), new[] { L.T("Левее / выше"), L.T("Правее / ниже") }, L.T("По центру"), () => d.AlongEdge, v => d.AlongEdge = Snap(v))
                .Slider(L.T("Отступ от края"), new[] { L.T("У края"), L.T("Через весь экран") }, () => d.FromEdge, v => d.FromEdge = v)
                .Toggle(L.T("Автоматически показывать и скрывать Dock"), () => d.AutoHide, v => d.AutoHide = v)
                .Picker(L.T("Задержка перед скрытием"),
                    new[] { (L.T("Сразу"), 0.0), (L.T("0,5 секунды"), 0.5), (L.T("1 секунда"), 1.0), (L.T("1,5 секунды"), 1.5), (L.T("2 секунды"), 2.0), (L.T("3 секунды"), 3.0), (L.T("5 секунд"), 5.0) },
                    () => d.AutoHideDelay, v => d.AutoHideDelay = v,
                    L.T("Сколько Dock ждёт после того, как курсор ушёл, прежде чем спрятаться"))
                .Toggle(L.T("Показывать Dock в полноэкранных программах"), () => d.RevealInFullscreen, v => d.RevealInFullscreen = v,
                    L.T("В играх и видео на весь экран Dock спрятан и появляется по клавише Win"))
                .Toggle(L.T("В полноэкранных программах выезжать от края экрана"), () => d.EdgeRevealInFullscreen, v => d.EdgeRevealInFullscreen = v,
                    L.T("Dock и строка меню выезжают, если довести курсор до края. В играх мешает: при обзоре мышью курсор упирается в край"))
                .Toggle(L.T("Миниатюры окон"), () => d.WindowPicker, v => d.WindowPicker = v,
                    L.T("Если у программы открыто несколько окон, клик по иконке покажет их превью — выберите нужное"))
                .Toggle(L.T("Анимировать открытие программ"), () => d.AnimateLaunch, v => d.AnimateLaunch = v)
                .Toggle(L.T("Показывать индикаторы открытых программ"), () => d.ShowIndicators, v => d.ShowIndicators = v)
                .Toggle(L.T("Показывать открытые незакреплённые программы"), () => d.ShowRunningApps, v => d.ShowRunningApps = v))
            .Section(L.T("Значки"))
            .Card(c => c
                .Toggle(L.T("Кнопка «Пуск»"), () => d.ShowStartButton, v => d.ShowStartButton = v)
                .Toggle(L.T("Корзина"), () => d.ShowTrash, v => d.ShowTrash = v, L.T("Выключите, чтобы убрать Корзину из Dock")))
            .Hint(L.T("Перетаскивайте иконки, чтобы поменять порядок. Открытая программа, поставленная среди закреплённых, закрепится на этом месте. Утащите иконку из Dock в сторону от края — она открепится. Бросьте файл или ярлык на Dock — он закрепится. Правый клик по иконке — меню."))
            .Build();
    }

    private static FrameworkElement MenuBarPage()
    {
        var m = S.MenuBar;
        bool busy = Modules.Actions.HotkeyService.Failed.Contains(m.RevealHotkey);
        var hotkey = HotkeyBox.Create(m.RevealHotkey, 150, v =>
        {
            if (v.Length == 0) return;   // пустое сочетание не сохраняем — строку иначе не вызвать
            m.RevealHotkey = v;
            Changed();
        });
        return new SettingsPage(L.T("Строка меню"), Changed)
            .Card(c => c
                .Toggle(L.T("Показывать строку меню"), () => m.Enabled, v => m.Enabled = v)
                .Picker(L.T("Положение на экране"), new[] { (L.T("Сверху"), DockPosition.Top), (L.T("Снизу"), DockPosition.Bottom), (L.T("Слева"), DockPosition.Left), (L.T("Справа"), DockPosition.Right) },
                    () => m.Position, v => m.Position = v,
                    L.T("Слева и справа значки встают столбиком, длинные надписи — вдоль строки"))
                .Toggle(L.T("Автоматически скрывать строку меню"), () => m.AutoHide, v => m.AutoHide = v,
                    L.T("Строка меню прячется и выезжает, когда она нужна"))
                .Picker(L.T("Спрятанная строка выезжает"), new[]
                    {
                        (L.T("У края экрана"), "hover"),
                        (L.T("По сочетанию клавиш"), "hotkey"),
                        (L.T("И так, и так"), "both"),
                    }, () => m.RevealMode, v => m.RevealMode = v,
                    L.T("У края — когда курсор касается края экрана, где стоит строка. По сочетанию — строка остаётся, пока его не нажмут снова"))
                .Row(L.T("Сочетание клавиш"), hotkey,
                    busy ? L.T("Это сочетание уже занято другой программой — выберите другое") : L.T("Нажмите на поле и затем нужные клавиши"))
                .Toggle(L.T("Название активной программы"), () => m.ShowAppName, v => m.ShowAppName = v))
            .Section(L.T("Часы"))
            .Card(c => c
                .Toggle(L.T("Показывать часы"), () => m.ShowClock, v => m.ShowClock = v)
                .Picker(L.T("Формат времени"), new[] { (L.T("24 часа (13:05)"), false), (L.T("12 часов (1:05 PM)"), true) },
                    () => m.Clock12h, v => m.Clock12h = v)
                .Toggle(L.T("День недели"), () => m.ClockShowWeekday, v => m.ClockShowWeekday = v)
                .Toggle(L.T("Дата"), () => m.ClockShowDate, v => m.ClockShowDate = v)
                .Toggle(L.T("Секунды"), () => m.ClockShowSeconds, v => m.ClockShowSeconds = v))
            .Section(L.T("Значки справа"))
            .Card(c => c
                .Toggle(L.T("Запущенные программы"), () => m.ShowAppsPanel, v => m.ShowAppsPanel = v, L.T("Список открытых и фоновых программ с кнопкой «Завершить»"))
                .Toggle(L.T("Раскладка клавиатуры"), () => m.ShowKeyboardLayout, v => m.ShowKeyboardLayout = v)
                .Toggle("Bluetooth", () => m.ShowBluetooth, v => m.ShowBluetooth = v)
                .Toggle(L.T("Сеть (Wi-Fi / Ethernet)"), () => m.ShowNetwork, v => m.ShowNetwork = v)
                .Toggle(L.T("Звук"), () => m.ShowVolume, v => m.ShowVolume = v)
                .Toggle(L.T("Аккумулятор"), () => m.ShowBattery, v => m.ShowBattery = v, L.T("Только на ноутбуках")))
            .Section(L.T("Виджеты"))
            .Card(c => c
                .Toggle(L.T("Сейчас играет"), () => m.WidgetNowPlaying, v => m.WidgetNowPlaying = v, L.T("Трек из Spotify, браузера, плеера"))
                .Toggle(L.T("Кнопки управления музыкой"), () => m.NowPlayingButtons, v => m.NowPlayingButtons = v, L.T("Назад, пауза и вперёд — прямо в строке меню"))
                .Toggle(L.T("Обложка трека"), () => m.NowPlayingCover, v => m.NowPlayingCover = v)
                .Toggle(L.T("Загрузка процессора"), () => m.WidgetCpu, v => m.WidgetCpu = v)
                .Toggle(L.T("Занятая память"), () => m.WidgetRam, v => m.WidgetRam = v)
                .Toggle(L.T("Скорость сети"), () => m.WidgetNetSpeed, v => m.WidgetNetSpeed = v)
                .Toggle(L.T("Свободно на диске C:"), () => m.WidgetDisk, v => m.WidgetDisk = v))
            .Section(L.T("Свои кнопки и бинды"))
            .Custom(new ActionsList())
            .Hint(L.T("Кнопка появится в строке меню слева от виджетов. Горячая клавиша работает в любой программе, даже если строка меню выключена."))
            .Build();
    }

    private static FrameworkElement TaskbarPage()
    {
        var w = S.Windows;
        return new SettingsPage(L.T("Панель задач"), Changed)
            .Card(c => c
                .Toggle(L.T("Заменить панель задач Windows на Dock"), () => w.ReplaceTaskbar, v => w.ReplaceTaskbar = v,
                    L.T("Стандартная панель прячется. При выходе из WinStyler она вернётся как была."))
                .Toggle(L.T("Запускать WinStyler при входе в Windows"), AutoStart.IsEnabled, AutoStart.Set))
            .Build();
    }

    private static FrameworkElement ExplorerPage()
    {
        var x = S.Explorer;
        return new SettingsPage(L.T("Проводник"), Changed)
            .Card(c => c
                .Button(L.T("Проводник в стиле Finder"), L.T("Открыть"), () => Modules.Finder.Finder.Open(),
                    L.T("Боковая панель, три вида (значки, список, колонки), быстрый просмотр по пробелу"))
                .Toggle(L.T("Открывать из Dock вместо Проводника Windows"), () => x.ReplaceInDock, v => x.ReplaceInDock = v,
                    L.T("Иконка «Проводник» и закреплённые папки в Dock откроются здесь. Проводник Windows — в меню иконки."))
                .Toggle(L.T("Win+E открывает этот Проводник"), () => x.ReplaceWinE, v => x.ReplaceWinE = v,
                    L.T("Вместо Проводника Windows. В окнах, запущенных от администратора, откроется Проводник Windows"))
                .Toggle(L.T("Открывать здесь папки из других программ"), () => x.ReplaceSystemWindows, v => x.ReplaceSystemWindows = v,
                    L.T("«Показать в папке» в браузере, CapCut, торрент-клиенте и т.п. откроет этот Проводник. Панель управления и системные места — как раньше"))
                .Button(L.T("Очистка диска"), L.T("Открыть"), () => Modules.Cleaner.CleanerWindow.ShowSingle(),
                    L.T("Временные файлы, кэш браузеров и программ, отчёты об ошибках")))
            .Section(L.T("Вид"))
            .Card(c => c
                .Picker(L.T("Вид по умолчанию"), new[] { (L.T("Значки"), FinderView.Icons), (L.T("Список"), FinderView.List), (L.T("Колонки"), FinderView.Columns) },
                    () => x.View, v => x.View = v)
                .Picker(L.T("Новое окно открывает"), new[] { (L.T("Домашнюю папку"), "home"), (L.T("Рабочий стол"), "desktop"), (L.T("Загрузки"), "downloads"), (L.T("Документы"), "documents"), (L.T("Этот компьютер"), "computer") },
                    () => x.StartFolder, v => x.StartFolder = v)
                .Toggle(L.T("Показывать расширения файлов"), () => x.ShowExtensions, v => x.ShowExtensions = v)
                .Toggle(L.T("Показывать скрытые файлы"), () => x.ShowHidden, v => x.ShowHidden = v)
                .Toggle(L.T("Папки — в начале списка"), () => x.FoldersFirst, v => x.FoldersFirst = v))
            .Hint(L.T("Пробел — быстрый просмотр. Enter — открыть, F2 — переименовать, Delete — в корзину. ") +
                  L.T("Ctrl+1/2/3 — вид, Ctrl+F — поиск, Ctrl+L — перейти к папке, Ctrl+Shift+N — новая папка, ") +
                  L.T("Alt+← / Alt+→ — назад и вперёд, Ctrl+Shift+. — скрытые файлы. Папку можно перетащить в боковую панель."))
            .Build();
    }

    private static FrameworkElement StartPage()
    {
        var st = S.Start;
        (string, string)[] keys = { ("Alt+Space", "Alt+Space"), ("Ctrl+Space", "Ctrl+Space"), ("Ctrl+Alt+Space", "Ctrl+Alt+Space"), ("Ctrl+Shift+Space", "Ctrl+Shift+Space") };
        (string, string)[] engines = { ("Google", "google"), (L.T("Яндекс"), "yandex"), ("Bing", "bing"), ("DuckDuckGo", "duckduckgo") };
        bool busy = Modules.Actions.HotkeyService.Failed.Contains(st.SpotlightHotkey);
        return new SettingsPage(L.T("Пуск и поиск"), Changed)
            .Card(c => c
                .Toggle(L.T("Клавиша Windows открывает «Пуск» WinStyler"), () => st.ReplaceStartMenu, v => st.ReplaceStartMenu = v,
                    L.T("Сочетания вроде Win+E, Win+D и Win+Shift+S работают как обычно"))
                .Toggle(L.T("Ctrl+Esc тоже открывает «Пуск»"), () => st.CtrlEsc, v => st.CtrlEsc = v)
                .Picker(L.T("Вид"), new[] { (L.T("Окно над Dock"), "menu"), (L.T("Во весь экран"), "full") }, () => st.Layout, v => st.Layout = v,
                    L.T("Переключить можно и кнопкой внизу «Пуска»"))
                .Slider(L.T("Прозрачность"), new[] { L.T("Плотнее"), L.T("Прозрачнее") }, () => st.Transparency, v => st.Transparency = v)
                .Toggle(L.T("Виджеты на главной"), () => st.ShowWidgets, v => st.ShowWidgets = v,
                    L.T("Загрузка процессора и памяти, быстрые действия, группы программ"))
                .Toggle(L.T("Показывать недавние файлы"), () => st.ShowRecent, v => st.ShowRecent = v)
                .Button(L.T("Группы программ"), L.T("Разложить заново"), () => { st.Groups = null; Changed(); },
                    L.T("Группы собираются сами по типу программ. Перетащите программу на группу во вкладке «Группы», чтобы добавить"))
                .Button(L.T("Закреплённые программы"), L.T("Сбросить"), () => { st.Pinned = null; Changed(); },
                    L.T("Вернуть подборку по умолчанию. Закрепить или открепить — правый клик по программе в «Пуске»")))
            .Section(L.T("Поиск"))
            .Card(c => c
                .Toggle(L.T("Поиск по сочетанию клавиш"), () => st.SpotlightEnabled, v => st.SpotlightEnabled = v)
                .Picker(L.T("Сочетание"), keys, () => st.SpotlightHotkey, v => st.SpotlightHotkey = v,
                    busy ? L.T("Это сочетание уже занято другой программой — выберите другое") : null)
                .Toggle(L.T("Искать файлы и папки"), () => st.SearchFiles, v => st.SearchFiles = v,
                    L.T("Через индекс поиска Windows — быстро, но только в проиндексированных папках"))
                .Picker(L.T("Поиск в интернете"), engines, () => st.WebEngine, v => st.WebEngine = v))
            .Hint(L.T("В поиске: ↑ ↓ — выбрать, Enter — открыть, Ctrl+Enter — показать в папке, Ctrl+C — скопировать. ") +
                  L.T("Можно считать: 2+2*3, 15% от суммы — 1500*15%. Если забыли сменить раскладку — найдётся и так."))
            .Section(L.T("Вид поиска"))
            .Card(c => c
                .Picker(L.T("Углы"), new[]
                    {
                        (L.T("Прямые"), "none"),
                        (L.T("Чуть скруглённые"), "small"),
                        (L.T("Как у окон Windows"), "normal"),
                        (L.T("Сильно скруглённые"), "large"),
                        (L.T("Капсула"), "pill"),
                    }, () => st.SpotlightCorners, v => st.SpotlightCorners = v,
                    L.T("Сильное скругление и капсула рисуются без тени Windows"))
                .Picker(L.T("Рамка"), new[]
                    {
                        (L.T("Тонкая"), "system"),
                        (L.T("Цветная"), "accent"),
                        (L.T("Без рамки"), "none"),
                    }, () => st.SpotlightBorder, v => st.SpotlightBorder = v)
                .Slider(L.T("Прозрачность"), new[] { L.T("Плотнее"), L.T("Прозрачнее") }, () => st.SpotlightTransparency, v => st.SpotlightTransparency = v)
                .Button(L.T("Посмотреть, как выглядит"), L.T("Открыть поиск"), Modules.Launcher.Launcher.ToggleSpotlight))
            .Build();
    }

    private static FrameworkElement LanguagePage()
    {
        var a = S.Appearance;
        string systemName = L.Languages.First(l => l.Code == L.SystemLanguage).Name;
        var options = new List<(string, string)> { (L.F("Как в системе ({0})", systemName), "auto") };
        options.AddRange(L.Languages.Select(l => (l.Name, l.Code)));
        return new SettingsPage(L.T("Язык"), Changed)
            .Card(c => c
                .Picker(L.T("Язык интерфейса"), options.ToArray(), () => a.Language is "ru" or "en" ? a.Language : "auto", v =>
                {
                    a.Language = v;
                    if (L.Resolve(v) == L.Language) return;
                    Application.Current.Dispatcher.BeginInvoke(() =>
                    {
                        var owner = Application.Current.Windows.OfType<SettingsWindow>().FirstOrDefault();
                        if (MacDialog.Confirm(owner, L.T("Перезапустить WinStyler?"),
                                L.T("Язык поменяется после перезапуска. Dock и строка меню на секунду пропадут."),
                                L.T("Перезапустить"), cancel: L.T("Позже")))
                            App.Restart();
                    });
                }, L.T("«Как в системе» — русский для русской Windows, для остальных — английский")))
            .Build();
    }

    private static FrameworkElement AboutPage()
    {
        var v = Assembly.GetEntryAssembly()?.GetName().Version;
        return new SettingsPage(L.T("О программе"), Changed)
            .Card(c => c
                .Info(L.T("Версия"), v == null ? "—" : $"{v.Major}.{v.Minor}.{v.Build}")
                .Info(L.T("Файл настроек"), SettingsStore.FilePath)
                .Button(L.T("Папка настроек"), L.T("Открыть"), () => ShellActions.Open(SettingsStore.Dir))
                .Button(L.T("Выйти из WinStyler"), L.T("Выйти"), Shell.Exit, L.T("Dock и строка меню закроются, панель задач Windows вернётся")))
            .Build();
    }
}
