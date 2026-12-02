using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using WinStyler.Core.Interop;

namespace WinStyler.Core.Controls;

/// <summary>
/// Полупрозрачная картинка файла(ов), которая едет за курсором, пока их перетаскивают (как в Finder).
/// Окно «прозрачно» для мыши — не мешает Windows понять, куда бросили файлы, и видно над любыми программами.
/// </summary>
public sealed class DragGhost : Window
{
    private DragGhost(IReadOnlyList<ImageSource?> icons, string name, int count)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        IsHitTestVisible = false;
        Focusable = false;

        const double size = 64;
        var stack = new Grid { Width = size + 16, Height = size + 12, HorizontalAlignment = HorizontalAlignment.Center };
        // До трёх значков «веером», верхний — первый выбранный.
        for (int i = Math.Min(3, icons.Count) - 1; i >= 0; i--)
        {
            if (icons[i] is not { } src) continue;
            stack.Children.Add(new Image
            {
                Source = src, Width = size, Height = size,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(i * 7, i * 5, 0, 0),
                RenderTransform = new RotateTransform(i * 4, size / 2, size / 2),
            });
        }
        if (count > 1)
        {
            var badge = new Border
            {
                MinWidth = 22, Height = 22, CornerRadius = new CornerRadius(11), Padding = new Thickness(6, 0, 6, 0),
                Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30)),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = count.ToString(), Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            stack.Children.Add(badge);
        }

        var label = new Border
        {
            CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(0, 2, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 160,
            Background = new SolidColorBrush(Color.FromArgb(0xC0, 0x1E, 0x1E, 0x20)),
            Child = new TextBlock { Text = name, Foreground = Brushes.White, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis },
        };

        var root = new StackPanel
        {
            Margin = new Thickness(10),
            Opacity = 0.72,
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.35 },
        };
        root.Children.Add(stack);
        root.Children.Add(label);
        Content = root;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        // Мышь проходит сквозь окно — иначе бросали бы файлы «на картинку».
        NativeMethods.AddExStyle(hwnd, NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | 0x20 /* WS_EX_TRANSPARENT */ | 0x80000 /* WS_EX_LAYERED */);
    }

    private void Follow()
    {
        if (!NativeMethods.GetCursorPos(out var p)) return;
        var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var pt = m.Transform(new Point(p.X, p.Y));
        Left = pt.X - 20;
        Top = pt.Y - 14;
    }

    /// <summary>Перетащить, показывая «призрак» под курсором. Возвращает результат DoDragDrop.</summary>
    public static DragDropEffects Run(DependencyObject source, DataObject data, DragDropEffects allowed,
        IReadOnlyList<ImageSource?> icons, string name, int count)
    {
        DragGhost? ghost = null;
        try
        {
            ghost = new DragGhost(icons, name, count);
            ghost.Show();
            ghost.Follow();
        }
        catch { ghost = null; }

        GiveFeedbackEventHandler feedback = (_, _) => ghost?.Follow();
        QueryContinueDragEventHandler query = (_, _) => ghost?.Follow();
        if (source is UIElement el)
        {
            el.GiveFeedback += feedback;
            el.QueryContinueDrag += query;
        }
        try
        {
            return DragDrop.DoDragDrop(source, data, allowed);
        }
        finally
        {
            if (source is UIElement el2)
            {
                el2.GiveFeedback -= feedback;
                el2.QueryContinueDrag -= query;
            }
            ghost?.Close();
        }
    }
}
