using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Controls;

/// <summary>
/// Конструктор страниц настроек в стиле "Системных настроек" macOS.
/// Новая страница (например, для будущего Проводника) описывается в несколько строк:
/// <code>
/// new SettingsPage("Проводник", onChanged)
///     .Card(c => c.Toggle("Боковая панель", () => s.Sidebar, v => s.Sidebar = v))
///     .Build();
/// </code>
/// </summary>
public sealed class SettingsPage
{
    private readonly StackPanel _panel = new() { Margin = new Thickness(30, 24, 30, 30), MaxWidth = 760 };
    private readonly Action _changed;

    public SettingsPage(string title, Action changed)
    {
        _changed = changed;
        _panel.Children.Add(new TextBlock { Text = title, Style = Res<Style>("PageTitle") });
    }

    public SettingsPage Section(string text)
    {
        _panel.Children.Add(new TextBlock { Text = text, Style = Res<Style>("SectionTitle") });
        return this;
    }

    public SettingsPage Hint(string text)
    {
        _panel.Children.Add(new TextBlock { Text = text, Style = Res<Style>("Hint"), Margin = new Thickness(6, -8, 6, 18) });
        return this;
    }

    public SettingsPage Card(Action<CardBuilder> build)
    {
        var cb = new CardBuilder(_changed);
        build(cb);
        _panel.Children.Add(cb.Build());
        return this;
    }

    public SettingsPage Custom(UIElement element)
    {
        _panel.Children.Add(element);
        return this;
    }

    public FrameworkElement Build() => new ScrollViewer
    {
        Content = _panel,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    public static T Res<T>(string key) => (T)Application.Current.FindResource(key);
}

public sealed class CardBuilder
{
    private readonly List<FrameworkElement> _rows = new();
    private readonly Action _changed;

    internal CardBuilder(Action changed) => _changed = changed;

