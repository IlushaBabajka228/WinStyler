using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using WinStyler.Core.Controls;
using WinStyler.Core.Icons;
using WinStyler.Core.Localization;
using WinStyler.Core.Optimizer;
using WinStyler.Core.Theming;

namespace WinStyler.SettingsUi.Optimizer;

/// <summary>Мелкие детали страниц оптимизатора — из тех же стилей и цветов, что остальные настройки.</summary>
internal static class Ui
{
    public const string Green = "#34C759", Yellow = "#FF9F0A", Red = "#FF453A", Blue = "#0A84FF", Gray = "#8E8E93";

    public static TextBlock Text(string text, double size = 13.5, bool sub = false, bool bold = false) => new TextBlock
    {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
    }.WithResource(TextBlock.ForegroundProperty, sub ? "Theme.SubText" : "Theme.Text");

    public static TextBlock Hint(string text) => new() { Text = text, Style = SettingsPage.Res<Style>("Hint") };
    public static TextBlock Section(string text) => new() { Text = text, Style = SettingsPage.Res<Style>("SectionTitle") };

    public static Button Button(string text, Action click, bool accent = false, string? name = null)
    {
        var b = new Button { Content = text, Style = SettingsPage.Res<Style>(accent ? "AccentButton" : "MacButton"), VerticalAlignment = VerticalAlignment.Center };
        if (name != null) AutomationProperties.SetName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Кнопка без фона — для второстепенных действий.</summary>
    public static Button Link(string text, Action click)
    {
        var b = Button(text, click);
        b.Background = Brushes.Transparent;
        b.Padding = new Thickness(8, 5, 8, 5);
        return b.WithResource(Control.ForegroundProperty, "Theme.Accent");
    }

    /// <summary>Галочка для выбора нескольких строк.</summary>
    public static CheckBox Check(string name, bool on, Action<bool> set)
    {
        var c = new CheckBox { IsChecked = on, Style = SettingsPage.Res<Style>("MacCheck") };
        AutomationProperties.SetName(c, name);
        // Не Click: экранный диктор переключает без него.
        c.Checked += (_, _) => set(true);
        c.Unchecked += (_, _) => set(false);
        return c;
    }

    public static CheckBox Toggle(string name, bool on, Action<bool> set)
    {
        var c = new CheckBox { IsChecked = on, Style = SettingsPage.Res<Style>("MacToggle") };
        AutomationProperties.SetName(c, name);
        // Не Click: экранный диктор переключает без него.
        c.Checked += (_, _) => set(true);
        c.Unchecked += (_, _) => set(false);
        return c;
    }

    /// <summary>Кнопка-выбор ⌃⌄ с меню.</summary>
    public static Button Picker<T>(string name, (string Label, T Value)[] options, T current, Action<T> set)
    {
        var b = new Button { Style = SettingsPage.Res<Style>("Picker"), Content = options.FirstOrDefault(o => Equals(o.Value, current)).Label ?? "" };
        AutomationProperties.SetName(b, name + ": " + b.Content);
        b.Click += (_, _) =>
        {
            var menu = new MacMenu();
            foreach (var (label, value) in options) menu.Item(label, () => { if (!Equals(value, current)) set(value); }, check: Equals(value, current));
            menu.ShowBelow(b, 4, alignRight: true);
        };
        return b;
    }

    public static TextBlock Glyph(string glyph, double size, Brush brush) => new()
    {
        Text = glyph, FontSize = size, Foreground = brush, FontFamily = SettingsPage.Res<FontFamily>("IconFont"),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    public static Border Tile(string glyph, string color, double size = 30) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.24), Background = new SolidColorBrush(ThemeManager.Hex(color)),
        VerticalAlignment = VerticalAlignment.Top, Child = Glyph(glyph, size * 0.5, Brushes.White),
    };

