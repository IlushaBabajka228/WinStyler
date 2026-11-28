using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using WinStyler.Core.Controls;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;
using WinStyler.Core.Localization;

namespace WinStyler.SettingsUi;

/// <summary>
/// Страница "Стиль": свой вид Dock, строки меню и Проводника — стекло, цвет, градиент,
/// картинка или размытые обои, рамки, свечение, готовые темы.
/// </summary>
public sealed class StylePage : ContentControl
{
    private static AppSettings S => SettingsStore.Current;
    private static void Changed() => SettingsStore.NotifyChanged();

    private static string _surface = "dock";
    private ScrollViewer? _scroll;

    public StylePage() => Rebuild();

    private SurfaceStyle Current => _surface switch
    {
        "menubar" => S.MenuBar.Style,
        "finder" => S.Explorer.Style,
        _ => S.Dock.Style,
    };

    private void Rebuild()
    {
        double offset = _scroll?.VerticalOffset ?? 0;
        var st = Current;
        bool dock = _surface == "dock";

        var page = new SettingsPage(L.T("Стиль"), Changed)
            .Section(L.T("Готовые темы"))
            .Custom(Presets())
            .Hint(L.T("Тема меняет сразу Dock, строку меню и Проводник. Потом любую панель можно донастроить ниже."))
            .Custom(SurfaceTabs())
            .Card(c =>
            {
                c.Picker(L.T("Фон"), new[]
                    {
                        (L.T("Классика (как сейчас)"), SurfaceMode.Default), (L.T("Стекло"), SurfaceMode.Glass), (L.T("Прозрачный"), SurfaceMode.Transparent), (L.T("Один цвет"), SurfaceMode.Solid),
                        (L.T("Градиент"), SurfaceMode.Gradient), (L.T("Своя картинка"), SurfaceMode.Image), (L.T("Обои рабочего стола"), SurfaceMode.Wallpaper),
                    },
                    () => st.Mode, v =>
                    {
                        st.Mode = v;
                        if (v == SurfaceMode.Wallpaper && st.ImageBlur < 0.4) st.ImageBlur = 0.6;
                        Dispatcher.BeginInvoke(Rebuild);
                    },
                    st.Mode switch
                    {
                        SurfaceMode.Glass => L.T("Почти прозрачное матовое стекло — сквозь него видно, что под панелью"),
                        SurfaceMode.Transparent => L.T("Без размытия — за панелью видно всё как есть"),
                        SurfaceMode.Wallpaper => L.T("Размытые обои под панелью — как в macOS, всегда в цвет рабочего стола"),
                        _ => null,
                    });

                switch (st.Mode)
                {
                    case SurfaceMode.Transparent:
                        c.Slider(L.T("Прозрачность"), new[] { L.T("Плотнее"), L.T("Прозрачнее") }, () => st.Transparency, v => st.Transparency = v);
                        break;
                    case SurfaceMode.Solid:
                        c.Custom(ColorRow(L.T("Цвет"), () => st.Color1, v => st.Color1 = v, wallpaperButton: true));
                        c.Slider(L.T("Плотность"), new[] { L.T("Прозрачнее"), L.T("Плотнее") }, () => st.Opacity, v => st.Opacity = v);
                        break;
                    case SurfaceMode.Gradient:
                        c.Custom(ColorRow(L.T("Цвет 1"), () => st.Color1, v => st.Color1 = v, wallpaperButton: true));
                        c.Custom(ColorRow(L.T("Цвет 2"), () => st.Color2, v => st.Color2 = v));
                        c.Sliders(
                            (L.T("Направление"), new[] { "0°", "360°" }, () => st.GradientAngle / 360, v => st.GradientAngle = Math.Round(v * 360)),
                            (L.T("Плотность"), new[] { L.T("Прозрачнее"), L.T("Плотнее") }, () => st.Opacity, v => st.Opacity = v));
                        break;
                    case SurfaceMode.Image:
                        c.Custom(ImageRow(st));
                        ImageSliders(c, st);
                        break;
                    case SurfaceMode.Wallpaper:
                        ImageSliders(c, st);
                        break;
                }
            })
            .Section(L.T("Рамка"))
            .Card(c =>
            {
                c.Picker(L.T("Рамка"), new[] { (L.T("Как обычно"), BorderMode.Default), (L.T("Без рамки"), BorderMode.None), (L.T("Цвет акцента"), BorderMode.Accent), (L.T("Свой цвет"), BorderMode.Custom) },
                    () => st.Border, v => { st.Border = v; Dispatcher.BeginInvoke(Rebuild); });
                if (st.Border == BorderMode.Custom)
                    c.Custom(ColorRow(L.T("Цвет рамки"), () => st.BorderColor, v => st.BorderColor = v));
                if (st.Border is BorderMode.Custom or BorderMode.Accent)
                    c.Slider(L.T("Толщина"), new[] { L.T("Тонкая"), L.T("Толстая") }, () => (st.BorderWidth - 0.5) / 5.5, v => st.BorderWidth = Math.Round(0.5 + v * 5.5, 1));
                if (dock)
                {
                    c.Toggle(L.T("Свечение вокруг Dock"), () => st.Glow, v => st.Glow = v, L.T("Мягкий ореол цвета рамки, фона или акцента"));
                    c.Slider(L.T("Скругление углов"), new[] { L.T("Квадрат"), L.T("Капсула") },
                        () => st.Corner >= 0 ? st.Corner : 0.6, v => st.Corner = v);
                }
            })
            .Section(L.T("Текст"))
            .Card(c =>
            {
                c.Picker(L.T("Цвет текста"), new[] { (L.T("Авто — под фон"), TextMode.Auto), (L.T("Светлый"), TextMode.Light), (L.T("Тёмный"), TextMode.Dark), (L.T("Свой цвет"), TextMode.Custom) },
                    () => st.TextMode, v => { st.TextMode = v; Dispatcher.BeginInvoke(Rebuild); },
                    st.TextMode == TextMode.Auto ? L.T("На светлом фоне текст сам станет тёмным, на тёмном — светлым") : null);
                if (st.TextMode == TextMode.Custom)
                    c.Custom(ColorRow(L.T("Свой цвет текста"), () => st.TextColor, v => st.TextColor = v));
                c.Picker(L.T("Шрифт"), Fonts(), () => st.FontFamily, v => { st.FontFamily = v; Dispatcher.BeginInvoke(Rebuild); });
                c.Picker(L.T("Начертание"), new[] { (L.T("Обычное"), "Normal"), (L.T("Среднее"), "Medium"), (L.T("Полужирное"), "SemiBold"), (L.T("Жирное"), "Bold") },
                    () => st.FontWeight, v => { st.FontWeight = v; Dispatcher.BeginInvoke(Rebuild); });
                c.Slider(L.T("Размер текста"), new[] { L.T("Мельче"), L.T("Крупнее") }, () => (st.FontScale - 0.8) / 0.6, v => st.FontScale = Math.Round(0.8 + v * 0.6, 2));
                c.Custom(FontPreview(st));
            });

        if (st.Mode != SurfaceMode.Default || st.Border != BorderMode.Default || st.Glow || st.Corner >= 0
            || st.TextMode != TextMode.Auto || st.FontFamily.Length > 0 || Math.Abs(st.FontScale - 1) > 0.01 || st.FontWeight != "Normal")
            page.Card(c => c.Button(L.T("Вернуть как было"), L.T("Сбросить"), () =>
            {
                Assign(new SurfaceStyle());
                Changed();
                Rebuild();
            }, L.T("Только для выбранной панели")));

        if (_surface == "finder")
            page.Hint(L.T("Для читаемости поверх цвета и картинки Проводник кладёт полупрозрачный слой — его плотность задаёт ползунок «Читаемость»."));

        var built = page.Build();
        _scroll = built as ScrollViewer;
        Content = built;
        if (_scroll != null && offset > 0) _scroll.Loaded += (_, _) => _scroll.ScrollToVerticalOffset(offset);
    }