    private static FrameworkElement Label(string label, string? hint)
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        sp.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }.WithResource(TextBlock.ForegroundProperty, "Theme.Text"));
        if (!string.IsNullOrEmpty(hint)) sp.Children.Add(new TextBlock { Text = hint, Style = SettingsPage.Res<Style>("Hint") });
        return sp;
    }

    /// <summary>Строка с подписью слева и своим элементом справа.</summary>
    public CardBuilder Row(string label, FrameworkElement right, string? hint = null) => AddRow(label, hint, right);

    private CardBuilder AddRow(string label, string? hint, FrameworkElement right)
    {
        var dp = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        dp.Children.Add(right);
        dp.Children.Add(Label(label, hint));
        _rows.Add(dp);
        return this;
    }

    public CardBuilder Toggle(string label, Func<bool> get, Action<bool> set, string? hint = null)
    {
        var cb = new CheckBox { IsChecked = get(), Style = SettingsPage.Res<Style>("MacToggle") };
        cb.Click += (_, _) => { set(cb.IsChecked == true); _changed(); };
        return AddRow(label, hint, cb);
    }

    public CardBuilder Picker<T>(string label, (string Label, T Value)[] options, Func<T> get, Action<T> set, string? hint = null)
    {
        var button = new Button
        {
            Style = SettingsPage.Res<Style>("Picker"),
            Content = options.FirstOrDefault(o => Equals(o.Value, get())).Label ?? "",
        };
        button.Click += (_, _) =>
        {
            var menu = new MacMenu();
            foreach (var (text, value) in options)
            {
                var (t, v) = (text, value);
                menu.Item(t, () =>
                {
                    set(v);
                    button.Content = t;
                    _changed();
                }, check: Equals(v, get()));
            }
            menu.ShowBelow(button, 4, alignRight: true);
        };
        return AddRow(label, hint, button);
    }

    public CardBuilder Button(string label, string buttonText, Action action, string? hint = null)
    {
        var b = new Button { Content = buttonText, Style = SettingsPage.Res<Style>("MacButton"), VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => action();
        return AddRow(label, hint, b);
    }

    public CardBuilder Info(string label, string value)
    {
        var tb = new TextBlock { Text = value, VerticalAlignment = VerticalAlignment.Center }
            .WithResource(TextBlock.ForegroundProperty, "Theme.SubText");
        return AddRow(label, null, tb);
    }

    /// <summary>Ползунок 0..1 с подписями под ним (как "Размер" в macOS).</summary>
    public CardBuilder Slider(string label, string[] scaleLabels, Func<double> get, Action<double> set) =>
        Sliders((label, scaleLabels, get, set));

    /// <summary>
    /// Ползунок 0..1 с отметкой посередине: рядом с серединой он «прилипает» к ней (ровно 0,5),
    /// а под дорожкой — риска и подпись <paramref name="centerLabel"/>, чтобы было видно, где центр.
    /// </summary>
    public CardBuilder CenteredSlider(string label, string[] scaleLabels, string centerLabel, Func<double> get, Action<double> set)
    {
        Sliders((label, scaleLabels, get, set));
        var sp = (StackPanel)((Grid)_rows[^1]).Children[0];
        var slider = sp.Children.OfType<Slider>().First();
        const double snap = 0.035;
        slider.ValueChanged += (_, e) =>
        {
            if (e.NewValue != 0.5 && Math.Abs(e.NewValue - 0.5) < snap) slider.Value = 0.5;
        };
        if (Math.Abs(slider.Value - 0.5) < snap) slider.Value = 0.5;

        // Риска под ползунком: дорожка идёт от середины кружка у одного края до середины у другого — её центр = центр ползунка.
        int at = sp.Children.IndexOf(slider);
        sp.Children.Remove(slider);
        var host = new Grid();
        var tick = new Border
        {
            Width = 2, Height = 16, CornerRadius = new CornerRadius(1),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        }.WithResource(Border.BackgroundProperty, "Theme.SubText");
        host.Children.Add(tick);
        host.Children.Add(slider);
        sp.Children.Insert(at, host);

        var labels = (Grid)sp.Children[^1];
        labels.Children.Add(new TextBlock { Text = centerLabel, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center }
            .WithResource(TextBlock.ForegroundProperty, "Theme.SubText"));
        return this;
    }

    /// <summary>Несколько ползунков в одной строке.</summary>
    public CardBuilder Sliders(params (string Label, string[] Scale, Func<double> Get, Action<double> Set)[] sliders)
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 2) };
        for (int i = 0; i < sliders.Length; i++)
        {
            if (i > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());

            var (label, scale, get, set) = sliders[i];
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 6) }.WithResource(TextBlock.ForegroundProperty, "Theme.Text"));

            var slider = new Slider { Style = SettingsPage.Res<Style>("MacSlider"), Value = get() };
            // Значение меняется десятки раз в секунду — применяем не чаще ~30 раз в секунду (и обязательно последнее значение).
            bool pending = false;
            var throttle = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            throttle.Tick += (_, _) =>
            {
                if (pending) { pending = false; _changed(); }
                else throttle.Stop();
            };
            slider.ValueChanged += (_, e) =>
            {
                set(e.NewValue);
                if (throttle.IsEnabled) { pending = true; return; }
                _changed();
                throttle.Start();
            };
            sp.Children.Add(slider);

            var labels = new Grid { Margin = new Thickness(0, 3, 0, 0) };
            for (int j = 0; j < scale.Length; j++)
            {
                var tb = new TextBlock { Text = scale[j], FontSize = 12 }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText");
                tb.HorizontalAlignment = j == 0 ? HorizontalAlignment.Left
                    : j == scale.Length - 1 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                if (j > 0 && j < scale.Length - 1) tb.Margin = new Thickness(46 * j, 0, 0, 0);
                labels.Children.Add(tb);
            }
            sp.Children.Add(labels);

            Grid.SetColumn(sp, i * 2);
            grid.Children.Add(sp);
        }
        _rows.Add(grid);
        return this;
    }

    /// <summary>Выбор акцентного цвета — кружочки, как в macOS.</summary>
    public CardBuilder Accent(string label, Func<AccentColor> get, Action<AccentColor> set)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var rings = new List<(AccentColor, Ellipse)>();

        void Refresh()
        {
            foreach (var (c, ring) in rings) ring.Visibility = c == get() ? Visibility.Visible : Visibility.Hidden;
        }

        foreach (var c in Enum.GetValues<AccentColor>())
        {
            var color = ThemeManager.AccentFor(c, ThemeManager.IsDark);
            var dot = new Ellipse { Width = 18, Height = 18, Fill = new SolidColorBrush(color) };
            var ring = new Ellipse { Width = 24, Height = 24, StrokeThickness = 2, Stroke = new SolidColorBrush(color) };
            var host = new Grid { Width = 26, Height = 26, Margin = new Thickness(2, 0, 2, 0), Cursor = System.Windows.Input.Cursors.Hand, Background = Brushes.Transparent, ToolTip = AccentName(c) };
            host.Children.Add(ring);
            host.Children.Add(dot);
            var value = c;
            host.MouseLeftButtonUp += (_, _) => { set(value); Refresh(); _changed(); };
            rings.Add((c, ring));
            panel.Children.Add(host);
        }
        Refresh();
        return AddRow(label, null, panel);
    }

    private static string AccentName(AccentColor c) => c switch
    {
        AccentColor.Purple => L.T("Фиолетовый"),
        AccentColor.Pink => L.T("Розовый"),
        AccentColor.Red => L.T("Красный"),
        AccentColor.Orange => L.T("Оранжевый"),
        AccentColor.Yellow => L.T("Жёлтый"),
        AccentColor.Green => L.T("Зелёный"),
        AccentColor.Graphite => L.T("Графитовый"),
        _ => L.T("Синий"),
    };

    public CardBuilder Custom(FrameworkElement element)
    {
        _rows.Add(element);
        return this;
    }

    internal Border Build()
    {
        var sp = new StackPanel();
        for (int i = 0; i < _rows.Count; i++)
        {
            sp.Children.Add(new Border
            {
                Style = SettingsPage.Res<Style>(i == _rows.Count - 1 ? "RowLast" : "Row"),
                Child = _rows[i],
            });
        }
        return new Border { Style = SettingsPage.Res<Style>("Card"), Child = sp };
    }
}
