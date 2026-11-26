using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WinStyler.Core.Controls;

/// <summary>Кирпичики для содержимого всплывающих окон.</summary>
public static class FlyoutUi
{
    public static TextBlock Text(string text, double size = 13.5, bool bold = false, bool sub = false)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, sub ? "Glass.SubText" : "Glass.Text");
        return tb;
    }

    public static TextBlock Glyph(string glyph, double size = 16)
    {
        var tb = new TextBlock
        {
            Text = glyph,
            FontSize = size,
            FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "Glass.Text");
        return tb;
    }

    /// <summary>Круглая иконка как в Пункте управления macOS (синяя, когда включено).</summary>
    public static Border IconCircle(string glyph, bool active, double size = 28)
    {
        var g = Glyph(glyph, size * 0.5);
        if (active) g.Foreground = Brushes.White;
        var b = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Child = g };
        b.SetResourceReference(Border.BackgroundProperty, active ? "Theme.Accent" : "Glass.Control");
        return b;
    }

    public static CheckBox Toggle(bool value, Action<bool> changed)
    {
        var cb = new CheckBox { IsChecked = value, Style = (Style)Application.Current.FindResource("MacToggle") };
        cb.Click += (_, _) => changed(cb.IsChecked == true);
        return cb;
    }

    /// <summary>Заголовок окна: название слева, переключатель (если есть) справа.</summary>
    public static FrameworkElement Header(string title, UIElement? right = null)
    {
        var dp = new DockPanel { Margin = new Thickness(6, 2, 4, 8), LastChildFill = true };
        if (right != null)
        {
            DockPanel.SetDock(right, Dock.Right);
            dp.Children.Add(right);
        }
        dp.Children.Add(Text(title, 14, bold: true));
        return dp;
    }

    public static FrameworkElement Section(string text) =>
        new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(8, 8, 0, 4),
        }.WithResource(TextBlock.ForegroundProperty, "Glass.SubText");

    public static FrameworkElement Divider()
    {
        var b = new Border { Height = 1, Margin = new Thickness(6, 6, 6, 6) };
        b.SetResourceReference(Border.BackgroundProperty, "Glass.Separator");
        return b;
    }

    /// <summary>Строка списка: иконка, название, подпись, что-то справа; клик — действие.</summary>
    public static Button Row(UIElement? icon, string title, string? subtitle = null, UIElement? right = null,
        Action? click = null, bool bold = false)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (icon != null)
        {
            var host = new Border { Child = icon, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(host);
        }

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Text(title, 13.5, bold));
        if (!string.IsNullOrEmpty(subtitle)) texts.Children.Add(Text(subtitle, 12, sub: true));
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        if (right != null)
        {
            Grid.SetColumn(right, 2);
            if (right is FrameworkElement fe) fe.Margin = new Thickness(10, 0, 0, 0);
            grid.Children.Add(right);
        }

        var button = new Button { Content = grid, Style = (Style)Application.Current.FindResource("ListRow") };
        if (click != null) button.Click += (_, _) => click();
        else button.Cursor = null;
        return button;
    }

    public static Button Link(string text, Action click) => Row(null, text, click: click);

    /// <summary>Скруглённый "модуль" как в Пункте управления macOS.</summary>
    public static Border Module(UIElement content, Thickness? padding = null)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = padding ?? new Thickness(8, 8, 8, 8),
            Margin = new Thickness(0, 0, 0, 8),
            Child = content,
            BorderThickness = new Thickness(1),
        };
        b.SetResourceReference(Border.BackgroundProperty, "Glass.Module");
        b.SetResourceReference(Border.BorderBrushProperty, "Glass.LabelBorder");
        return b;
    }

    public static T WithResource<T>(this T element, DependencyProperty property, string key) where T : FrameworkElement
    {
        element.SetResourceReference(property, key);
        return element;
    }
}
