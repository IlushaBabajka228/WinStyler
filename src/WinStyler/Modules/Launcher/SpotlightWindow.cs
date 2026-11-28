using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WinStyler.Core.Localization;
using WinStyler.Core.Platform;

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
        Chrome.CornerRadius = new CornerRadius(14);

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

        var bar = new Grid { Height = 58, Margin = new Thickness(18, 0, 18, 0) };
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
