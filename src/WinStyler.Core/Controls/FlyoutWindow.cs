using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WinStyler.Core.Interop;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;

namespace WinStyler.Core.Controls;

/// <summary>
/// Стеклянное всплывающее окно (как панели в строке меню macOS).
/// Закрывается при клике мимо. Наследники кладут своё содержимое в <see cref="Body"/>.
/// </summary>
public class FlyoutWindow : Window
{
    private readonly Border _chrome;
    private readonly ContentControl _body;
    private double _anchorRight;

    public FlyoutWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)FindResource("UiFont");
        FontSize = 13.5;
        SetResourceReference(ForegroundProperty, "Glass.Text");

        _body = new ContentControl
        {
            RenderTransform = new TranslateTransform(0, -6),
            Opacity = 0,
        };
        _chrome = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 12, 12, 8),
            Child = _body,
        };
        _chrome.SetResourceReference(Border.BackgroundProperty, "Glass.FlyoutTint");
        base.Content = _chrome;

        Closing += (_, _) => _closing = true;
        Deactivated += (_, _) => SafeClose();
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) SafeClose(); };
        SizeChanged += (_, _) => AlignToAnchor();
    }

    private bool _closing;

    /// <summary>Закрыть, если ещё не закрывается (повторный Close во время закрытия — исключение в WPF).</summary>
    public void SafeClose()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    public object? Body
    {
        get => _body.Content;
        set => _body.Content = value;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.AddExStyle(hwnd, NativeMethods.WS_EX_TOOLWINDOW);
        Glass.PrepareTransparent(this);
        Glass.SetBlur(hwnd, SettingsStore.Current.Appearance.Glass);
        Glass.SetRoundCorners(hwnd, true);
        Glass.SetDarkFrame(hwnd, ThemeManager.IsDark);
        Glass.SetBorderColor(hwnd, ThemeManager.IsDark ? Color.FromRgb(0x50, 0x50, 0x55) : Color.FromRgb(0xD0, 0xD0, 0xD5));
    }

    /// <summary>Показать под точкой (в DIP): правый край окна = right, верх = top.</summary>
    public void ShowAt(double right, double top)
    {
        _anchorRight = right;
        _chrome.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Top = top;
        Left = ClampLeft(right - _chrome.DesiredSize.Width);
        Show();
        Activate();
        var watcher = new OutsideClickWatcher(this, SafeClose);
        Closed += (_, _) => watcher.Dispose();

        // Содержимое плавно появляется и чуть "съезжает" вниз — как в macOS.
        var duration = TimeSpan.FromMilliseconds(180);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        _body.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6, 0, duration) { EasingFunction = ease });
    }

    private void AlignToAnchor()
    {
        if (_anchorRight > 0 && IsLoaded) Left = ClampLeft(_anchorRight - ActualWidth);
    }

    private static double ClampLeft(double left) =>
        Math.Max(6, Math.Min(SystemParameters.PrimaryScreenWidth - 6 - 10, left));
}