    /// <summary>Подпись-метка: бледная подложка и текст того же цвета, читаемый в обеих темах.</summary>
    public static Border Badge(string text, string color)
    {
        var c = ThemeManager.Hex(color);
        Color Mix(Color to, double k) => Color.FromRgb((byte)(c.R + (to.R - c.R) * k), (byte)(c.G + (to.G - c.G) * k), (byte)(c.B + (to.B - c.B) * k));
        return new Border
        {
            CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(0x2E, c.R, c.G, c.B)),
            Child = new TextBlock { Text = text, FontSize = 11, Foreground = new SolidColorBrush(ThemeManager.IsDark ? Mix(Colors.White, 0.35) : Mix(Colors.Black, 0.45)) },
        };
    }

    /// <summary>Объём памяти: её, в отличие от дисков, продают двоичными гигабайтами — 4, 8, 16.</summary>
    public static string Ram(long bytes) => bytes > 0 ? L.F("{0} ГБ", Math.Round(bytes / 1073741824.0)) : "—";

    public static Border RiskBadge(RiskLevel r) => r switch
    {
        RiskLevel.Green => Badge(L.T("Можно отключить"), Green),
        RiskLevel.Yellow => Badge(L.T("С осторожностью"), Yellow),
        _ => Badge(L.T("Не трогать"), Red),
    };

    /// <summary>Строка: слева значок, посередине название с метками и пояснения, справа управление.</summary>
    public static Grid Row(FrameworkElement? left, string title, IEnumerable<UIElement>? badges, IEnumerable<string> lines, FrameworkElement? right, FrameworkElement? check = null)
    {
        var g = new Grid();
        for (int i = 0; i < 4; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        void Put(FrameworkElement? e, int col, Thickness margin)
        {
            if (e == null) return;
            e.Margin = margin;
            Grid.SetColumn(e, col);
            g.Children.Add(e);
        }
        Put(check, 0, new Thickness(0, 0, 12, 0));
        Put(left, 1, new Thickness(0, 0, 12, 0));
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var head = new WrapPanel();
        var name = Text(title);
        name.Margin = new Thickness(0, 0, 8, 0);
        head.Children.Add(name);
        foreach (var b in badges ?? Array.Empty<UIElement>())
        {
            // Отступ справа, а не слева: метка, перенесённая на новую строку, встаёт ровно под названием.
            if (b is FrameworkElement f) f.Margin = new Thickness(0, 0, 8, 0);
            head.Children.Add(b);
        }
        texts.Children.Add(head);
        foreach (var l in lines) if (l.Length > 0) texts.Children.Add(Hint(l));
        Put(texts, 2, new Thickness(0, 0, 14, 0));
        if (right != null) right.VerticalAlignment = VerticalAlignment.Center;
        Put(right, 3, new Thickness(0));
        return g;
    }

    /// <summary>Карточка со строками.</summary>
    public static Border Card(IEnumerable<UIElement> rows)
    {
        var list = rows.ToList();
        var sp = new StackPanel();
        for (int i = 0; i < list.Count; i++) sp.Children.Add(new Border { Style = SettingsPage.Res<Style>(i == list.Count - 1 ? "RowLast" : "Row"), Child = list[i] });
        return new Border { Style = SettingsPage.Res<Style>("Card"), Child = sp };
    }

    public static Border Card(params UIElement[] rows) => Card((IEnumerable<UIElement>)rows);

    public static StackPanel Horizontal(params UIElement?[] items)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var i in items)
        {
            if (i == null) continue;
            if (sp.Children.Count > 0 && i is FrameworkElement f && f.Margin == default) f.Margin = new Thickness(8, 0, 0, 0);
            sp.Children.Add(i);
        }
        return sp;
    }

    public static (string Glyph, string Color) State(HealthState s) => s switch
    {
        HealthState.Good => ("\uE73E", Green), HealthState.Attention => ("\uE7BA", Yellow), _ => ("\uE783", Red),
    };

    /// <summary>Крутящаяся дуга ожидания.</summary>
    public static FrameworkElement Spinner(double size = 28)
    {
        double r = size / 2 - 2;
        var arc = new System.Windows.Shapes.Path
        {
            Width = size, Height = size, StrokeThickness = 3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Data = new PathGeometry(new[] { new PathFigure(new Point(size / 2, 2), new PathSegment[] { new ArcSegment(new Point(2, size / 2), new Size(r, r), 0, true, SweepDirection.Clockwise, true) }, false) }),
            RenderTransformOrigin = new Point(0.5, 0.5), HorizontalAlignment = HorizontalAlignment.Center,
        }.WithResource(Shape.StrokeProperty, "Theme.Accent");
        var turn = new RotateTransform();
        arc.RenderTransform = turn;
        // Анимация живёт, только пока дугу видно.
        arc.Loaded += (_, _) => turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
        arc.Unloaded += (_, _) => turn.BeginAnimation(RotateTransform.AngleProperty, null);
        return arc;
    }
}

/// <summary>Значки программ: грузятся по одному в фоне, чтобы список открывался сразу.</summary>
internal static class OptimizerIcons
{
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly BlockingCollection<(string Path, Dispatcher Back, Action<ImageSource?> Done)> Queue = new();
    private static bool _started;

    public static void Clear() => Cache.Clear();

