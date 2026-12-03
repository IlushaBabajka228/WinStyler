using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WinStyler.Modules.MenuBar;

/// <summary>
/// Поворачивает надпись вдоль вертикальной строки меню (читается снизу вверх).
/// Обычный LayoutTransform здесь не годится: при бесконечной высоте WPF ужимает повёрнутый текст
/// до ширины строки, и «Windows Terminal» превращался в «Win…». Здесь текст меряется без ограничения по длине
/// (его ограничивает только свой MaxWidth). Если <see cref="IsSideways"/> выключено — просто обёртка.
/// </summary>
public sealed class SidewaysBox : Decorator
{
    private static readonly RotateTransform Rotation = MakeRotation();

    private bool _sideways;

    public bool IsSideways
    {
        get => _sideways;
        set
        {
            if (value == _sideways) return;
            _sideways = value;
            if (Child != null) Child.RenderTransform = value ? Rotation : Transform.Identity;
            InvalidateMeasure();
        }
    }

    public SidewaysBox() { }

    public SidewaysBox(UIElement child, bool sideways)
    {
        Child = child;
        IsSideways = sideways;
        child.RenderTransform = sideways ? Rotation : Transform.Identity;
    }

    private static RotateTransform MakeRotation()
    {
        var r = new RotateTransform(-90);
        r.Freeze();
        return r;
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (Child == null) return new Size();
        if (!_sideways) return base.MeasureOverride(constraint);
        Child.Measure(new Size(constraint.Height, constraint.Width));
        var d = Child.DesiredSize;
        return new Size(d.Height, d.Width);
    }

    protected override Size ArrangeOverride(Size size)
    {
        if (Child == null) return size;
        if (!_sideways) return base.ArrangeOverride(size);
        // Поворот на -90° вокруг левого верхнего угла: ставим ребёнка у нижнего края, он «встаёт» вверх.
        Child.RenderTransform = Rotation;
        Child.Arrange(new Rect(0, size.Height, size.Height, size.Width));
        return size;
    }
}
