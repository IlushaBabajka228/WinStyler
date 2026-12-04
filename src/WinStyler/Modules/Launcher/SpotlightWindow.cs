using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WinStyler.Core.Localization;
using WinStyler.Core.Controls;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;

namespace WinStyler.Modules.Launcher;

/// <summary>Поиск в стиле Spotlight: строка посередине экрана, результаты появляются под ней по мере набора.</summary>
public sealed class SpotlightWindow : LauncherWindow
{
    private readonly TextBox _box;
    private readonly TextBlock _placeholder;
    private readonly ResultsView _results = new() { MaxListHeight = 460 };
    private readonly Border _separator;
    private readonly SearchSession _session;

    public SpotlightWindow()
    {
        Title = "WinStyler Spotlight";
        Width = 700;
        SizeToContent = SizeToContent.Height;

        _box = new TextBox
        {
            FontSize = 24,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0),
        };
        _box.SetResourceReference(ForegroundProperty, "Glass.Text");
        _box.SetResourceReference(TextBox.CaretBrushProperty, "Glass.Text");
        _box.SetResourceReference(TextBox.SelectionBrushProperty, "Theme.Accent");
        // Убираем стандартную рамку и подсветку TextBox: остаётся только текст.
        _box.Template = BareTemplate();

        _placeholder = Ui.Text(L.T("Поиск программ, файлов и настроек"), 24, null, "Glass.SubText");
        _placeholder.IsHitTestVisible = false;
        _placeholder.VerticalAlignment = VerticalAlignment.Center;

        var field = new Grid();
        field.Children.Add(_placeholder);
        field.Children.Add(_box);