    /// <summary>Значок; пока не загрузился или его нет — цветная плитка с первой буквой.</summary>
    public static FrameworkElement Make(string path, string name, double size = 30)
    {
        var host = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        string[] colors = { "#0A84FF", "#30B0C7", "#5E5CE6", "#BF5AF2", "#FF9F0A", "#34C759", "#8E8E93", "#FF375F" };
        string letter = name.FirstOrDefault(char.IsLetterOrDigit) is var ch && ch != 0 ? char.ToUpper(ch).ToString() : "?";
        var tile = Ui.Tile("", colors[(int)((uint)name.Aggregate(17, (h, c) => h * 31 + c) % colors.Length)], size);
        tile.Child = new TextBlock { Text = letter, Foreground = Brushes.White, FontSize = size * 0.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        host.Children.Add(tile);

        if (Normalize(path) is not { } file) return host;
        void Set(ImageSource? img)
        {
            if (img == null) return;
            host.Children.Clear();
            var view = new Image { Source = img, Width = size, Height = size };
            RenderOptions.SetBitmapScalingMode(view, BitmapScalingMode.HighQuality);
            host.Children.Add(view);
        }
        if (Cache.TryGetValue(file, out var ready)) { Set(ready); return host; }
        Start();
        Queue.Add((file, host.Dispatcher, img => { Cache[file] = img; Set(img); }));
        return host;
    }

    private static string? Normalize(string path)
    {
        if (path.Length == 0) return null;
        if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return path;
        try
        {
            string full = System.IO.Path.GetFullPath(path);
            // У .dll и .msi Windows даёт общий значок «файл» — он только путает.
            return System.IO.Path.GetExtension(full).ToLowerInvariant() is ".exe" or ".ico" or ".lnk" && File.Exists(full) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private static void Start()
    {
        if (_started) return;
        _started = true;
        var t = new Thread(() =>
        {
            foreach (var (path, back, done) in Queue.GetConsumingEnumerable())
            {
                ImageSource? img = null;
                // Первый ответ Windows бывает «ещё не готово» — переспрашиваем.
                for (int i = 0; i < 3 && img == null; i++)
                {
                    if (i > 0) Thread.Sleep(60);
                    try { img = IconLoader.Load(path, 64); } catch { /* значка нет — останется буква */ }
                }
                back.BeginInvoke(() => done(img));
            }
        }) { IsBackground = true, Name = "OptimizerIcons", Priority = ThreadPriority.BelowNormal };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }
}

/// <summary>Ход операций поверх окна настроек: закрывает страницы, чтобы ничего не нажали посреди изменений.</summary>
internal sealed class RunOverlay
{
    private readonly Grid _root;
    private readonly Border _shade;
    private readonly TextBlock _what, _count;
    private readonly Border _fill = new() { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    private readonly Button _stop;
    private const double BarWidth = 320;

    public RunOverlay(Window owner, string title, Action cancel)
    {
        _root = (Grid)owner.Content;
        var panel = new StackPanel { Width = BarWidth };
        panel.Children.Add(Ui.Spinner());
        var head = Ui.Text(title, 15, bold: true);
        head.TextAlignment = TextAlignment.Center;
        head.Margin = new Thickness(0, 14, 0, 4);
        panel.Children.Add(head);
        _what = Ui.Text(L.T("Подготовка…"), 12.5, sub: true);
        _what.TextAlignment = TextAlignment.Center;
        _what.MinHeight = 34;
        panel.Children.Add(_what);
        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 10, 0, 6), Child = _fill }.WithResource(Border.BackgroundProperty, "Theme.SliderTrack");
        _fill.SetResourceReference(Border.BackgroundProperty, "Theme.Accent");
        panel.Children.Add(track);
        _count = Ui.Text("", 12, sub: true);
        _count.TextAlignment = TextAlignment.Center;
        panel.Children.Add(_count);
        _stop = Ui.Button(L.T("Остановить"), () => { });
        _stop.HorizontalAlignment = HorizontalAlignment.Center;
        _stop.Margin = new Thickness(0, 14, 0, 0);
        _stop.Click += (_, _) =>
        {
            _stop.IsEnabled = false;
            _stop.Content = L.T("Остановлюсь после текущего шага…");
            cancel();
        };
        panel.Children.Add(_stop);

        var card = new Border { Child = panel, Padding = new Thickness(28, 24, 28, 22), CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            .WithResource(Border.BackgroundProperty, "Theme.CardBg").WithResource(Border.BorderBrushProperty, "Theme.Separator");
        _shade = new Border { Child = card, Background = new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0)), Opacity = 0 };
        Grid.SetColumnSpan(_shade, Math.Max(1, _root.ColumnDefinitions.Count));
        _root.Children.Add(_shade);
        _shade.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
    }

    public void Show(OpProgress p)
    {
        _what.Text = p.Op.Kind switch
        {
            OpKind.UninstallProgram => L.F("{0}: следуйте указаниям программы удаления, если она откроется", p.Op.Title),
            OpKind.RestorePoint => L.T("Создаю точку восстановления Windows, это может занять минуту"),
            OpKind.Feature or OpKind.Capability => L.F("{0}: Windows меняет компонент, это может занять несколько минут", p.Op.Title),
            _ => p.Op.Title,
        };
        _count.Text = p.Total > 1 ? L.F("{0} из {1}", p.Index + 1, p.Total) : "";
        double to = BarWidth * Math.Clamp((p.Index + (p.Percent ?? 0)) / p.Total, 0, 1);
        _fill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(Math.Max(to, 6), TimeSpan.FromMilliseconds(200)));
    }

