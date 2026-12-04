using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WinStyler.Core.Controls;
using WinStyler.Core.Localization;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;
using WinStyler.Modules.Finder;

namespace WinStyler.Modules.Launcher;

/// <summary>
/// Свой «Пуск». Два вида: окно над Dock или во весь экран (как Launchpad), прозрачность фона настраивается.
/// Вкладки: «Главная» (закреплённые, виджеты, недавние, папки), «Группы» (папки программ — «Игры», «Работа»…,
/// собираются сами, можно менять и перетаскивать программы) и «Все программы» по алфавиту.
/// </summary>
public sealed class StartMenuWindow : LauncherWindow
{
    private const double MenuWidth = 780, MenuHeight = 700;
    private const string DragFormat = "WinStyler.Pinned";

    private enum Tab { Home, Groups, All }

    private readonly TextBox _box;
    private readonly TextBlock _placeholder;
    private readonly ContentControl _page = new() { Focusable = false };
    private readonly ResultsView _results = new();
    private readonly SearchSession _session;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Grid _outer = new() { Background = Brushes.Transparent };
    private readonly DockPanel _frame = new();
    private readonly Border _search;
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Border _footer;
    private TextBlock? _time, _date, _greeting;
    private Tab _tab = Tab.Home;
    private string? _openGroup;      // id открытой группы на вкладке «Группы»
    private bool _full;

    // Виджет «Система»
    private (Border Fill, TextBlock Text)? _cpu, _ram, _disk;
    private long _idle0, _total0;

    private static StartSettings S => SettingsStore.Current.Start;

    private int Columns => _full ? 9 : 6;
    private double TileIcon => _full ? 64 : 50;