        var bar = new Grid { Height = BarHeight, Margin = new Thickness(18, 0, 18, 0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        var glass = Ui.Glyph("", 21);
        glass.SetResourceReference(TextBlock.ForegroundProperty, "Glass.SubText");
        glass.Margin = new Thickness(0, 2, 14, 0);
        bar.Children.Add(glass);
        Grid.SetColumn(field, 1);
        bar.Children.Add(field);

        _separator = Ui.Separator(new Thickness(0));
        _separator.Visibility = Visibility.Collapsed;
        _results.Visibility = Visibility.Collapsed;

        var root = new StackPanel();
        root.Children.Add(bar);
        root.Children.Add(_separator);
        root.Children.Add(_results);
        Body.Content = root;

        _session = new SearchSession(_results);
        _box.TextChanged += (_, _) =>
        {
            _placeholder.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _session.Update(_box.Text);
            bool any = _box.Text.Trim().Length > 0;
            _results.Visibility = _separator.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        };
        _box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && _box.SelectionLength > 0) return;
            if (_results.HandleKey(e)) e.Handled = true;
        };
        _results.Chosen += Choose;
        if (WantsGlassWindow)
        {
            // Поиск принадлежит окну-стеклу — значит, всегда выше него.
            _glassWindow = new GlassBackdropWindow();
            new WindowInteropHelper(this).Owner = _glassWindow.Handle;
            _glassWindow.Show();
            SizeChanged += (_, _) => UpdateGlass();
            LocationChanged += (_, _) => UpdateGlass();
            IsVisibleChanged += (_, _) => UpdateGlass();
            Closed += (_, _) => _glassWindow.Close();
        }
    }

    // ----- Вид окна (углы, рамка, прозрачность — настраиваются) -----

    /// <summary>Скругление крупнее, чем умеет Windows 11 (8 px): такое окно рисует свою форму само.</summary>
    public static bool OwnShape(string corners) => corners is "large" or "pill";

    /// <summary>
    /// Layered — своя форма, а также прозрачный поиск при выключенных «Эффектах прозрачности» Windows:
    /// тогда системное размытие под окном рисуется сплошным чёрным, а layered-окно честно прозрачное.
    /// </summary>
    protected override bool UseLayered => OwnShape(SettingsStore.Current.Start.SpotlightCorners)
        || (!Glass.SystemTransparency && SettingsStore.Current.Start.SpotlightTransparency > 0.01);

    /// <summary>Сменили форму так, что окно нужно создать заново (layered или нет — решается только при создании).</summary>
    public bool NeedsRebuild => IsLayered != UseLayered || (IsLayered && (_glassWindow != null) != WantsGlassWindow);

    private const double BarHeight = 58;

    /// <summary>
    /// Углы до 8 px делает сама Windows 11 — с родной тенью и рамкой. Крупнее она не умеет:
    /// тогда окно layered и рисует форму и рамку само.
    /// </summary>
    private void ApplyLook()
    {
        var st = SettingsStore.Current.Start;
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        bool dark = ThemeManager.IsDark;
        bool glass = SettingsStore.Current.Appearance.Glass && Glass.SystemTransparency;
        bool own = IsLayered;

        double radius;
        switch (st.SpotlightCorners)
        {
            case "none": radius = 0; Glass.SetRoundCorners(hwnd, false); break;
            case "small": radius = 4; Glass.SetSmallCorners(hwnd); break;
            case "large": radius = 18; break;
            case "pill": radius = BarHeight / 2; break;
            default: radius = Glass.SystemRoundsCorners ? Glass.SystemCornerRadius : 0; Glass.SetRoundCorners(hwnd, true); break;
        }
        Chrome.CornerRadius = new CornerRadius(radius);

        // Рамка: у системных углов — рамка Windows, у своей формы — своя.
        var thin = dark ? Color.FromRgb(0x55, 0x55, 0x5A) : Color.FromRgb(0xC8, 0xC8, 0xCE);
        var accent = (TryFindResource("Theme.Accent") as SolidColorBrush)?.Color ?? Colors.DodgerBlue;
        if (!own) Glass.SetBorderColor(hwnd, st.SpotlightBorder switch { "none" => null, "accent" => accent, _ => thin });
        if (st.SpotlightBorder == "accent")
        {
            Chrome.BorderBrush = new SolidColorBrush(accent);
            Chrome.BorderThickness = new Thickness(own ? 2 : 1);   // у системной рамки 1 px уже есть
        }
        else if (own && st.SpotlightBorder != "none")
        {
            Chrome.BorderBrush = new SolidColorBrush(thin);
            Chrome.BorderThickness = new Thickness(1);
        }
        else Chrome.BorderThickness = new Thickness(0);

        // Прозрачность: со стеклом — сквозь окно видно размытое, без стекла — то, что за ним.
        // Полный диапазон от плотного фона (0) до почти чистого стекла (1). Раньше считали от и так полупрозрачного
        // оттенка стекла — при прозрачном оформлении ползунок почти ничего не менял.
        double t = Math.Clamp(st.SpotlightTransparency, 0, 1);
        var key = glass ? "Glass.FlyoutTint" : "Theme.WindowBg";
        var c = (TryFindResource(key) as SolidColorBrush)?.Color ?? Color.FromRgb(0x2A, 0x2A, 0x2E);
        double alpha = 1 - 0.94 * t;
        Chrome.Background = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * Math.Clamp(alpha, 0.06, 1)), c.R, c.G, c.B));
        if (!glass && !own) Glass.SetClear(hwnd, t > 0.01);
        _radius = radius;
    }

    private double _radius;

    // Своя форма со стеклом: размытие Windows не смотрит на прозрачность пикселей и залило бы углы прямоугольником.
    // Поэтому стекло — отдельное окно под поиском (как у Dock), обрезанное по той же форме.
    private GlassBackdropWindow? _glassWindow;

    private bool WantsGlassWindow => IsLayered && SettingsStore.Current.Appearance.Glass && Glass.SystemTransparency;

    private void UpdateGlass()
    {
        if (_glassWindow == null) return;
        if (!WantsGlassWindow || !IsVisible || ActualWidth <= 0)
        {
            _glassWindow.SetShown(false);
            return;
        }
        var dpi = VisualTreeHelper.GetDpi(this);
        var tl = PointToScreen(new Point(0, 0));
        int w = (int)Math.Round(ActualWidth * dpi.DpiScaleX), h = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
        int r = (int)Math.Round(_radius * dpi.DpiScaleX);
        // На пиксель внутрь — чтобы размытие не выглядывало из-под сглаженного края.
        _glassWindow.Place((int)Math.Round(tl.X) + 1, (int)Math.Round(tl.Y) + 1, w - 2, h - 2, Math.Max(0, r - 1));
    }

    internal static ControlTemplate BareTemplate()
    {
        var t = new ControlTemplate(typeof(TextBox));
        var host = new FrameworkElementFactory(typeof(ScrollViewer)) { Name = "PART_ContentHost" };
        host.SetValue(ScrollViewer.FocusableProperty, false);
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        t.VisualTree = host;
        return t;
    }

    private void Choose(SearchResult r, bool reveal)
    {
        if (reveal && r.RevealPath != null) RunAfterDismiss(() => Launcher.Reveal(r.RevealPath));
        else if (r.Kind == ResultKind.Calc) { r.Open(); Dismiss(); }
        else RunAfterDismiss(r.Open);
    }

    protected override bool OnEscape()
    {
        if (_box.Text.Length == 0) return true;
        _box.Clear();
        return false;
    }

    protected override void OnPresent()
    {
        AppCatalog.RefreshAsync();
        _box.Clear();
        ApplyLook();
    }

    protected override void OnDismissed() => _session.Cancel();

    protected override double SlideFrom => -8;

    protected override void Place()
    {
        var area = ScreenArea();
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + area.Height * 0.22;
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _box.Focus();
        Keyboard.Focus(_box);
    }
}