    private static void ImageSliders(CardBuilder c, SurfaceStyle st)
    {
        c.Sliders(
            (L.T("Видимость картинки"), new[] { L.T("Едва видно"), L.T("Ярко") }, () => st.ImageOpacity, v => st.ImageOpacity = v),
            (L.T("Размытие"), new[] { L.T("Чёткая"), L.T("Размытая") }, () => st.ImageBlur, v => st.ImageBlur = v));
        c.Slider(L.T("Читаемость (слой цвета темы поверх)"), new[] { L.T("Нет"), L.T("Сильно") }, () => st.Tint, v => st.Tint = v);
    }

    private void Assign(SurfaceStyle s)
    {
        switch (_surface)
        {
            case "menubar": S.MenuBar.Style = s; break;
            case "finder": S.Explorer.Style = s; break;
            default: S.Dock.Style = s; break;
        }
    }

    // ----- Переключатель панели -----

    private FrameworkElement SurfaceTabs()
    {
        var bar = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(2), Margin = new Thickness(0, 8, 0, 14), HorizontalAlignment = HorizontalAlignment.Left };
        bar.SetResourceReference(Border.BackgroundProperty, "Theme.ControlBg");
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (id, title) in new[] { ("dock", "Dock"), ("menubar", L.T("Строка меню")), ("finder", L.T("Проводник")) })
        {
            bool on = id == _surface;
            var text = new TextBlock { Text = title, FontSize = 12.5 };
            var tab = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(16, 4, 16, 5), Child = text, Cursor = Cursors.Hand };
            if (on)
            {
                tab.SetResourceReference(Border.BackgroundProperty, "Theme.Accent");
                text.SetResourceReference(TextBlock.ForegroundProperty, "Theme.AccentText");
            }
            else
            {
                tab.Background = Brushes.Transparent;
                text.SetResourceReference(TextBlock.ForegroundProperty, "Theme.Text");
            }
            string pick = id;
            tab.MouseLeftButtonUp += (_, _) => { _surface = pick; Rebuild(); };
            sp.Children.Add(tab);
        }
        bar.Child = sp;
        return bar;
    }

    // ----- Цвет -----

    private static readonly string[] Palette =
    {
        "#0B0B0F", "#1C1C1E", "#3A3A3C", "#F2F2F7", "#1E2A4A", "#0A84FF", "#5E5CE6", "#BF5AF2",
        "#FF375F", "#FF453A", "#FF9F0A", "#FFD60A", "#30D158", "#64D2FF", "#00C9A7", "#6A3FA0",
    };

    private FrameworkElement ColorRow(string label, Func<string> get, Action<string> set, bool wallpaperButton = false)
    {
        var dp = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(right, Dock.Right);

        var preview = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0) };
        preview.SetResourceReference(Border.BorderBrushProperty, "Theme.Separator");
        var box = Field(get(), 76);
        void Show() => preview.Background = new SolidColorBrush(SurfacePainter.Parse(get(), Colors.Gray));
        Show();

        void Apply(string hex)
        {
            set(hex);
            ((TextBox)box.Child).Text = hex;
            Show();
            Changed();
        }
        ((TextBox)box.Child).LostFocus += (_, _) =>
        {
            var c = SurfacePainter.Parse(((TextBox)box.Child).Text, Colors.Transparent);
            if (c != Colors.Transparent) Apply(SurfacePainter.ToHex(c));
        };
        ((TextBox)box.Child).KeyDown += (s, e) => { if (e.Key == Key.Enter) Keyboard.ClearFocus(); };

        var swatches = new Button { Style = SettingsPage.Res<Style>("Picker"), Content = L.T("Палитра"), Margin = new Thickness(8, 0, 0, 0) };
        swatches.Click += (_, _) =>
        {
            var m = new MacMenu();
            var wrap = new WrapPanel { Width = 8 * 26, Margin = new Thickness(8, 4, 8, 6) };
            foreach (var hex in Palette)
            {
                var dot = new Ellipse { Width = 20, Height = 20, Margin = new Thickness(3), Cursor = Cursors.Hand, Fill = new SolidColorBrush(SurfacePainter.Parse(hex, Colors.Gray)), Stroke = new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80)) };
                string h = hex;
                dot.MouseLeftButtonUp += (_, _) => { Apply(h); m.CloseMenu(); };
                wrap.Children.Add(dot);
            }
            m.Custom(wrap);
            if (wallpaperButton)
                m.Separator().Item(L.T("Взять цвет с обоев"), () =>
                {
                    if (SurfacePainter.AverageColor(SurfacePainter.WallpaperPath()) is Color c) Apply(SurfacePainter.ToHex(c));
                });
            m.ShowBelow(swatches, 4, alignRight: true);
        };

        right.Children.Add(preview);
        right.Children.Add(box);
        right.Children.Add(swatches);
        dp.Children.Add(right);
        dp.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }.WithResource(TextBlock.ForegroundProperty, "Theme.Text"));
        return dp;
    }

    /// <summary>Поле ввода в стиле настроек.</summary>
    public static Border Field(string text, double width)
    {
        var tb = new TextBox
        {
            Text = text, Width = width, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            Padding = new Thickness(6, 3, 6, 4), VerticalContentAlignment = VerticalAlignment.Center, FontSize = 12.5,
        };
        tb.SetResourceReference(Control.ForegroundProperty, "Theme.Text");
        tb.SetResourceReference(TextBoxBase.CaretBrushProperty, "Theme.Text");
        var b = new Border { CornerRadius = new CornerRadius(6), Child = tb, VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(Border.BackgroundProperty, "Theme.ControlBg");
        return b;
    }

    // ----- Картинка -----

    private FrameworkElement ImageRow(SurfaceStyle st)
    {
        var dp = new DockPanel();
        var choose = new Button { Content = L.T("Выбрать…"), Style = SettingsPage.Res<Style>("MacButton"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(choose, Dock.Right);
        choose.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog
            {
                Title = L.T("Картинка для фона"),
                Filter = L.T("Картинки|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.jfif;*.tif;*.tiff|Все файлы|*.*"),
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            };
            if (dlg.ShowDialog(Window.GetWindow(this)) == true)
            {
                st.ImagePath = dlg.FileName;
                Changed();
                Rebuild();
            }
        };
        dp.Children.Add(choose);

        var left = new StackPanel { Orientation = Orientation.Horizontal };
        var thumb = new Border { Width = 64, Height = 40, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 12, 0), ClipToBounds = true };
        thumb.SetResourceReference(Border.BackgroundProperty, "Theme.ControlBg");
        if (st.ImagePath != null && SurfacePainter.LoadImage(st.ImagePath, 0) is { } bmp)
            thumb.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
        left.Children.Add(thumb);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock { Text = L.T("Картинка") }.WithResource(TextBlock.ForegroundProperty, "Theme.Text"));
        info.Children.Add(new TextBlock
        {
            Text = st.ImagePath != null ? System.IO.Path.GetFileName(st.ImagePath) : L.T("Не выбрана — фон будет как обычно"),
            Style = SettingsPage.Res<Style>("Hint"), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300,
        });
        left.Children.Add(info);
        dp.Children.Add(left);
        return dp;
    }

    // ----- Шрифты -----

    private static readonly string[] FontCandidates =
    {
        "Segoe UI Variable Text", "Segoe UI", "Inter", "SF Pro Display", "Roboto", "Montserrat", "Open Sans", "Arial", "Calibri",
        "Bahnschrift", "Verdana", "Tahoma", "Trebuchet MS", "Georgia", "Cambria", "Candara", "Corbel",
        "Cascadia Code", "Consolas", "JetBrains Mono", "Segoe Print", "Comic Sans MS",
    };

    /// <summary>Популярные шрифты, которые реально установлены.</summary>
    private static (string, string)[] Fonts()
    {
        var installed = new HashSet<string>(System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source), StringComparer.OrdinalIgnoreCase);
        var list = new List<(string, string)> { (L.T("Как в системе"), "") };
        list.AddRange(FontCandidates.Where(installed.Contains).Select(f => (f, f)));
        return list.ToArray();
    }

    private static FrameworkElement FontPreview(SurfaceStyle st)
    {
        var tb = new TextBlock
        {
            Text = L.T("Пример текста — Загрузки, 21:45, 128 ГБ свободно"),
            FontSize = Math.Round(13 * st.FontScale, 1),
            Margin = new Thickness(0, 2, 0, 2),
            FontWeight = st.FontWeight switch { "Medium" => FontWeights.Medium, "SemiBold" => FontWeights.SemiBold, "Bold" => FontWeights.Bold, _ => FontWeights.Normal },
        }.WithResource(TextBlock.ForegroundProperty, "Theme.Text");
        if (st.FontFamily.Length > 0) tb.FontFamily = new FontFamily(st.FontFamily + ", Segoe UI");
        return tb;
    }

    // ----- Готовые темы -----

    private sealed record Preset(string Name, Func<SurfaceStyle> Make);

    private FrameworkElement Presets()
    {
        var presets = new List<Preset>
        {
            new(L.T("Классика"), () => new SurfaceStyle()),
            new(L.T("Стекло"), () => new SurfaceStyle { Mode = SurfaceMode.Glass }),
            new(L.T("Прозрачный"), () => new SurfaceStyle { Mode = SurfaceMode.Transparent, Transparency = 0.75 }),
            new(L.T("Графит"), () => new SurfaceStyle { Mode = SurfaceMode.Solid, Color1 = "#2A2A2D", Opacity = 0.94, Border = BorderMode.None }),
            new(L.T("Молоко"), () => new SurfaceStyle { Mode = SurfaceMode.Solid, Color1 = "#F2F2F5", Opacity = 0.9 }),
            new(L.T("Полночь"), () => new SurfaceStyle { Mode = SurfaceMode.Solid, Color1 = "#141A26", Opacity = 0.92 }),
            new(L.T("Сумерки"), () => new SurfaceStyle { Mode = SurfaceMode.Gradient, Color1 = "#22252C", Color2 = "#3B4150", GradientAngle = 90, Opacity = 0.92, Tint = 0.45 }),
            new(L.T("Как обои"), () => new SurfaceStyle { Mode = SurfaceMode.Wallpaper, ImageBlur = 0.6, ImageOpacity = 0.9, Tint = 0.3 }),
            new(L.T("Без рамок"), () => new SurfaceStyle { Mode = SurfaceMode.Glass, Border = BorderMode.None, Corner = 0.35 }),
        };

        // Превью рисуем на настоящих обоях: строка меню сверху и Dock снизу — как это будет выглядеть у тебя.
        var path = SurfacePainter.WallpaperPath();
        var sharp = path == null ? null : SurfacePainter.LoadImage(path, 0.08);
        var blurred = path == null ? null : SurfacePainter.LoadImage(path, 0.6);

        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        foreach (var p in presets)
        {
            var style = p.Make();
            var swatch = new Grid { Width = 112, Height = 66, ClipToBounds = true };
            swatch.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = sharp != null ? new ImageBrush(sharp) { Stretch = Stretch.Fill } : new SolidColorBrush(Color.FromRgb(0x4A, 0x55, 0x68)),
            });
            swatch.Children.Add(Mini(style, blurred, new Rect(0, 0, 1, 0.12), 112, 8, 0, VerticalAlignment.Top, new CornerRadius(9, 9, 0, 0), new Thickness(0)));
            swatch.Children.Add(Mini(style, blurred, new Rect(0.23, 0.73, 0.54, 0.18), 60, 12, 3.5, VerticalAlignment.Bottom, new CornerRadius(4), new Thickness(0, 0, 0, 6)));
            var frame = new Border { CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1), IsHitTestVisible = false };
            frame.SetResourceReference(Border.BorderBrushProperty, "Theme.Separator");
            swatch.Children.Add(frame);

            var sp = new StackPanel { Margin = new Thickness(0, 0, 12, 10), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            sp.Children.Add(swatch);
            sp.Children.Add(new TextBlock { Text = p.Name, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) }
                .WithResource(TextBlock.ForegroundProperty, "Theme.Text"));
            var preset = p;
            sp.MouseEnter += (_, _) => swatch.Opacity = 0.85;
            sp.MouseLeave += (_, _) => swatch.Opacity = 1;
            sp.MouseLeftButtonUp += (_, _) =>
            {
                S.Dock.Style = preset.Make();
                S.MenuBar.Style = preset.Make();
                S.MenuBar.Style.Glow = false;
                S.Explorer.Style = preset.Make();
                S.Explorer.Style.Glow = false;
                if (S.Explorer.Style.Mode is SurfaceMode.Gradient or SurfaceMode.Solid) S.Explorer.Style.Opacity = 1;
                Changed();
                Rebuild();
            };
            wrap.Children.Add(sp);
        }
        return wrap;
    }

    /// <summary>Мини-панель для превью темы: размытие под ней (если есть), фон, слой и рамка — как у настоящей.</summary>
    private static FrameworkElement Mini(SurfaceStyle style, BitmapSource? blurred, Rect region, double w, double h, double radius,
        VerticalAlignment va, CornerRadius corners, Thickness margin)
    {
        var look = SurfacePainter.Paint(style, ThemeManager.DockTint, ThemeManager.DockAlpha);
        var cr = radius > 0 ? new CornerRadius(radius) : corners;
        var g = new Grid { Width = w, Height = h, VerticalAlignment = va, Margin = margin };
        if (look.Blur && blurred != null)
            g.Children.Add(new Border { CornerRadius = cr, Background = new ImageBrush(blurred) { Stretch = Stretch.Fill, Viewbox = region } });
        g.Children.Add(new Border { CornerRadius = cr, Background = look.Base });
        g.Children.Add(new Border
        {
            CornerRadius = cr, Background = look.Overlay,
            BorderBrush = look.BorderBrush ?? new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(look.BorderWidth >= 0 ? Math.Min(look.BorderWidth, 1) : 0.6),
        });
        return g;
    }
}