    public StartMenuWindow()
    {
        Title = "WinStyler Start";
        Width = MenuWidth;
        Height = MenuHeight;
        Chrome.CornerRadius = new CornerRadius(16);

        // ----- Поиск -----
        _box = new TextBox
        {
            FontSize = 15,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            VerticalContentAlignment = VerticalAlignment.Center,
            Template = SpotlightWindow.BareTemplate(),
        };
        _box.SetResourceReference(ForegroundProperty, "Glass.Text");
        _box.SetResourceReference(TextBox.CaretBrushProperty, "Glass.Text");
        _box.SetResourceReference(TextBox.SelectionBrushProperty, "Theme.Accent");
        _placeholder = Ui.Text(L.T("Поиск программ, файлов и настроек"), 15, null, "Glass.SubText");
        _placeholder.IsHitTestVisible = false;
        _placeholder.VerticalAlignment = VerticalAlignment.Center;

        var field = new Grid();
        field.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        field.ColumnDefinitions.Add(new ColumnDefinition());
        var lens = Ui.Glyph("\uE721", 15);
        lens.SetResourceReference(TextBlock.ForegroundProperty, "Glass.SubText");
        lens.Margin = new Thickness(14, 1, 10, 0);
        field.Children.Add(lens);
        var texts = new Grid();
        texts.Children.Add(_placeholder);
        texts.Children.Add(_box);
        Grid.SetColumn(texts, 1);
        field.Children.Add(texts);

        _search = new Border { Height = 42, CornerRadius = new CornerRadius(12), Child = field, Margin = new Thickness(24, 22, 24, 10) };
        _search.SetResourceReference(Border.BackgroundProperty, "Glass.Control");
        _search.MouseLeftButtonDown += (_, _) => _box.Focus();

        _footer = Footer();

        DockPanel.SetDock(_search, Dock.Top);
        DockPanel.SetDock(_tabs, Dock.Top);
        DockPanel.SetDock(_footer, Dock.Bottom);
        _frame.Children.Add(_search);
        _frame.Children.Add(_tabs);
        _frame.Children.Add(_footer);
        _frame.Children.Add(_page);
        _outer.Children.Add(_frame);
        Body.Content = _outer;

        // Во весь экран: клик по пустому месту вокруг — закрыть (как в Launchpad).
        // Клик попадает в фон: сам контейнер, область прокрутки или пустую панель — не в плитку, карточку или текст.
        _outer.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (!_full || _dragStart != null) return;
            bool empty = e.OriginalSource is ScrollViewer or ScrollContentPresenter or Panel
                         && !(e.OriginalSource is Panel p && p.IsDescendantOf(_tabs));
            if (empty && e.OriginalSource is not TextBox) Dismiss();
        }), true);
        // Начатый на плитке клик сбрасываем, если кнопку отпустили не на ней.
        PreviewMouseLeftButtonDown += (_, _) => _dragStart = null;

        _results.Margin = new Thickness(16, 6, 16, 6);
        _session = new SearchSession(_results);
        _box.TextChanged += (_, _) => OnQuery();
        _box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && _box.SelectionLength > 0) return;
            if (_box.Text.Length > 0 && _results.HandleKey(e)) e.Handled = true;
            // Ctrl+Tab — следующая вкладка
            if (_box.Text.Length == 0 && e.Key == Key.Tab && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                SwitchTab((Tab)(((int)_tab + (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 2 : 1)) % 3));
                e.Handled = true;
            }
        };
        _results.Chosen += (r, reveal) =>
        {
            if (reveal && r.RevealPath != null) RunAfterDismiss(() => Launcher.Reveal(r.RevealPath));
            else if (r.Kind == ResultKind.Calc) { r.Open(); Dismiss(); }
            else RunAfterDismiss(r.Open);
        };

        _clock.Tick += (_, _) => { UpdateClock(); UpdateStats(); };
        // Первый замер процессора — чтобы при открытии уже было с чем сравнить.
        if (GetSystemTimes(out _idle0, out long k0, out long u0)) _total0 = k0 + u0;
        Action onApps = () => Dispatcher.BeginInvoke(() => { if (IsVisible && _box.Text.Length == 0) ShowPage(); });
        AppCatalog.Updated += onApps;
        Closed += (_, _) => AppCatalog.Updated -= onApps;
    }

    // ---------- Показ ----------

    protected override void OnPresent()
    {
        AppCatalog.RefreshAsync();
        _box.Clear();
        _tab = Tab.Home;
        _openGroup = null;
        ApplyMode();
        ShowPage();
        _clock.Start();
    }

    protected override void OnDismissed()
    {
        _clock.Stop();
        _session.Cancel();
    }

    protected override bool OnEscape()
    {
        if (_box.Text.Length > 0) { _box.Clear(); return false; }
        if (_openGroup != null) { _openGroup = null; ShowPage(); return false; }
        if (_tab != Tab.Home) { SwitchTab(Tab.Home); return false; }
        return true;
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _box.Focus();
        Keyboard.Focus(_box);
    }

    protected override double SlideFrom => _full ? 24 : 10;

    /// <summary>Вид (окно или весь экран) и прозрачность — перечитываем при каждом открытии.</summary>
    private void ApplyMode()
    {
        _full = S.Layout == "full";
        // Без «Эффектов прозрачности» Windows за скруглением 16 px было бы чёрное — скругляем как сама Windows (8 px).
        Chrome.CornerRadius = new CornerRadius(_full ? 0 : Glass.SystemTransparency ? 16 : Glass.SystemRoundsCorners ? Glass.SystemCornerRadius : 0);
        _frame.MaxWidth = _full ? 1240 : double.PositiveInfinity;
        _frame.Margin = _full ? new Thickness(40, 36, 40, 28) : new Thickness(0);
        _frame.HorizontalAlignment = HorizontalAlignment.Stretch;
        _search.MaxWidth = _full ? 620 : double.PositiveInfinity;
        _search.Height = _full ? 46 : 42;

        // Фон: цвет темы с выбранной прозрачностью.
        var key = SettingsStore.Current.Appearance.Glass ? "Glass.FlyoutTint" : "Theme.WindowBg";
        var c = (TryFindResource(key) as SolidColorBrush)?.Color ?? Color.FromRgb(0x1E, 0x1E, 0x20);
        // «Эффекты прозрачности» Windows выключены — сквозь окно DWM показал бы чёрное; фон плотный, как у «Пуска» Windows.
        double t = Glass.SystemTransparency ? Math.Clamp(S.Transparency, 0, 1) : 0;
        double alpha = _full ? 0.92 - 0.72 * t : 1 - 0.8 * t;
        Chrome.Background = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * Math.Clamp(alpha, 0.08, 1)), c.R, c.G, c.B));

        if (_footer.Child is Grid)
        {
            double r = Chrome.CornerRadius.BottomLeft;   // нижние углы — как у самого окна (16 или 8 без эффектов прозрачности)
            _footer.CornerRadius = _full ? new CornerRadius(14) : new CornerRadius(0, 0, r, r);
            _footer.BorderThickness = _full ? new Thickness(0) : new Thickness(0, 1, 0, 0);
            _footer.MaxWidth = _full ? 620 : double.PositiveInfinity;
            _footer.Margin = _full ? new Thickness(0, 12, 0, 0) : new Thickness(0);
        }

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        Glass.SetRoundCorners(hwnd, !_full);
        Glass.SetBorderColor(hwnd, _full ? null : ThemeManager.IsDark ? Color.FromRgb(0x55, 0x55, 0x5A) : Color.FromRgb(0xC8, 0xC8, 0xCE));
    }

    protected override void Place()
    {
        if (_full)
        {
            var a = ScreenArea();
            Left = a.Left;
            Top = a.Top;
            Width = a.Width;
            Height = a.Height;
            return;
        }
        Width = MenuWidth;
        var work = SystemParameters.WorkArea;
        var d = SettingsStore.Current.Dock;
        Height = Math.Min(MenuHeight, work.Height - 24);
        double gap = 12;
        // Меню открывается у Dock: с той же стороны и примерно там же вдоль края, где стоит Dock.
        double along = Math.Clamp(d.AlongEdge, 0, 1);
        // Dock, отодвинутый от края, место у края не резервирует — меню встаёт за ним.
        double dockSpace = Shell.DockFloatingSpace > 0 ? Shell.DockFloatingSpace : d.AutoHide ? d.IconSize + 28 : 0;
        double AlongX() => work.Left + gap + Math.Max(0, work.Width - Width - gap * 2) * along;
        double AlongY() => work.Top + gap + Math.Max(0, work.Height - Height - gap * 2) * along;
        switch (d.Position)
        {
            case DockPosition.Left:
                Left = work.Left + gap + dockSpace;
                Top = AlongY();
                break;
            case DockPosition.Right:
                Left = work.Right - Width - gap - dockSpace;
                Top = AlongY();
                break;
            case DockPosition.Top:
                Left = AlongX();
                Top = work.Top + gap + dockSpace;
                break;
            default:
                Left = AlongX();
                Top = work.Bottom - Height - gap - dockSpace;
                break;
        }
        // Dock далеко от края — меню не должно уехать за экран.
        Left = Math.Clamp(Left, work.Left, Math.Max(work.Left, work.Right - Width));
        Top = Math.Clamp(Top, work.Top, Math.Max(work.Top, work.Bottom - Height));
    }

    private void OnQuery()
    {
        _placeholder.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _tabs.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_box.Text.Trim().Length == 0)
        {
            _session.Cancel();
            ShowPage();
            return;
        }
        if (_page.Content != _results) _page.Content = _results;
        _results.MaxWidth = _full ? 760 : double.PositiveInfinity;
        _session.Update(_box.Text);
    }

    private void SwitchTab(Tab tab)
    {
        _tab = tab;
        _openGroup = null;
        ShowPage();
    }

    private void ShowPage()
    {
        if (_box.Text.Trim().Length > 0) return;
        BuildTabs();
        _cpu = _ram = _disk = null;
        _time = _date = _greeting = null;
        var page = _tab switch
        {
            Tab.Groups => GroupsPage(),
            Tab.All => AllAppsPage(),
            _ => HomePage(),
        };
        _page.Content = page;
        // Лёгкое появление страницы при переключении вкладок.
        page.Opacity = 0;
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        UpdateClock();
        UpdateStats();
    }

    // ---------- Вкладки ----------

    private void BuildTabs()
    {
        _tabs.Children.Clear();
        _tabs.Margin = new Thickness(0, 2, 0, 4);
        var pill = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(3) };
        pill.SetResourceReference(Border.BackgroundProperty, "Glass.Control");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (tab, title, glyph) in new[] { (Tab.Home, L.T("Главная"), "\uE80F"), (Tab.Groups, L.T("Группы"), "\uE8B7"), (Tab.All, L.T("Все программы"), "\uE71D") })
        {
            bool on = tab == _tab;
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var g = Ui.Glyph(glyph, 12, on ? Brushes.White : null);
            g.Margin = new Thickness(0, 1, 7, 0);
            sp.Children.Add(g);
            var t = Ui.Text(title, 12.5, on ? FontWeights.SemiBold : FontWeights.Normal);
            if (on) t.Foreground = Brushes.White;
            sp.Children.Add(t);
            var b = new Border { Child = sp, Padding = new Thickness(14, 5, 14, 6), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            if (on) b.SetResourceReference(Border.BackgroundProperty, "Theme.Accent");
            else
            {
                b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "Glass.Hover");
                b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            }
            b.MouseLeftButtonUp += (_, e) => { SwitchTab(tab); e.Handled = true; };
            // Над вкладкой держат программу — переключаемся на неё (можно донести до группы).
            b.AllowDrop = true;
            b.DragEnter += (_, _) => { if (_tab != tab) SwitchTab(tab); };
            row.Children.Add(b);
        }
        pill.Child = row;
        _tabs.Children.Add(pill);
    }

    // ---------- Главная ----------

    private FrameworkElement HomePage()
    {
        var panel = new StackPanel { Margin = _full ? new Thickness(8, 14, 8, 8) : new Thickness(24, 10, 24, 8) };

        // Приветствие и часы
        var head = new Grid { Margin = new Thickness(4, 0, 4, 14) };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var hello = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _greeting = Ui.Text("", _full ? 26 : 22, FontWeights.SemiBold);
        _date = Ui.Text("", 13, null, "Glass.SubText");
        hello.Children.Add(_greeting);
        hello.Children.Add(_date);
        head.Children.Add(hello);
        _time = Ui.Text("", _full ? 48 : 40, FontWeights.Light);
        _time.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_time, 1);
        head.Children.Add(_time);
        panel.Children.Add(head);

        // Закреплённые
        panel.Children.Add(SectionHeader(L.T("Закреплённые"), L.T("Все программы"), () => SwitchTab(Tab.All)));
        var pinned = Launcher.Pinned();
        if (pinned.Count == 0)
        {
            var empty = Ui.Text(AppCatalog.Apps.Count == 0 ? L.T("Загружаю программы…") : L.T("Закрепите программы из списка «Все программы» (правый клик)."), 12.5, null, "Glass.SubText");
            empty.Margin = new Thickness(6, 14, 6, 24);
            panel.Children.Add(empty);
        }
        else
        {
            var grid = new UniformGrid { Columns = Columns, Margin = new Thickness(0, 4, 0, 10) };
            int max = Columns * 3;
            for (int i = 0; i < Math.Min(pinned.Count, max); i++)
            {
                var app = pinned[i];
                grid.Children.Add(Tile(app, i, m => AppMenuItems(m, app, null)));
            }
            panel.Children.Add(grid);
        }

        // Виджеты
        if (S.ShowWidgets)
        {
            var widgets = new UniformGrid { Columns = 3, Margin = new Thickness(-5, 2, -5, 12) };
            widgets.Children.Add(SystemCard());
            widgets.Children.Add(ActionsCard());
            widgets.Children.Add(GroupsCard());
            panel.Children.Add(widgets);
        }

        // Недавние файлы
        if (S.ShowRecent)
        {
            panel.Children.Add(SectionHeader(L.T("Недавние"), L.T("Ещё"), () => RunAfterDismiss(() => Finder.Finder.Open(Places.Recent))));
            var recent = new UniformGrid { Columns = _full ? 3 : 2, Margin = new Thickness(0, 4, 0, 10) };
            panel.Children.Add(recent);
            LoadRecent(recent, _full ? 9 : 6);
        }

        // Быстрые папки
        var chips = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var (name, path, glyph, color) in QuickFolders())
            chips.Children.Add(Chip(name, glyph, color, () => RunAfterDismiss(() => Launcher.OpenFolder(path))));
        panel.Children.Add(chips);

        return Scroll(panel);
    }

    private static ScrollViewer Scroll(FrameworkElement content) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false,
    };

    private static IEnumerable<(string, string, string, string)> QuickFolders()
    {
        yield return (L.T("Загрузки"), Places.Downloads, "\uE896", "#0A84FF");
        yield return (L.T("Документы"), Places.Documents, "\uE8A5", "#5E5CE6");
        yield return (L.T("Рабочий стол"), Places.Desktop, "\uE7F4", "#30B0C7");
        yield return (L.T("Изображения"), Places.Pictures, "\uEB9F", "#FF9F0A");
        yield return (L.T("Музыка"), Places.Music, "\uEC4F", "#FF375F");
        yield return (L.T("Видео"), Places.Videos, "\uE714", "#BF5AF2");
    }

    private FrameworkElement SectionHeader(string title, string? link, Action? onLink)
    {
        var g = new Grid { Margin = new Thickness(4, 0, 4, 2) };
        g.Children.Add(Ui.Text(title, 14, FontWeights.SemiBold));
        if (link != null && onLink != null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(Ui.Text(link, 12));
            var chevron = Ui.Glyph("\uE76C", 9);
            chevron.Margin = new Thickness(6, 1, 0, 0);
            sp.Children.Add(chevron);
            var btn = SoftButton(sp, new Thickness(10, 4, 8, 4), 6);
            btn.HorizontalAlignment = HorizontalAlignment.Right;
            btn.MouseLeftButtonUp += (_, e) => { onLink(); e.Handled = true; };
            g.Children.Add(btn);
        }
        return g;
    }

    /// <summary>Кнопка с мягкой подложкой (светлеет под курсором).</summary>
    private static Border SoftButton(UIElement child, Thickness padding, double radius)
    {
        var btn = Ui.HoverBox(child, padding, radius);
        btn.SetResourceReference(Border.BackgroundProperty, "Glass.Control");
        btn.MouseEnter += (_, _) => btn.SetResourceReference(Border.BackgroundProperty, "Glass.Active");
        btn.MouseLeave += (_, _) => btn.SetResourceReference(Border.BackgroundProperty, "Glass.Control");
        return btn;
    }

    // ---------- Виджеты ----------

    private static Border Card(string title, string glyph, string color, UIElement content)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        var g = Ui.Glyph(glyph, 12, Ui.BrushOf(color));
        g.Margin = new Thickness(0, 1, 7, 0);
        head.Children.Add(g);
        head.Children.Add(Ui.Text(title, 12.5, FontWeights.SemiBold));
        var sp = new StackPanel();
        sp.Children.Add(head);
        sp.Children.Add(content);
        var card = new Border { Child = sp, CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(5), MinHeight = 128 };
        card.SetResourceReference(Border.BackgroundProperty, "Glass.Control");
        return card;
    }

    private FrameworkElement SystemCard()
    {
        var sp = new StackPanel();
        _cpu = Meter(sp, L.T("Процессор"), "#30D158");
        _ram = Meter(sp, L.T("Память"), "#0A84FF");
        _disk = Meter(sp, L.T("Диск C:"), "#FF9F0A");
        var card = Card(L.T("Система"), "\uE9D9", "#30D158", sp);
        card.Cursor = Cursors.Hand;
        card.ToolTip = L.T("Открыть Диспетчер задач");
        card.MouseLeftButtonUp += (_, e) => { RunAfterDismiss(() => ShellActions.Open("taskmgr.exe")); e.Handled = true; };
        return card;
    }

    private static (Border Fill, TextBlock Text) Meter(StackPanel into, string name, string color)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 7) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(Ui.Text(name, 11.5, null, "Glass.SubText"));
        var value = Ui.Text("—", 11.5);
        Grid.SetColumn(value, 1);
        row.Children.Add(value);
        into.Children.Add(row);
        var track = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Margin = new Thickness(0, -3, 0, 8) };
        track.SetResourceReference(Border.BackgroundProperty, "Glass.Hover");
        var fill = new Border { CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left, Width = 0, Background = Ui.BrushOf(color) };
        track.Child = fill;
        // Страница только что построена и ширины ещё нет — дорисуем, когда появится.
        track.SizeChanged += (_, _) =>
        {
            fill.BeginAnimation(WidthProperty, null);
            fill.Width = track.ActualWidth * (fill.Tag is double p ? p : 0);
        };
        into.Children.Add(track);
        return (fill, value);
    }

    private void UpdateStats()
    {
        if (_cpu == null) return;
        static void Set((Border Fill, TextBlock Text)? m, double part, string text)
        {
            if (m is not { } v || v.Fill.Parent is not Border track) return;
            part = Math.Clamp(part, 0, 1);
            v.Fill.Tag = part;
            if (track.ActualWidth > 0)
                v.Fill.BeginAnimation(WidthProperty, new DoubleAnimation(track.ActualWidth * part, TimeSpan.FromMilliseconds(400)) { EasingFunction = new CubicEase() });
            v.Text.Text = text;
        }
        if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            long total = kernel + user;
            if (_total0 > 0 && total > _total0)
            {
                double load = 1 - (double)(idle - _idle0) / (total - _total0);
                Set(_cpu, load, $"{Math.Round(load * 100)}%");
            }
            _idle0 = idle;
            _total0 = total;
        }
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem))
            Set(_ram, mem.dwMemoryLoad / 100.0, $"{mem.dwMemoryLoad}% · {FileOperations.FormatSize((long)(mem.ullTotalPhys - mem.ullAvailPhys))}");
        try
        {
            var d = new DriveInfo("C");
            Set(_disk, 1 - (double)d.AvailableFreeSpace / d.TotalSize, L.F("{0} свободно", FileOperations.FormatSize(d.AvailableFreeSpace)));
        }
        catch { /* ignore */ }
    }

    private FrameworkElement ActionsCard()
    {
        var grid = new UniformGrid { Columns = 3 };
        void Add(string glyph, string color, string tip, Action run)
        {
            var tile = Ui.GlyphTile(glyph, color, 30);
            var b = Ui.HoverBox(tile, new Thickness(4), 10);
            b.ToolTip = tip;
            b.HorizontalAlignment = HorizontalAlignment.Center;
            b.Margin = new Thickness(0, 0, 0, 4);
            b.MouseLeftButtonUp += (_, e) => { RunAfterDismiss(run); e.Handled = true; };
            grid.Children.Add(b);
        }
        Add("\uE722", "#30B0C7", L.T("Снимок экрана"), () => ShellActions.Open("ms-screenclip:"));
        Add("\uE76E", "#FFD60A", L.T("Эмодзи"), () => Actions.ActionRunner.Run(new CustomAction { Target = "winstyler:emoji" }));
        Add("\uE77F", "#8E8E93", L.T("История буфера обмена"), () => Actions.ActionRunner.Run(new CustomAction { Target = "winstyler:clipboard" }));
        Add("\uE74D", "#FF375F", L.T("Очистка диска"), Cleaner.CleanerWindow.ShowSingle);
        Add("\uE72E", "#5E5CE6", L.T("Заблокировать"), PowerActions.Lock);
        Add("\uE713", "#0A84FF", L.T("Параметры Windows"), () => ShellActions.Open("ms-settings:"));
        return Card(L.T("Быстрые действия"), "\uE945", "#FFD60A", grid);
    }

    private FrameworkElement GroupsCard()
    {
        var groups = StartGroups.Current();
        var grid = new UniformGrid { Columns = 4 };
        foreach (var g in groups.Take(4))
        {
            var sp = new StackPanel();
            var folder = FolderArt(g, 40, 3);
            folder.HorizontalAlignment = HorizontalAlignment.Center;
            sp.Children.Add(folder);
            var name = Ui.Text(g.Group.Name, 10.5, null, "Glass.SubText");
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.MaxWidth = 56;
            name.Margin = new Thickness(0, 4, 0, 0);
            sp.Children.Add(name);
            var b = Ui.HoverBox(sp, new Thickness(2, 4, 2, 4), 8);
            b.ToolTip = g.Group.Name;
            string id = g.Group.Id;
            b.MouseLeftButtonUp += (_, e) => { _tab = Tab.Groups; _openGroup = id; ShowPage(); e.Handled = true; };
            grid.Children.Add(b);
        }
        UIElement content = groups.Count == 0
            ? Ui.Text(L.T("Здесь будут ваши группы программ"), 11.5, null, "Glass.SubText")
            : grid;
        var card = Card(L.T("Группы"), "\uE8B7", "#BF5AF2", content);
        if (groups.Count == 0)
        {
            card.Cursor = Cursors.Hand;
            card.MouseLeftButtonUp += (_, e) => { SwitchTab(Tab.Groups); e.Handled = true; };
        }
        return card;
    }

    // ----- Плитка программы -----

    private Point? _dragStart;

    /// <summary>Плитка программы. index ≥ 0 — это закреплённая, её можно переставлять перетаскиванием.</summary>
    private FrameworkElement Tile(AppEntry app, int index, Action<MacMenu> menu)
    {
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var img = Ui.IconFor(SearchEngine.AppResult(app), TileIcon);
        img.HorizontalAlignment = HorizontalAlignment.Center;
        sp.Children.Add(img);
        var name = Ui.Text(app.Name, 12);
        name.TextAlignment = TextAlignment.Center;
        name.HorizontalAlignment = HorizontalAlignment.Center;
        name.MaxWidth = _full ? 110 : 98;
        name.Margin = new Thickness(0, 6, 0, 0);
        sp.Children.Add(name);

        var box = Ui.HoverBox(sp, new Thickness(4, 10, 4, 8), 12);
        box.ToolTip = app.Name;
        MakeDraggable(box, app);
        if (index >= 0)
        {
            box.AllowDrop = true;
            box.DragOver += (_, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
                e.Handled = true;
            };
            box.Drop += (_, e) =>
            {
                if (e.Data.GetData(DragFormat) is string id && !id.Equals(app.Id, StringComparison.OrdinalIgnoreCase))
                {
                    if (Launcher.Pinned().Any(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) Launcher.MovePinned(id, index);
                    else if (AppCatalog.Resolve(id) is { } dropped)
                    {
                        // Перетащили незакреплённую программу на закреплённые — закрепляем на этом месте.
                        Launcher.Pin(dropped, true);
                        Launcher.MovePinned(id, index);
                    }
                    ShowPage();
                }
                e.Handled = true;
            };
        }
        box.MouseLeftButtonUp += (_, e) =>
        {
            if (_dragStart == null) return;
            _dragStart = null;
            RunAfterDismiss(() => Launcher.Launch(app));
            e.Handled = true;
        };
        box.MouseRightButtonUp += (_, e) =>
        {
            var m = new MacMenu();
            menu(m);
            m.ShowAtCursor(box);
            e.Handled = true;
        };
        return box;
    }

    private void MakeDraggable(FrameworkElement el, AppEntry app)
    {
        el.MouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(this);
        el.MouseMove += (_, e) =>
        {
            if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - start.X) < 6 && Math.Abs(p.Y - start.Y) < 6) return;
            _dragStart = null;
            el.Opacity = 0.4;
            DragDrop.DoDragDrop(el, new DataObject(DragFormat, app.Id), DragDropEffects.Move | DragDropEffects.Copy);
            el.Opacity = 1;
        };
    }

    /// <summary>Пункты меню программы. group — если программа показана внутри группы.</summary>
    private void AppMenuItems(MacMenu m, AppEntry app, StartGroup? group)
    {
        m.Item(L.T("Открыть"), () => RunAfterDismiss(() => Launcher.Launch(app)));
        m.Item(L.T("Запустить от имени администратора"), () => RunAfterDismiss(() => Launcher.Launch(app, admin: true)));
        m.Separator();
        bool isPinned = Launcher.IsPinned(app);
        m.Item(isPinned ? L.T("Открепить от «Пуска»") : L.T("Закрепить в «Пуске»"), () =>
        {
            Launcher.Pin(app, !isPinned);
            ShowPage();
        });
        m.Item(L.T("Добавить в группу…"), () => Dispatcher.BeginInvoke(() => GroupPicker(this, app, ShowPage)));
        if (group != null)
            m.Item(L.F("Убрать из «{0}»", group.Name), () =>
            {
                StartGroups.Remove(group, app);
                ShowPage();
            });
        if (Launcher.CanAddToDock(app)) m.Item(L.T("Добавить в Dock"), () => Launcher.AddToDock(app));
        if (AppCatalog.FilePath(app) is { } file) m.Item(L.T("Показать в папке"), () => RunAfterDismiss(() => Launcher.Reveal(file)));
    }

    /// <summary>
    /// Меню «в какую группу»: существующие группы и «Новая группа…». Работает для любой программы —
    /// закреплённой или нет, из списка или найденной поиском. Общее для «Пуска» и Spotlight.
    /// </summary>
    internal static void GroupPicker(FrameworkElement anchor, AppEntry app, Action? changed = null)
    {
        var owner = anchor as Window ?? Window.GetWindow(anchor);
        var m = new MacMenu().Header(L.F("Добавить «{0}» в группу", app.Name));
        foreach (var g in StartGroups.Current())
        {
            var group = g.Group;
            bool inside = g.Apps.Any(a => a.Id.Equals(app.Id, StringComparison.OrdinalIgnoreCase));
            m.Item(group.Name, () =>
            {
                if (inside) StartGroups.Remove(group, app);
                else StartGroups.Add(group, app);
                changed?.Invoke();
            }, check: inside);
        }
        m.Separator();
        m.Item(L.T("Новая группа…"), () => anchor.Dispatcher.BeginInvoke(() =>
        {
            if (MacDialog.Prompt(owner, L.T("Новая группа"), "", L.T("Создать")) is { } name)
            {
                StartGroups.Create(name, app);
                changed?.Invoke();
            }
        }));
        m.ShowAtCursor(anchor);
    }

    // ---------- Группы ----------

    /// <summary>Значок группы: цветная «папка» с мини-иконками программ внутри (как на iPhone).</summary>
    private static FrameworkElement FolderArt(GroupView g, double size, int grid)
    {
        var c = (Color)ColorConverter.ConvertFromString(g.Group.Color);
        var icons = new UniformGrid { Columns = grid, Rows = grid, Margin = new Thickness(size * 0.13) };
        double mini = (size * 0.74) / grid - 2;
        foreach (var app in g.Apps.Take(grid * grid))
        {
            var img = Ui.IconFor(SearchEngine.AppResult(app), mini);
            img.Margin = new Thickness(1);
            icons.Children.Add(img);
        }
        var art = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.26), Child = icons,
            Background = new LinearGradientBrush(Color.FromArgb(0x70, c.R, c.G, c.B), Color.FromArgb(0x38, c.R, c.G, c.B), 90),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x90, c.R, c.G, c.B)),
            BorderThickness = new Thickness(1),
        };
        return art;
    }

    private FrameworkElement GroupsPage()
    {
        var groups = StartGroups.Current();
        if (_openGroup != null && groups.FirstOrDefault(g => g.Group.Id == _openGroup) is { } open) return GroupDetail(open);
        _openGroup = null;

        var panel = new StackPanel { Margin = _full ? new Thickness(8, 14, 8, 8) : new Thickness(24, 10, 24, 8) };
        var head = new Grid { Margin = new Thickness(4, 0, 4, 8) };
        var titles = new StackPanel();
        titles.Children.Add(Ui.Text(L.T("Группы"), 18, FontWeights.SemiBold));
        titles.Children.Add(Ui.Text(S.Groups == null
            ? L.T("Разложено автоматически по типу программ. Перетащите программу на группу или нажмите правой кнопкой")
            : L.T("Перетаскивайте программы на группы. Правый клик по группе — переименовать, цвет, удалить"), 11.5, null, "Glass.SubText"));
        head.Children.Add(titles);
        panel.Children.Add(head);

        var grid = new UniformGrid { Columns = _full ? 7 : 5, Margin = new Thickness(0, 6, 0, 0) };
        double size = _full ? 104 : 84;
        foreach (var g in groups) grid.Children.Add(GroupTile(g, size, groups.IndexOf(g)));

        // «Новая группа»
        var plus = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.26), BorderThickness = new Thickness(1.5), Child = Ui.Glyph("\uE710", size * 0.28) };
        plus.SetResourceReference(Border.BorderBrushProperty, "Glass.Separator");
        plus.SetResourceReference(Border.BackgroundProperty, "Glass.Control");
        var sp = new StackPanel();
        sp.Children.Add(plus);
        var lbl = Ui.Text(L.T("Новая группа"), 12, null, "Glass.SubText");
        lbl.HorizontalAlignment = HorizontalAlignment.Center;
        lbl.Margin = new Thickness(0, 8, 0, 0);
        sp.Children.Add(lbl);
        var add = Ui.HoverBox(sp, new Thickness(6, 10, 6, 8), 14);
        add.AllowDrop = true;
        add.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        add.Drop += (_, e) =>
        {
            e.Handled = true;
            if (e.Data.GetData(DragFormat) is string id && AppCatalog.Resolve(id) is { } app)
                Dispatcher.BeginInvoke(() =>
                {
                    if (MacDialog.Prompt(this, L.T("Новая группа"), "", L.T("Создать")) is { } name) { StartGroups.Create(name, app); ShowPage(); }
                });
        };
        add.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (MacDialog.Prompt(this, L.T("Новая группа"), "", L.T("Создать")) is { } name) { StartGroups.Create(name); ShowPage(); }
        };
        grid.Children.Add(add);
        panel.Children.Add(grid);

        if (S.Groups != null)
        {
            var reset = SoftButton(Ui.Text(L.T("Разложить заново автоматически"), 12), new Thickness(12, 5, 12, 6), 8);
            reset.HorizontalAlignment = HorizontalAlignment.Left;
            reset.Margin = new Thickness(4, 16, 0, 0);
            reset.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (MacDialog.Confirm(this, L.T("Разложить программы заново?"), L.T("Ваши группы заменятся автоматическими."), L.T("Разложить"), destructive: true))
                {
                    StartGroups.Reset();
                    ShowPage();
                }
            };
            panel.Children.Add(reset);
        }
        return Scroll(panel);
    }

    private FrameworkElement GroupTile(GroupView g, double size, int index)
    {
        var sp = new StackPanel();
        var art = FolderArt(g, size, 3);
        art.HorizontalAlignment = HorizontalAlignment.Center;
        sp.Children.Add(art);
        var name = Ui.Text(g.Group.Name, 12.5, FontWeights.Medium);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        name.MaxWidth = size + 20;
        name.Margin = new Thickness(0, 8, 0, 0);
        sp.Children.Add(name);
        var count = Ui.Text(FileOperations.Plural(g.Apps.Count, L.T("программа"), L.T("программы"), L.T("программ")), 11, null, "Glass.SubText");
        count.HorizontalAlignment = HorizontalAlignment.Center;
        sp.Children.Add(count);

        var box = Ui.HoverBox(sp, new Thickness(6, 10, 6, 8), 14);
        box.ToolTip = g.Group.Name;
        box.AllowDrop = true;
        box.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Copy : DragDropEffects.None;
            if (e.Effects != DragDropEffects.None) box.SetResourceReference(Border.BackgroundProperty, "Glass.Active");
            e.Handled = true;
        };
        box.DragLeave += (_, _) => box.Background = Brushes.Transparent;
        box.Drop += (_, e) =>
        {
            e.Handled = true;
            if (e.Data.GetData(DragFormat) is string id && AppCatalog.Resolve(id) is { } app)
            {
                StartGroups.Add(g.Group, app);
                ShowPage();
            }
        };
        string gid = g.Group.Id;
        box.MouseLeftButtonUp += (_, e) => { _openGroup = gid; ShowPage(); e.Handled = true; };
        box.MouseRightButtonUp += (_, e) =>
        {
            GroupMenu(g.Group, index).ShowAtCursor(box);
            e.Handled = true;
        };
        return box;
    }

    private MacMenu GroupMenu(StartGroup group, int index)
    {
        var m = new MacMenu();
        m.Item(L.T("Открыть"), () => { _openGroup = group.Id; ShowPage(); });
        m.Item(L.T("Переименовать…"), () => Dispatcher.BeginInvoke(() =>
        {
            if (MacDialog.Prompt(this, L.T("Название группы"), group.Name, L.T("Готово")) is { } name)
            {
                StartGroups.Rename(group, name);
                ShowPage();
            }
        }));
        // Цвет — кружками прямо в меню.
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 4, 10, 6) };
        foreach (var color in StartGroups.Colors)
        {
            var dot = new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand,
                Background = Ui.BrushOf(color),
                BorderBrush = Brushes.White, BorderThickness = new Thickness(color.Equals(group.Color, StringComparison.OrdinalIgnoreCase) ? 2 : 0),
            };
            dot.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                StartGroups.SetColor(group, color);
                m.CloseMenu();
                ShowPage();
            };
            dots.Children.Add(dot);
        }
        m.Separator().Header(L.T("Цвет")).Custom(dots);
        m.Separator();
        if (index > 0) m.Item(L.T("Переместить левее"), () => { StartGroups.Move(group, index - 1); ShowPage(); });
        m.Item(L.T("Переместить правее"), () => { StartGroups.Move(group, index + 1); ShowPage(); });
        m.Separator();
        m.Item(L.T("Удалить группу"), () =>
        {
            StartGroups.Delete(group);
            if (_openGroup == group.Id) _openGroup = null;
            ShowPage();
        });
        return m;
    }

    private FrameworkElement GroupDetail(GroupView g)
    {
        var panel = new StackPanel { Margin = _full ? new Thickness(8, 14, 8, 8) : new Thickness(24, 10, 24, 8) };

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var back = new StackPanel { Orientation = Orientation.Horizontal };
        var chevron = Ui.Glyph("\uE76B", 10);
        chevron.Margin = new Thickness(0, 1, 6, 0);
        back.Children.Add(chevron);
        back.Children.Add(Ui.Text(L.T("Группы"), 12));
        var backBtn = SoftButton(back, new Thickness(8, 4, 10, 4), 6);
        backBtn.VerticalAlignment = VerticalAlignment.Center;
        backBtn.MouseLeftButtonUp += (_, e) => { _openGroup = null; ShowPage(); e.Handled = true; };
        head.Children.Add(backBtn);

        var more = SoftButton(Ui.Glyph("\uE712", 12), new Thickness(9, 6, 9, 6), 6);
        more.ToolTip = L.T("Ещё");
        more.VerticalAlignment = VerticalAlignment.Center;
        int index = StartGroups.Current().FindIndex(x => x.Group.Id == g.Group.Id);
        more.MouseLeftButtonUp += (_, e) => { GroupMenu(g.Group, index).ShowBelow(more); e.Handled = true; };
        DockPanel.SetDock(more, Dock.Right);
        head.Children.Add(more);

        var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var dot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Background = Ui.BrushOf(g.Group.Color), Margin = new Thickness(0, 2, 8, 0) };
        title.Children.Add(dot);
        title.Children.Add(Ui.Text(g.Group.Name, 18, FontWeights.SemiBold));
        head.Children.Add(title);
        panel.Children.Add(head);

        if (g.Apps.Count == 0)
        {
            var hint = Ui.Text(L.T("Группа пустая. Перетащите сюда программы со вкладки «Все программы» или нажмите на программе правой кнопкой → «Добавить в группу»."), 12.5, null, "Glass.SubText");
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(6, 16, 6, 16);
            panel.Children.Add(hint);
        }
        else
        {
            var grid = new UniformGrid { Columns = Columns, Margin = new Thickness(0, 4, 0, 10) };
            foreach (var app in g.Apps) grid.Children.Add(Tile(app, -1, m => AppMenuItems(m, app, g.Group)));
            panel.Children.Add(grid);
        }

        // Бросить программу в открытую группу — прямо на страницу.
        var scroll = Scroll(panel);
        scroll.AllowDrop = true;
        scroll.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        scroll.Drop += (_, e) =>
        {
            e.Handled = true;
            if (e.Data.GetData(DragFormat) is string id && AppCatalog.Resolve(id) is { } app)
            {
                StartGroups.Add(g.Group, app);
                _openGroup = StartGroups.Find(g.Group.Id, g.Group.Name)?.Id ?? _openGroup;
                ShowPage();
            }
        };
        return scroll;
    }

    // ----- Недавние файлы -----

    private void LoadRecent(UniformGrid target, int count)
    {
        var dispatcher = Dispatcher;
        Task.Run(() =>
        {
            var files = new List<string>();
            try
            {
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var lnk in new DirectoryInfo(dir).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTime).Take(80))
                {
                    if (AppIdentity.ResolveShortcut(lnk.FullName) is not { } t || !seen.Add(t) || !File.Exists(t)) continue;
                    files.Add(t);
                    if (files.Count >= count) break;
                }
            }
            catch { /* ignore */ }
            return files;
        }).ContinueWith(t => dispatcher.BeginInvoke(() =>
        {
            if (t.Result.Count == 0)
            {
                var none = Ui.Text(L.T("Здесь появятся файлы, которые вы недавно открывали."), 12.5, null, "Glass.SubText");
                none.Margin = new Thickness(6, 8, 6, 8);
                target.Columns = 1;
                target.Children.Add(none);
                return;
            }
            foreach (var f in t.Result) target.Children.Add(RecentRow(f));
        }));
    }

    private FrameworkElement RecentRow(string path)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var img = Ui.IconFor(SearchEngine.FileResult(path), 32);
        img.Margin = new Thickness(0, 0, 10, 0);
        g.Children.Add(img);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Ui.Text(Path.GetFileName(path), 13));
        DateTime when = DateTime.Now;
        try { when = File.GetLastWriteTime(path); } catch { /* ignore */ }
        texts.Children.Add(Ui.Text(Ago(when), 11.5, null, "Glass.SubText"));
        Grid.SetColumn(texts, 1);
        g.Children.Add(texts);

        var row = Ui.HoverBox(g, new Thickness(8, 6, 8, 6), 10);
        row.ToolTip = path;
        row.MouseLeftButtonUp += (_, e) => { RunAfterDismiss(() => ShellActions.Open(path)); e.Handled = true; };
        row.MouseRightButtonUp += (_, e) =>
        {
            var m = new MacMenu();
            m.Item(L.T("Открыть"), () => RunAfterDismiss(() => ShellActions.Open(path)));
            m.Item(L.T("Показать в папке"), () => RunAfterDismiss(() => Launcher.Reveal(path)));
            m.Item(L.T("Скопировать путь"), () => Clipboard.SetText(path));
            m.ShowAtCursor(row);
            e.Handled = true;
        };
        return row;
    }

    private static string Ago(DateTime t)
    {
        var now = DateTime.Now;
        if (t.Date == now.Date) return L.F("Сегодня, {0}", Shell.FormatTime(t));
        if (t.Date == now.Date.AddDays(-1)) return L.F("Вчера, {0}", Shell.FormatTime(t));
        return t.ToString(t.Year == now.Year ? "d MMMM" : "d MMMM yyyy", L.Culture);
    }

    private FrameworkElement Chip(string text, string glyph, string color, Action click)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var g = Ui.Glyph(glyph, 13, Ui.BrushOf(color));
        g.Margin = new Thickness(0, 1, 8, 0);
        sp.Children.Add(g);
        sp.Children.Add(Ui.Text(text, 12.5));
        var b = SoftButton(sp, new Thickness(12, 7, 14, 7), 16);
        b.Margin = new Thickness(0, 0, 8, 8);
        b.MouseLeftButtonUp += (_, e) => { click(); e.Handled = true; };
        return b;
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        if (_time != null) _time.Text = Shell.FormatTime(now);
        if (_date != null)
        {
            string d = now.ToString("dddd, d MMMM", L.Culture);
            _date.Text = d.Length > 0 ? char.ToUpper(d[0], L.Culture) + d[1..] : d;
        }
        if (_greeting != null)
        {
            string hi = now.Hour switch
            {
                >= 5 and < 12 => L.T("Доброе утро"),
                >= 12 and < 17 => L.T("Добрый день"),
                >= 17 and < 23 => L.T("Добрый вечер"),
                _ => L.T("Доброй ночи"),
            };
            _greeting.Text = $"{hi}, {UserInfo.FirstName}";
        }
    }

    // ---------- Все программы ----------

    private FrameworkElement AllAppsPage()
    {
        var root = new DockPanel { Margin = _full ? new Thickness(8, 10, 8, 6) : new Thickness(24, 8, 24, 6) };

        var list = new StackPanel();
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        var letters = new Dictionary<string, FrameworkElement>();

        // Буквы справа — быстрый переход.
        var index = new WrapPanel { Orientation = Orientation.Vertical };
        var indexBox = new Border { Child = index, Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(indexBox, Dock.Right);
        root.Children.Add(indexBox);
        root.Children.Add(scroll);

        var apps = AppCatalog.Apps;
        if (apps.Count == 0)
        {
            list.Children.Add(Ui.Text(L.T("Загружаю программы…"), 12.5, null, "Glass.SubText"));
            return root;
        }

        // Во весь экран — в несколько колонок, иначе список.
        int cols = _full ? 3 : 1;
        string? current = null;
        UniformGrid? block = null;
        foreach (var app in apps)
        {
            string letter = LetterOf(app.Name);
            if (letter != current)
            {
                current = letter;
                var h = Ui.Text(letter, 12, FontWeights.SemiBold, "Glass.SubText");
                h.Margin = new Thickness(10, list.Children.Count == 0 ? 2 : 12, 0, 4);
                list.Children.Add(h);
                letters[letter] = h;
                block = new UniformGrid { Columns = cols };
                list.Children.Add(block);
            }
            block!.Children.Add(AppRow(app));
        }

        foreach (var (letter, header) in letters)
        {
            var t = Ui.Text(letter, 10.5, FontWeights.SemiBold, "Glass.SubText");
            t.HorizontalAlignment = HorizontalAlignment.Center;
            var b = Ui.HoverBox(t, new Thickness(0, 1, 0, 1), 4);
            b.Width = 20;
            b.MouseLeftButtonUp += (_, e) =>
            {
                var pos = header.TransformToAncestor(list).Transform(new Point(0, 0));
                scroll.ScrollToVerticalOffset(pos.Y);
                e.Handled = true;
            };
            index.Children.Add(b);
        }
        return root;
    }

    private static string LetterOf(string name)
    {
        char c = name.Length > 0 ? char.ToUpper(name[0], L.Culture) : '#';
        return char.IsLetter(c) ? c.ToString() : "#";
    }

    private FrameworkElement AppRow(AppEntry app)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var img = Ui.IconFor(SearchEngine.AppResult(app), 28);
        img.Margin = new Thickness(0, 0, 12, 0);
        sp.Children.Add(img);
        var name = Ui.Text(app.Name, 13.5);
        name.VerticalAlignment = VerticalAlignment.Center;
        name.MaxWidth = _full ? 300 : 560;
        sp.Children.Add(name);
        if (Launcher.IsPinned(app))
        {
            var pin = Ui.Glyph("\uE718", 11);
            pin.SetResourceReference(TextBlock.ForegroundProperty, "Glass.SubText");
            pin.Margin = new Thickness(8, 1, 0, 0);
            sp.Children.Add(pin);
        }
        var row = Ui.HoverBox(sp, new Thickness(10, 4, 10, 4));
        row.ToolTip = L.T("Перетащите на «Группы» или на закреплённые");
        MakeDraggable(row, app);
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (_dragStart == null) return;
            _dragStart = null;
            RunAfterDismiss(() => Launcher.Launch(app));
            e.Handled = true;
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            var m = new MacMenu();
            AppMenuItems(m, app, null);
            m.ShowAtCursor(row);
            e.Handled = true;
        };
        return row;
    }

    // ---------- Низ ----------

    private Border Footer()
    {
        var g = new Grid { Height = 64 };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var user = new StackPanel { Orientation = Orientation.Horizontal };
        var avatar = Ui.Avatar(32);
        avatar.Margin = new Thickness(0, 0, 10, 0);
        user.Children.Add(avatar);
        var name = Ui.Text(UserInfo.Name, 13.5, FontWeights.Medium);
        name.VerticalAlignment = VerticalAlignment.Center;
        user.Children.Add(name);
        var userBtn = Ui.HoverBox(user, new Thickness(8, 6, 12, 6), 20);
        userBtn.HorizontalAlignment = HorizontalAlignment.Left;
        userBtn.VerticalAlignment = VerticalAlignment.Center;
        userBtn.Margin = new Thickness(16, 0, 0, 0);
        userBtn.MouseLeftButtonUp += (_, e) =>
        {
            new MacMenu()
                .Item(L.T("Учётная запись"), () => RunAfterDismiss(() => ShellActions.Open("ms-settings:yourinfo")))
                .Item(L.T("Сменить аватарку"), () => RunAfterDismiss(() => ShellActions.Open("ms-settings:yourinfo")))
                .Separator()
                .Item(L.T("Заблокировать"), () => RunAfterDismiss(PowerActions.Lock))
                .Item(L.T("Выйти из системы"), () => RunAfterDismiss(() => Launcher.ConfirmPower(L.T("Выйти из системы?"), PowerActions.SignOut)))
                .ShowAbove(userBtn);
            e.Handled = true;
        };
        g.Children.Add(userBtn);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        buttons.Children.Add(RoundButton("\uE740", L.T("Во весь экран / окном"), _ =>
        {
            S.Layout = S.Layout == "full" ? "menu" : "full";
            SettingsStore.SaveSoon();
            ApplyMode();
            Place();
            ShowPage();
        }));
        buttons.Children.Add(RoundButton("\uE8B7", L.T("Проводник"), _ => RunAfterDismiss(() => Finder.Finder.Open())));
        buttons.Children.Add(RoundButton("\uE713", L.T("Параметры Windows"), _ => RunAfterDismiss(() => ShellActions.Open("ms-settings:"))));
        buttons.Children.Add(RoundButton("\uE771", L.T("Настройки WinStyler"), _ => RunAfterDismiss(() => Shell.OpenSettings("start"))));
        buttons.Children.Add(RoundButton("\uE7E8", L.T("Питание"), b =>
        {
            new MacMenu()
                .Item(L.T("Сон"), () => RunAfterDismiss(PowerActions.Sleep))
                .Item(L.T("Заблокировать"), () => RunAfterDismiss(PowerActions.Lock))
                .Separator()
                .Item(L.T("Перезагрузить…"), () => RunAfterDismiss(() => Launcher.ConfirmPower(L.T("Перезагрузить компьютер?"), PowerActions.Restart)))
                .Item(L.T("Выключить…"), () => RunAfterDismiss(() => Launcher.ConfirmPower(L.T("Выключить компьютер?"), PowerActions.ShutDown)))
                .ShowAbove(b);
        }));
        Grid.SetColumn(buttons, 1);
        g.Children.Add(buttons);

        var border = new Border { Child = g, BorderThickness = new Thickness(0, 1, 0, 0), CornerRadius = new CornerRadius(0, 0, 16, 16) };
        border.SetResourceReference(Border.BorderBrushProperty, "Glass.Separator");
        border.SetResourceReference(Border.BackgroundProperty, "Glass.Module");
        return border;
    }

    private static FrameworkElement RoundButton(string glyph, string tip, Action<FrameworkElement> click)
    {
        var b = Ui.HoverBox(Ui.Glyph(glyph, 15), new Thickness(0), 18);
        b.Width = 36;
        b.Height = 36;
        b.Margin = new Thickness(4, 0, 0, 0);
        b.ToolTip = tip;
        b.MouseLeftButtonUp += (_, e) => { click(b); e.Handled = true; };
        return b;
    }

    // ---------- WinAPI для виджета «Система» ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}
