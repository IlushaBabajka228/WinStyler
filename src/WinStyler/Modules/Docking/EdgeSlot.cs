using System.Windows;
using System.Windows.Controls;

namespace WinStyler.Modules.Docking;

/// <summary>
/// Ставит содержимое в нужное место вдоль края: <see cref="Along"/> = 0 — в начале (слева / сверху),
/// 0,5 — по центру, 1 — в конце. Поперёк края — по выравниванию самого содержимого.
/// Когда Dock растёт (увеличение иконок, новые программы), он растёт «от своей точки»,
/// а не съезжает: свободное место всегда делится в той же пропорции.
/// </summary>
public sealed class EdgeSlot : Panel
{
    private double _along = 0.5;
    private bool _vertical;

    /// <summary>Положение вдоль края: 0…1.</summary>
    public double Along
    {
        get => _along;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (Math.Abs(value - _along) < 0.0001) return;
            _along = value;
            InvalidateArrange();
        }
    }

    /// <summary>Край вертикальный (Dock слева или справа) — содержимое двигается сверху вниз.</summary>
    public bool Vertical
    {
        get => _vertical;
        set
        {
            if (value == _vertical) return;
            _vertical = value;
            InvalidateArrange();
        }
    }

    protected override Size MeasureOverride(Size available)
    {
        var size = new Size();
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(available);
            size.Width = Math.Max(size.Width, child.DesiredSize.Width);
            size.Height = Math.Max(size.Height, child.DesiredSize.Height);
        }
        return size;
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (UIElement child in InternalChildren)
        {
            var d = child.DesiredSize;
            var fe = child as FrameworkElement;
            double x, y, w = d.Width, h = d.Height;
            if (_vertical)
            {
                y = (final.Height - h) * _along;
                (x, w) = Cross(fe?.HorizontalAlignment switch
                {
                    HorizontalAlignment.Left => 0,
                    HorizontalAlignment.Right => 1,
                    HorizontalAlignment.Center => 0.5,
                    _ => -1,
                }, final.Width, d.Width);
            }
            else
            {
                x = (final.Width - w) * _along;
                (y, h) = Cross(fe?.VerticalAlignment switch
                {
                    VerticalAlignment.Top => 0,
                    VerticalAlignment.Bottom => 1,
                    VerticalAlignment.Center => 0.5,
                    _ => -1,
                }, final.Height, d.Height);
            }
            child.Arrange(new Rect(Math.Max(0, x), Math.Max(0, y), w, h));
        }
        return final;
    }

    /// <summary>Поперёк края: доля от свободного места или растянуть (-1).</summary>
    private static (double Pos, double Size) Cross(double fraction, double total, double desired) =>
        fraction < 0 ? (0, total) : ((total - desired) * fraction, desired);
}
