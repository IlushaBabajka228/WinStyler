using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using WinStyler.Dock.Interop;
using WinStyler.Dock.Models;
using WinStyler.Dock.Services;

namespace WinStyler.Dock;

public partial class MainWindow : Window
{
    private const double ItemMargin = 3;    // отступ между иконками (с каждой стороны)
    private const double PlatePadding = 8;  // отступ иконок от краёв подложки
    private const double BottomGap = 8;     // зазор между доком и низом экрана
    private const double LabelZone = 60;    // место над иконками под подпись

    private DockSettings _settings = null!;
    private readonly ObservableCollection<DockItem> _items = new();
    private Point? _mouse;                  // позиция курсора относительно Items, null = курсор не над доком
    private DateTime _lastFrame = DateTime.Now;
    private static readonly Brush HoverZoneBrush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));

    public MainWindow()
    {
        InitializeComponent();
        Items.ItemsSource = _items;
        LoadSettings();

        SourceInitialized += (_, _) => ApplyToolWindowStyle();
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.Invoke(PositionWindow);
        CompositionTarget.Rendering += OnFrame;
    }

    // ---------- Настройки и иконки ----------

    private void LoadSettings()
    {
        _settings = DockSettings.Load();
        _items.Clear();
        foreach (var entry in _settings.Items)
            _items.Add(CreateItem(entry));

        Plate.Height = _settings.IconSize + PlatePadding * 2;
        Items.Margin = new Thickness(PlatePadding, 0, PlatePadding, PlatePadding);
        DockArea.Margin = new Thickness(0, 0, 0, BottomGap);
        Height = _settings.MaxIconSize + PlatePadding * 2 + BottomGap + LabelZone;
        PositionWindow();
    }

    private DockItem CreateItem(DockEntry entry) => new()
    {
        Name = entry.Name,
        Path = entry.Path,
        Arguments = entry.Arguments,
        Icon = IconLoader.Load(entry.Path),
        Size = _settings.IconSize,
    };

    private void SaveItems()
    {
        _settings.Items = _items
            .Select(i => new DockEntry { Name = i.Name, Path = i.Path, Arguments = i.Arguments })
            .ToList();
        _settings.Save();
    }

    // ---------- Окно ----------

    /// <summary>Растягиваем прозрачное окно на всю ширину рабочей области и прижимаем к низу.</summary>
    private void PositionWindow()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left;
        Width = area.Width;
        Top = area.Bottom - Height;
    }

    /// <summary>Убираем док из Alt+Tab и не даём ему забирать фокус при клике.</summary>
    private void ApplyToolWindowStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        long style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        style |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));
    }

    // ---------- Анимация (каждый кадр) ----------

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = DateTime.Now;
        double dt = Math.Min(0.05, (now - _lastFrame).TotalSeconds);
        _lastFrame = now;

        double baseSize = _settings.IconSize;
        double maxSize = _settings.MaxIconSize;
        double range = (baseSize + ItemMargin * 2) * _settings.MagnifyRange;

        DockItem? hovered = null;
        FrameworkElement? hoveredElement = null;
        double bestDistance = double.MaxValue;

        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            double target = baseSize;

            if (_mouse is Point m && GetItemElement(i) is FrameworkElement el)
            {
                double center = el.TranslatePoint(new Point(el.ActualWidth / 2, 0), Items).X;
                double distance = Math.Abs(m.X - center);

                // Плавная "волна": косинусная кривая от максимума под курсором до обычного размера на краю.
                if (distance < range)
                    target = baseSize + (maxSize - baseSize) * (Math.Cos(distance / range * Math.PI) + 1) / 2;

                if (distance < el.ActualWidth / 2 + ItemMargin && distance < bestDistance)
                {
                    bestDistance = distance;
                    hovered = item;
                    hoveredElement = el;
                }
            }

            item.Size += (target - item.Size) * Math.Min(1, dt * 16);
            UpdateBounce(item, now, baseSize);
        }

        UpdateLabel(hovered, hoveredElement, dt);
    }

    private FrameworkElement? GetItemElement(int index)
    {
        if (Items.ItemContainerGenerator.ContainerFromIndex(index) is not ContentPresenter cp) return null;
        if (VisualTreeHelper.GetChildrenCount(cp) == 0) return null;
        return VisualTreeHelper.GetChild(cp, 0) as FrameworkElement;
    }

    private static void UpdateBounce(DockItem item, DateTime now, double baseSize)
    {
        if (item.BounceStartedAt is not DateTime started) return;
        double t = (now - started).TotalSeconds;
        if (t > 1.4)
        {
            item.BounceOffset = 0;
            item.BounceStartedAt = null;
            return;
        }
        // Два прыжка по 0.7 секунды
        item.BounceOffset = -Math.Abs(Math.Sin(t * Math.PI / 0.7)) * baseSize * 0.4;
    }

    private void UpdateLabel(DockItem? hovered, FrameworkElement? element, double dt)
    {
        double targetOpacity = hovered != null ? 1 : 0;
        Label.Opacity += (targetOpacity - Label.Opacity) * Math.Min(1, dt * 20);

        if (hovered == null || element == null) return;

        if (LabelText.Text != hovered.Name)
            LabelText.Text = hovered.Name;

        Label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var top = element.TranslatePoint(new Point(element.ActualWidth / 2, 0), this);
        Canvas.SetLeft(Label, top.X - Label.DesiredSize.Width / 2);
        Canvas.SetTop(Label, top.Y + hovered.BounceOffset - Label.DesiredSize.Height - 10);
    }

    // ---------- Мышь ----------

    private void DockArea_MouseMove(object sender, MouseEventArgs e)
    {
        _mouse = e.GetPosition(Items);
        // Пока курсор над доком, вся его область ловит мышь — иначе в щелях между
        // увеличенными иконками курсор "проваливался" бы и док дёргался.
        DockArea.Background = HoverZoneBrush;
    }

    private void DockArea_MouseLeave(object sender, MouseEventArgs e)
    {
        _mouse = null;
        DockArea.Background = null;
    }

    private void Item_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DockItem item)
            Launch(item);
    }

    private void Launch(DockItem item)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = item.Path,
                Arguments = item.Arguments ?? "",
                UseShellExecute = true,
            });
            item.BounceStartedAt = DateTime.Now;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Не удалось запустить «{item.Name}»:\n{ex.Message}", "WinStyler Dock",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------- Перетаскивание файлов в док ----------

    private void DockArea_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (var file in files)
        {
            if (_items.Any(i => string.Equals(i.Path, file, StringComparison.OrdinalIgnoreCase))) continue;
            _items.Add(CreateItem(new DockEntry
            {
                Name = Path.GetFileNameWithoutExtension(file),
                Path = file,
            }));
        }
        SaveItems();
    }

    // ---------- Контекстные меню ----------

    private static DockItem? ItemFromMenu(object sender) =>
        (sender as FrameworkElement)?.DataContext as DockItem;

    private void ItemOpen_Click(object sender, RoutedEventArgs e)
    {
        if (ItemFromMenu(sender) is DockItem item) Launch(item);
    }

    private void ItemReveal_Click(object sender, RoutedEventArgs e)
    {
        if (ItemFromMenu(sender) is DockItem item && File.Exists(item.Path))
            Process.Start("explorer.exe", $"/select,\"{item.Path}\"");
    }

    private void ItemUnpin_Click(object sender, RoutedEventArgs e)
    {
        if (ItemFromMenu(sender) is DockItem item)
        {
            _items.Remove(item);
            SaveItems();
        }
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo { FileName = DockSettings.FilePath, UseShellExecute = true });

    private void Reload_Click(object sender, RoutedEventArgs e) => LoadSettings();

    private void Exit_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();
}