    public void Finishing()
    {
        _what.Text = L.T("Проверяю, что получилось…");
        _count.Text = "";
        _stop.Visibility = Visibility.Hidden;
        _fill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(BarWidth, TimeSpan.FromMilliseconds(200)));
    }

    public void Close()
    {
        _shade.IsHitTestVisible = false;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) => _root.Children.Remove(_shade);
        _shade.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}

/// <summary>Короткое сообщение внизу окна, исчезает само.</summary>
internal static class Toast
{
    public static void Show(Window owner, string text, double seconds)
    {
        var root = (Grid)owner.Content;
        var icon = Ui.Glyph("\uE73E", 13, new SolidColorBrush(ThemeManager.Hex(Ui.Green)));
        icon.Margin = new Thickness(0, 0, 10, 0);
        var label = Ui.Text(text, 13);
        label.MaxWidth = 460;
        var box = new Border
        {
            Child = Ui.Horizontal(icon, label), Padding = new Thickness(16, 10, 18, 11), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 76), IsHitTestVisible = false,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 22, ShadowDepth = 3, Opacity = 0.28 },
        }.WithResource(Border.BackgroundProperty, "Theme.CardBg").WithResource(Border.BorderBrushProperty, "Theme.Separator");
        AutomationProperties.SetLiveSetting(label, AutomationLiveSetting.Polite);
        Grid.SetColumn(box, root.ColumnDefinitions.Count - 1);
        root.Children.Add(box);
        var show = new DoubleAnimationUsingKeyFrames();
        show.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        show.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.2))));
        show.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds))));
        show.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds + 0.4))));
        show.Completed += (_, _) => root.Children.Remove(box);
        box.BeginAnimation(UIElement.OpacityProperty, show);
    }
}

/// <summary>Общий каркас страницы: заголовок, «Проверить заново», ожидание, содержимое и нижняя панель с действием.</summary>
internal abstract class OptimizerPage : Grid
{
    private readonly StackPanel _head = new() { Margin = new Thickness(30, 24, 30, 0), MaxWidth = 760 };
    private readonly Button _again;
    private readonly ContentControl _host = new() { Focusable = false };
    private readonly Border _footer = new() { BorderThickness = new Thickness(0, 1, 0, 0), Visibility = Visibility.Collapsed };
    private readonly StackPanel _panel = new() { Margin = new Thickness(30, 0, 30, 30), MaxWidth = 760 };
    private readonly ScrollViewer _scroll;
    private TextBlock? _stage;
    private Snapshot? _shown;

    protected static OptimizerEngine Engine => OptimizerHub.Engine;
    protected Window Owner => Window.GetWindow(this)!;

    protected OptimizerPage(string title, string hint)
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _scroll = new ScrollViewer { Content = _panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };

        // Полоса прокрутки отнимает место справа: сдвигаем поле, чтобы карточки всегда кончались там же, где кнопки сверху и снизу.
        _scroll.ScrollChanged += (_, _) =>
        {
            double right = _scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible ? Math.Max(0, 30 - (_scroll.ActualWidth - _scroll.ViewportWidth)) : 30;
            if (_panel.Margin.Right != right) _panel.Margin = new Thickness(30, 0, right, 30);
        };

