using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace WinStyler.Dock.Models;

public enum DockItemKind { App, Separator, Trash, Start }

/// <summary>Одна иконка в доке (то, что видно на экране).</summary>
public sealed class DockItem : INotifyPropertyChanged
{
    /// <summary>Уникальный id: "pin:путь", "run:ключ", "special:start" и т.п.</summary>
    public required string Id { get; init; }
    public DockItemKind Kind { get; init; } = DockItemKind.App;
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string? Arguments { get; set; }
    public bool IsPinned { get; init; }

    /// <summary>Ключи, по которым находим окна этого приложения ("exe:..." / "aumid:...").</summary>
    public HashSet<string> MatchKeys { get; init; } = new();

    /// <summary>Открытые окна приложения (сверху вниз по Z-порядку).</summary>
    public List<IntPtr> Windows { get; set; } = new();

    public DateTime? BounceStartedAt { get; set; }

    private ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set { _icon = value; OnChanged(); } }

    private double _size;
    public double Size { get => _size; set => Set(ref _size, value); }

    private double _bounceX;
    public double BounceX { get => _bounceX; set => Set(ref _bounceX, value); }

    private double _bounceY;
    public double BounceY { get => _bounceY; set => Set(ref _bounceY, value); }

    private double _opacity = 1;
    public double Opacity { get => _opacity; set => Set(ref _opacity, value); }

    private bool _indicator;
    /// <summary>Показывать ли точку "программа запущена".</summary>
    public bool Indicator
    {
        get => _indicator;
        set
        {
            if (_indicator == value) return;
            _indicator = value;
            OnChanged();
            OnChanged(nameof(IndicatorVisibility));
        }
    }

    public Visibility IndicatorVisibility => _indicator ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set(ref double field, double value, [CallerMemberName] string? name = null)
    {
        if (Math.Abs(field - value) < 0.01) return;
        field = value;
        OnChanged(name);
    }

    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
