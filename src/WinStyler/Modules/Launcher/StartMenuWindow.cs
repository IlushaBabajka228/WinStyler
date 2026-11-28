using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WinStyler.Core.Controls;
using WinStyler.Core.Localization;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Modules.Finder;

namespace WinStyler.Modules.Launcher;

/// <summary>
/// Свой «Пуск»: поиск сверху, приветствие и часы, закреплённые программы (можно перетаскивать),
/// недавние файлы, быстрые папки, все программы по алфавиту и кнопки питания внизу.
/// </summary>
public sealed class StartMenuWindow : LauncherWindow
{
    private const double MenuWidth = 760, MenuHeight = 660;

    private readonly TextBox _box;
    private readonly TextBlock _placeholder;
    private readonly ContentControl _page = new();
    private readonly ResultsView _results = new();
    private readonly SearchSession _session;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(5) };
    private TextBlock? _time, _date, _greeting;
    private FrameworkElement? _home;
    private bool _allApps;

    private static StartSettings S => SettingsStore.Current.Start;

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
        var lens = Ui.Glyph("", 15);
        lens.SetResourceReference(TextBlock.ForegroundProperty, "Glass.SubText");
        lens.Margin = new Thickness(14, 1, 10, 0);
        field.Children.Add(lens);
        var texts = new Grid();
        texts.Children.Add(_placeholder);
        texts.Children.Add(_box);
        Grid.SetColumn(texts, 1);
        field.Children.Add(texts);

        var search = new Border { Height = 40, CornerRadius = new CornerRadius(10), Child = field, Margin = new Thickness(24, 22, 24, 6) };
        search.SetResourceReference(Border.BackgroundProperty, "Glass.Control");
        search.MouseLeftButtonDown += (_, _) => _box.Focus();

        // ----- Низ: пользователь и питание -----
        var footer = Footer();

        var root = new DockPanel();
        DockPanel.SetDock(search, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(search);
        root.Children.Add(footer);
        root.Children.Add(_page);
        Body.Content = root;

        _results.Margin = new Thickness(16, 6, 16, 6);
        _session = new SearchSession(_results);
        _box.TextChanged += (_, _) => OnQuery();
        _box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && _box.SelectionLength > 0) return;
            if (_box.Text.Length > 0 && _results.HandleKey(e)) e.Handled = true;
        };
        _results.Chosen += (r, reveal) =>
        {
            if (reveal && r.RevealPath != null) RunAfterDismiss(() => Launcher.Reveal(r.RevealPath));
            else if (r.Kind == ResultKind.Calc) { r.Open(); Dismiss(); }
            else RunAfterDismiss(r.Open);
        };

        _clock.Tick += (_, _) => UpdateClock();
        Action onApps = () => Dispatcher.BeginInvoke(() => { if (IsVisible && _box.Text.Length == 0) ShowPage(); });
        AppCatalog.Updated += onApps;
        Closed += (_, _) => AppCatalog.Updated -= onApps;
    }

    // ---------- Показ ----------

    protected override void OnPresent()
    {
        AppCatalog.RefreshAsync();
        _box.Clear();
        _allApps = false;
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
        if (_allApps) { _allApps = false; ShowPage(); return false; }
        return true;
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _box.Focus();
        Keyboard.Focus(_box);
    }

    protected override void Place()
    {
        var work = SystemParameters.WorkArea;
        var d = SettingsStore.Current.Dock;
        Height = Math.Min(MenuHeight, work.Height - 24);
        double gap = 12;
        switch (d.Position)
        {
            case DockPosition.Left:
                Left = work.Left + gap + (d.AutoHide ? d.IconSize + 28 : 0);
                Top = work.Top + (work.Height - Height) / 2;
                break;
            case DockPosition.Right:
                Left = work.Right - Width - gap - (d.AutoHide ? d.IconSize + 28 : 0);
                Top = work.Top + (work.Height - Height) / 2;
                break;
            default:
                Left = work.Left + (work.Width - Width) / 2;
                Top = work.Bottom - Height - gap - (d.AutoHide ? d.IconSize + 28 : 0);
                break;
        }
    }

    private void OnQuery()
    {
        _placeholder.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_box.Text.Trim().Length == 0)
        {
            _session.Cancel();
            ShowPage();
            return;
        }
        if (_page.Content != _results) _page.Content = _results;
        _session.Update(_box.Text);
    }

    private void ShowPage()
    {
        if (_box.Text.Trim().Length > 0) return;
        _page.Content = _allApps ? AllAppsPage() : (_home = HomePage());
        UpdateClock();
    }

    // ---------- Главная ----------

    private FrameworkElement HomePage()
    {
        var panel = new StackPanel { Margin = new Thickness(24, 14, 24, 8) };

        // Приветствие и часы
        var head = new Grid { Margin = new Thickness(4, 0, 4, 16) };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var hello = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _greeting = Ui.Text("", 22, FontWeights.SemiBold);
        _date = Ui.Text("", 13, null, "Glass.SubText");
        hello.Children.Add(_greeting);
        hello.Children.Add(_date);
        head.Children.Add(hello);
        _time = Ui.Text("", 40, FontWeights.Light);
        _time.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_time, 1);
        head.Children.Add(_time);
        panel.Children.Add(head);

        // Закреплённые
        panel.Children.Add(SectionHeader(L.T("Закреплённые"), L.T("Все программы"), () => { _allApps = true; ShowPage(); }));
        var pinned = Launcher.Pinned();
        var grid = new UniformGrid { Columns = 6, Margin = new Thickness(0, 4, 0, 10) };
        if (pinned.Count == 0)
        {
            var empty = Ui.Text(AppCatalog.Apps.Count == 0 ? L.T("Загружаю программы…") : L.T("Закрепите программы из списка «Все программы» (правый клик)."), 12.5, null, "Glass.SubText");
            empty.Margin = new Thickness(6, 14, 6, 24);
            panel.Children.Add(empty);
        }
        else
        {
            for (int i = 0; i < Math.Min(pinned.Count, 18); i++) grid.Children.Add(Tile(pinned[i], i));
            panel.Children.Add(grid);
        }

        // Недавние файлы
        if (S.ShowRecent)
        {
            panel.Children.Add(SectionHeader(L.T("Недавние"), L.T("Ещё"), () => RunAfterDismiss(() => Finder.Finder.Open(Places.Recent))));
            var recent = new UniformGrid { Columns = 2, Margin = new Thickness(0, 4, 0, 10) };
            panel.Children.Add(recent);
            LoadRecent(recent);
        }

        // Быстрые папки
        var chips = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var (name, path, glyph, color) in QuickFolders())
            chips.Children.Add(Chip(name, glyph, color, () => RunAfterDismiss(() => Launcher.OpenFolder(path))));
        panel.Children.Add(chips);

        return new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false,
        };
    }

    private static IEnumerable<(string, string, string, string)> QuickFolders()
    {
        yield return (L.T("Загрузки"), Places.Downloads, "", "#0A84FF");
        yield return (L.T("Документы"), Places.Documents, "", "#5E5CE6");
        yield return (L.T("Рабочий стол"), Places.Desktop, "", "#30B0C7");
        yield return (L.T("Изображения"), Places.Pictures, "", "#FF9F0A");
        yield return (L.T("Музыка"), Places.Music, "", "#FF375F");
        yield return (L.T("Видео"), Places.Videos, "", "#BF5AF2");
    }

    private FrameworkElement SectionHeader(string title, string? link, Action? onLink)
    {
        var g = new Grid { Margin = new Thickness(4, 0, 4, 2) };
        g.Children.Add(Ui.Text(title, 14, FontWeights.SemiBold));
        if (link != null && onLink != null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(Ui.Text(link, 12));
            var chevron = Ui.Glyph("", 9);
            chevron.Margin = new Thickness(6, 1, 0, 0);
            sp.Children.Add(chevron);
            var btn = Ui.HoverBox(sp, new Thickness(10, 4, 8, 4), 6);
            btn.SetResourceReference(Border.BackgroundProperty, "Glass.Control");
            btn.MouseEnter += (_, _) => btn.SetResourceReference(Border.BackgroundProperty, "Glass.Active");
            btn.MouseLeave += (_, _) => btn.SetResourceReference(Border.BackgroundProperty, "Glass.Control");
            btn.HorizontalAlignment = HorizontalAlignment.Right;
            btn.MouseLeftButtonUp += (_, e) => { onLink(); e.Handled = true; };
            g.Children.Add(btn);
        }
        return g;
    }

    // ----- Плитка закреплённой программы -----

    private Point? _dragStart;

    private FrameworkElement Tile(AppEntry app, int index)
    {
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var img = Ui.IconFor(SearchEngine.AppResult(app), 50);
        img.HorizontalAlignment = HorizontalAlignment.Center;
        sp.Children.Add(img);
        var name = Ui.Text(app.Name, 12);
        name.TextAlignment = TextAlignment.Center;
        name.HorizontalAlignment = HorizontalAlignment.Center;
        name.MaxWidth = 98;
        name.Margin = new Thickness(0, 6, 0, 0);
        sp.Children.Add(name);

        var box = Ui.HoverBox(sp, new Thickness(4, 10, 4, 8), 10);
        box.ToolTip = app.Name;
        box.AllowDrop = true;
        box.MouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(this);
        box.MouseMove += (_, e) =>
        {
            if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - start.X) < 6 && Math.Abs(p.Y - start.Y) < 6) return;
            _dragStart = null;
            box.Opacity = 0.4;
            DragDrop.DoDragDrop(box, new DataObject("WinStyler.Pinned", app.Id), DragDropEffects.Move);
            box.Opacity = 1;
        };
        box.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent("WinStyler.Pinned") ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        box.Drop += (_, e) =>
        {
            if (e.Data.GetData("WinStyler.Pinned") is string id && !id.Equals(app.Id, StringComparison.OrdinalIgnoreCase))
            {
                Launcher.MovePinned(id, index);
                ShowPage();
            }
            e.Handled = true;
        };
        box.MouseLeftButtonUp += (_, e) =>
        {
            if (_dragStart == null) return;
            _dragStart = null;
            RunAfterDismiss(() => Launcher.Launch(app));
            e.Handled = true;
        };
        box.MouseRightButtonUp += (_, e) =>
        {
            AppMenu(app, box, pinned: true);
            e.Handled = true;
        };
        return box;
    }

    private void AppMenu(AppEntry app, FrameworkElement anchor, bool pinned)
    {
        var m = new MacMenu();
        m.Item(L.T("Открыть"), () => RunAfterDismiss(() => Launcher.Launch(app)));
        m.Item(L.T("Запустить от имени администратора"), () => RunAfterDismiss(() => Launcher.Launch(app, admin: true)));
        m.Separator();
        bool isPinned = pinned || Launcher.IsPinned(app);
        m.Item(isPinned ? L.T("Открепить от «Пуска»") : L.T("Закрепить в «Пуске»"), () =>
        {
            Launcher.Pin(app, !isPinned);
            ShowPage();
        });
        if (Launcher.CanAddToDock(app)) m.Item(L.T("Добавить в Dock"), () => Launcher.AddToDock(app));
        if (AppCatalog.FilePath(app) is { } file) m.Item(L.T("Показать в папке"), () => RunAfterDismiss(() => Launcher.Reveal(file)));
        m.ShowAtCursor(anchor);
    }

    // ----- Недавние файлы -----

    private void LoadRecent(UniformGrid target)
    {
        var dispatcher = Dispatcher;
        Task.Run(() =>
        {
            var files = new List<string>();
            try
            {
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var lnk in new DirectoryInfo(dir).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTime).Take(60))
                {
                    if (AppIdentity.ResolveShortcut(lnk.FullName) is not { } t || !seen.Add(t) || !File.Exists(t)) continue;
                    files.Add(t);
                    if (files.Count >= 6) break;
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

        var row = Ui.HoverBox(g, new Thickness(8, 6, 8, 6));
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
        if (t.Date == now.Date) return L.F("Сегодня, {0}", t.ToString("t", L.Culture));
        if (t.Date == now.Date.AddDays(-1)) return L.F("Вчера, {0}", t.ToString("t", L.Culture));
        return t.ToString(t.Year == now.Year ? "d MMMM" : "d MMMM yyyy", L.Culture);
    }

    private FrameworkElement Chip(string text, string glyph, string color, Action click)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var g = Ui.Glyph(glyph, 13, Ui.BrushOf(color));
        g.Margin = new Thickness(0, 1, 8, 0);
        sp.Children.Add(g);
        sp.Children.Add(Ui.Text(text, 12.5));
        var b = Ui.HoverBox(sp, new Thickness(12, 7, 14, 7), 16);
        b.SetResourceReference(Border.BackgroundProperty, "Glass.Control");
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "Glass.Active");
        b.MouseLeave += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "Glass.Control");
        b.Margin = new Thickness(0, 0, 8, 8);
        b.MouseLeftButtonUp += (_, e) => { click(); e.Handled = true; };
        return b;
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        if (_time != null) _time.Text = now.ToString("t", L.Culture);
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
        var root = new DockPanel { Margin = new Thickness(24, 10, 24, 6) };

        var top = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        var back = new StackPanel { Orientation = Orientation.Horizontal };
        var chevron = Ui.Glyph("", 10);
        chevron.Margin = new Thickness(0, 1, 6, 0);
        back.Children.Add(chevron);
        back.Children.Add(Ui.Text(L.T("Назад"), 12));
        var backBtn = Ui.HoverBox(back, new Thickness(8, 4, 10, 4), 6);
        backBtn.SetResourceReference(Border.BackgroundProperty, "Glass.Control");
        backBtn.MouseEnter += (_, _) => backBtn.SetResourceReference(Border.BackgroundProperty, "Glass.Active");
        backBtn.MouseLeave += (_, _) => backBtn.SetResourceReference(Border.BackgroundProperty, "Glass.Control");
        backBtn.HorizontalAlignment = HorizontalAlignment.Right;
        backBtn.MouseLeftButtonUp += (_, e) => { _allApps = false; ShowPage(); e.Handled = true; };
        var title = Ui.Text(L.T("Все программы"), 14, FontWeights.SemiBold);
        title.Margin = new Thickness(4, 0, 0, 0);
        title.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(title);
        top.Children.Add(backBtn);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var list = new StackPanel();
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        var letters = new Dictionary<string, FrameworkElement>();

        // Буквы справа — быстрый переход
        // Букв бывает много (русские + латинские) — не влезают в одну колонку, переносятся во вторую.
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

        string? current = null;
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
            }
            list.Children.Add(AppRow(app));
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
        sp.Children.Add(name);
        if (Launcher.IsPinned(app))
        {
            var pin = Ui.Glyph("", 11);
            pin.SetResourceReference(TextBlock.ForegroundProperty, "Glass.SubText");
            pin.Margin = new Thickness(8, 1, 0, 0);
            sp.Children.Add(pin);
        }
        var row = Ui.HoverBox(sp, new Thickness(10, 4, 10, 4));
        row.MouseLeftButtonUp += (_, e) => { RunAfterDismiss(() => Launcher.Launch(app)); e.Handled = true; };
        row.MouseRightButtonUp += (_, e) => { AppMenu(app, row, pinned: false); e.Handled = true; };
        return row;
    }

    // ---------- Низ ----------

    private FrameworkElement Footer()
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
        buttons.Children.Add(RoundButton("", L.T("Проводник"), b => RunAfterDismiss(() => Finder.Finder.Open())));
        buttons.Children.Add(RoundButton("", L.T("Параметры Windows"), b => RunAfterDismiss(() => ShellActions.Open("ms-settings:"))));
        buttons.Children.Add(RoundButton("", L.T("Настройки WinStyler"), b => RunAfterDismiss(() => Shell.OpenSettings())));
        buttons.Children.Add(RoundButton("", L.T("Питание"), b =>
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
}
