using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace WinStyler.Modules.Docking;

public enum DockItemKind { App, Separator, Trash, Start }

/// <summary>Одна иконка в Dock.</summary>
public sealed class DockItem : INotifyPropertyChanged
{
    /// <summary>Уникальный id: "pin:путь", "run:ключ", "special:start" и т.п.</summary>
    public required string Id { get; set; }
    public DockItemKind Kind { get; init; } = DockItemKind.App;
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string? Arguments { get; set; }
    public bool IsPinned { get; set; }
    public HashSet<string> MatchKeys { get; init; } = new();
    public List<IntPtr> Windows { get; set; } = new();
    public List<int> Pids { get; set; } = new();

    // ----- Состояние анимации -----
    public double SizeVelocity;
    public double DragVelocityX, DragVelocityY;
    /// <summary>Иконку только что отпустили — она "докатывается" в гнездо мягче соседей.</summary>
    public bool Settling;
    public DateTime? BounceStartedAt { get; set; }
    public bool Appearing { get; set; } = true;
    public bool Removing { get; set; }

    private ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set { _icon = value; OnChanged(); } }

    private double _size;
    public double Size { get => _size; set => Set(ref _size, value); }

    private double _bounceX;
    public double BounceX { get => _bounceX; set => Set(ref _bounceX, value); }

    private double _bounceY;
    public double BounceY { get => _bounceY; set => Set(ref _bounceY, value); }

    /// <summary>Сдвиг перетаскиваемой иконки: она едет за курсором и плавно возвращается на место.</summary>
    private double _dragX;
    public double DragX { get => _dragX; set => Set(ref _dragX, value); }

    private double _dragY;
    public double DragY { get => _dragY; set => Set(ref _dragY, value); }

    /// <summary>Полупрозрачность при перетаскивании за пределы Dock.</summary>
    private double _opacity = 1;
    public double Opacity { get => _opacity; set => Set(ref _opacity, value); }

    /// <summary>Проявление при появлении/исчезновении иконки.</summary>
    private double _fade;
    public double Fade { get => _fade; set => Set(ref _fade, value); }

    /// <summary>Насколько затемнена иконка (нажатие / открыто меню).</summary>
    private double _pressedOpacity;
    public double PressedOpacity { get => _pressedOpacity; set => Set(ref _pressedOpacity, value); }

    /// <summary>Целевое затемнение; к нему плавно стремится <see cref="PressedOpacity"/>.</summary>
    public bool Pressed { get; set; }

    private bool _indicator;
    public bool Indicator
    {
        get => _indicator;
        set
        {
            if (_indicator == value) return;
            _indicator = value;
            OnChanged(nameof(IndicatorVisibility));
        }
    }

    public Visibility IndicatorVisibility => _indicator ? Visibility.Visible : Visibility.Hidden;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set(ref double field, double value, [CallerMemberName] string? name = null)
    {
        if (Math.Abs(field - value) < 0.005) return;
        field = value;
        OnChanged(name);
    }

    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
