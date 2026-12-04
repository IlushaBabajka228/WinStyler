using System.Windows;
using System.Windows.Controls;

namespace WinStyler.Modules.Docking;

/// <summary>
/// Ставит содержимое в нужное место вдоль края: <see cref="Along"/> = 0 — в начале (слева / сверху),
/// 0,5 — по центру, 1 — в конце. Поперёк края — по выравниванию самого содержимого.
/// Место считается по «спокойному» Dock (без увеличения), а увеличение (<see cref="Growth"/>)
/// раздаётся поровну в обе стороны, как в macOS: иконка под курсором стоит на месте.
/// У края экрана расти некуда — Dock сдвигается, и этот сдвиг (<see cref="Shift"/>)
/// нужен, чтобы перевести курсор в координаты неподвижной раскладки.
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

    /// <summary>На сколько DIP Dock сейчас длиннее «спокойного» (увеличение иконок).</summary>
    public double Growth
    {
        get => _growth;
        set
        {
            if (Math.Abs(value - _growth) < 0.01) return;
            _growth = value;
            InvalidateArrange();
        }
    }
    private double _growth;

    /// <summary>Центр «спокойного» Dock вдоль края (в координатах этой панели) — от него считается волна увеличения.</summary>
    public double StaticCenter { get; private set; }

    /// <summary>Насколько Dock сдвинут от положения «растёт поровну в обе стороны» (у края экрана — на половину увеличения).</summary>
    public double Shift { get; private set; }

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
                y = StartAlong(final.Height, h);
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
                x = StartAlong(final.Width, w);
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

    /// <summary>Начало Dock вдоль края длиной <paramref name="length"/> на полосе <paramref name="total"/>.</summary>
    private double StartAlong(double total, double length)
    {
        double calm = Math.Max(0, length - _growth);
        double start = (total - calm) * _along;   // «спокойный» Dock
        double ideal = start - (length - calm) / 2;   // увеличение — поровну в обе стороны
        double actual = Math.Clamp(ideal, 0, Math.Max(0, total - length));
        StaticCenter = start + calm / 2;
        Shift = actual - ideal;
        return actual;
    }

    /// <summary>Поперёк края: доля от свободного места или растянуть (-1).</summary>
    private static (double Pos, double Size) Cross(double fraction, double total, double desired) =>
        fraction < 0 ? (0, total) : ((total - desired) * fraction, desired);
}