        _again = Ui.Button(L.T("Проверить заново"), () => _ = OptimizerHub.ScanAsync(ScanPart.All));
        _again.VerticalAlignment = VerticalAlignment.Top;
        var row = new DockPanel();
        DockPanel.SetDock(_again, Dock.Right);
        row.Children.Add(_again);
        row.Children.Add(new TextBlock { Text = title, Style = SettingsPage.Res<Style>("PageTitle"), Margin = new Thickness(2, 0, 12, 4) });
        _head.Children.Add(row);
        var sub = Ui.Hint(hint);
        sub.Margin = new Thickness(2, 0, 0, 14);
        _head.Children.Add(sub);
        if (Engine.System.IsMock)
        {
            var mock = Ui.Badge(L.T("Тестовый режим: Windows выдуманная, настоящая не меняется"), Ui.Yellow);
            mock.HorizontalAlignment = HorizontalAlignment.Left;
            mock.Margin = new Thickness(2, 0, 0, 14);
            _head.Children.Add(mock);
        }
        Children.Add(_head);
        SetRow(_host, 1);
        Children.Add(_host);
        SetRow(_footer, 2);
        _footer.SetResourceReference(Border.BorderBrushProperty, "Theme.Separator");
        Children.Add(_footer);

        Loaded += (_, _) =>
        {
            OptimizerHub.Changed -= Refresh;
            OptimizerHub.Changed += Refresh;
            Refresh();
            OptimizerHub.Need();
        };
        Unloaded += (_, _) => OptimizerHub.Changed -= Refresh;
    }

    private void Refresh()
    {
        _again.IsEnabled = !OptimizerHub.Scanning;
        _again.Content = OptimizerHub.Scanning ? L.T("Проверяю…") : L.T("Проверить заново");
        if (OptimizerHub.Snap is not { } snap)
        {
            if (_stage == null)
            {
                _stage = Ui.Text("", 12.5, sub: true);
                _stage.TextAlignment = TextAlignment.Center;
                _stage.Margin = new Thickness(0, 12, 0, 0);
                var wait = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 80) };
                wait.Children.Add(Ui.Spinner());
                wait.Children.Add(_stage);
                _host.Content = wait;
            }
            _stage.Text = L.T("Смотрю, что есть в Windows") + (OptimizerHub.Stage.Length > 0 ? ": " + OptimizerHub.Stage : "…");
            return;
        }
        if (ReferenceEquals(_shown, snap)) return;
        bool first = _shown == null;
        _shown = snap;
        _stage = null;
        OnSnapshot(snap);
        Render();
        if (first && _host.Content is UIElement e) e.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
    }

    /// <summary>Пришли новые данные (до перерисовки).</summary>
    protected virtual void OnSnapshot(Snapshot s) { }

    /// <summary>Перерисовать; прокрутка остаётся на месте.</summary>
    protected void Render()
    {
        if (_shown is not { } snap) return;
        _panel.Children.Clear();
        foreach (var e in snap.Errors.Where(e => Parts.HasFlag(e.Part)))
        {
            var warn = Ui.Row(Ui.Tile("\uE7BA", Ui.Yellow, 26), L.T("Часть данных не прочиталась"), null, new[] { e.Text }, null);
            _panel.Children.Add(Ui.Card(warn));
        }
        Build(snap, _panel);
        var fill = Fill(snap);
        if (fill == null) { if (_host.Content != _scroll) _host.Content = _scroll; }
        else if (_host.Content != fill) _host.Content = fill;
        UpdateFooter();
    }

    /// <summary>О каких ошибках чтения предупреждать на этой странице.</summary>
    protected abstract ScanPart Parts { get; }

    protected abstract void Build(Snapshot s, StackPanel panel);

    /// <summary>Своё содержимое вместо прокручиваемой колонки (длинный список).</summary>
    protected virtual FrameworkElement? Fill(Snapshot s) => null;

    /// <summary>Нижняя панель: подпись слева, кнопки справа. null — панели нет.</summary>
    protected virtual (string Text, Button[] Buttons)? Footer() => null;

    protected void UpdateFooter()
    {
        if (Footer() is not { } f) { _footer.Visibility = Visibility.Collapsed; return; }
        var dp = new DockPanel { Margin = new Thickness(30, 12, 30, 14), MaxWidth = 760 };
        var buttons = Ui.Horizontal(f.Buttons);
        DockPanel.SetDock(buttons, Dock.Right);
        dp.Children.Add(buttons);
        var text = Ui.Text(f.Text, 12.5, sub: true);
        text.VerticalAlignment = VerticalAlignment.Center;
        dp.Children.Add(text);
        _footer.Child = dp;
        _footer.Visibility = Visibility.Visible;
    }

    protected void Go(string page) => (Owner as SettingsWindow)?.Navigate(page);
}
