using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace WinStyler.Dock.Models;

/// <summary>Одна иконка в доке (то, что видно на экране).</summary>
public sealed class DockItem : INotifyPropertyChanged
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public string? Arguments { get; init; }
    public ImageSource? Icon { get; init; }

    private double _size;
    /// <summary>Текущий размер иконки (плавно тянется к целевому).</summary>
    public double Size
    {
        get => _size;
        set { if (Math.Abs(_size - value) < 0.01) return; _size = value; OnChanged(); }
    }

    private double _bounceOffset;
    /// <summary>Смещение вверх при "подпрыгивании" во время запуска.</summary>
    public double BounceOffset
    {
        get => _bounceOffset;
        set { if (Math.Abs(_bounceOffset - value) < 0.01) return; _bounceOffset = value; OnChanged(); }
    }

    public DateTime? BounceStartedAt { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
