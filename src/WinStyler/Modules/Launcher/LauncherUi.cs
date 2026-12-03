using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using WinStyler.Core.Controls;
using WinStyler.Core.Icons;
using WinStyler.Core.Interop;
using WinStyler.Core.Localization;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;

namespace WinStyler.Modules.Launcher;

/// <summary>
/// Общая основа «Пуска» и поиска: стеклянное окно без рамки поверх всего, прячется при клике мимо и по Esc.
/// Окно не закрывается, а прячется — так следующее открытие мгновенное.
/// </summary>
public abstract class LauncherWindow : Window
{
    protected readonly Border Chrome;
    protected readonly ContentControl Body;
    private bool _dismissing;

    protected LauncherWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        // Обычно окно не layered: так Windows 11 сама скругляет углы и даёт тень.
        // Layered — только для своей формы, которую Windows не умеет (её прозрачные углы честно прозрачны).
        IsLayered = UseLayered;
        AllowsTransparency = IsLayered;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)FindResource("UiFont");
        FontSize = 13.5;
        SetResourceReference(ForegroundProperty, "Glass.Text");

        Body = new ContentControl { RenderTransform = new TranslateTransform(), Opacity = 0 };
        Chrome = new Border { Child = Body, CornerRadius = new CornerRadius(14) };
        bool glass = SettingsStore.Current.Appearance.Glass;
        if (glass) Chrome.SetResourceReference(Border.BackgroundProperty, "Glass.FlyoutTint");
        else Chrome.SetResourceReference(Border.BackgroundProperty, "Theme.WindowBg");
        Content = Chrome;

        Deactivated += (_, _) =>
        {
            // Открыто своё контекстное меню или диалог — это не «клик мимо».
            if (MacMenu.OpenCount > 0 || OwnedWindows.Count > 0) return;
            // Сразу после открытия фокус иногда уводит сама Windows (отпускание клавиши Win, полноэкранная игра) —
            // окно мелькало и пропадало. Первые полсекунды не сдаёмся и забираем фокус обратно.
            if (IsShown && (DateTime.Now - _presentedAt).TotalMilliseconds < 600 && _reclaims < 3 && !UserClickedElsewhere())
            {
                _reclaims++;
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => { if (IsShown) Launcher.ForceForeground(this); });
                return;
            }
            Dismiss();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !e.Handled && OnEscape())
            {
                e.Handled = true;
                Dismiss();
            }
        };
    }

    /// <summary>Окно с попиксельной прозрачностью (решается при создании окна, потом не меняется).</summary>
    protected virtual bool UseLayered => false;

    public bool IsLayered { get; }

    /// <summary>Esc: true — закрыть окно, false — уже обработано внутри (например, очищен поиск).</summary>
    protected virtual bool OnEscape() => true;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.AddExStyle(hwnd, NativeMethods.WS_EX_TOOLWINDOW);
        if (IsLayered) return;   // форму, рамку и стекло такое окно делает само
        Glass.PrepareTransparent(this);
        if (SettingsStore.Current.Appearance.Glass) Glass.SetBlur(hwnd, true);
        Glass.SetRoundCorners(hwnd, true);
        Glass.SetDarkFrame(hwnd, ThemeManager.IsDark);
        Glass.SetBorderColor(hwnd, ThemeManager.IsDark ? Color.FromRgb(0x55, 0x55, 0x5A) : Color.FromRgb(0xC8, 0xC8, 0xCE));
    }

    /// <summary>Где поставить окно (DIP). Вызывается перед каждым показом.</summary>
    protected abstract void Place();

    protected virtual void OnPresent() { }

    // Каждое открытие/закрытие получает свой номер: запоздавшее «спрятать» от прошлого закрытия
    // не трогает окно, которое уже открыли заново.
    private int _generation;

    /// <summary>Окно на экране и не в процессе закрытия.</summary>
    public bool IsShown => IsVisible && !_dismissing;

    private DateTime _presentedAt;
    private int _reclaims;

    /// <summary>Пользователь сам кликнул куда-то (кнопка мыши сейчас нажата) — это настоящий «клик мимо».</summary>
    private static bool UserClickedElsewhere() =>
        (NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0 || (NativeMethods.GetAsyncKeyState(0x02) & 0x8000) != 0;

    /// <summary>Окно показано и сейчас активно (а не спряталось позади полноэкранного окна).</summary>
    public bool IsForeground => IsShown && IsActive;

    /// <summary>Окно уже на экране, но потеряло фокус или ушло под другое окно — просто поднять его, без анимации.</summary>
    public void Reactivate()
    {
        _presentedAt = DateTime.Now;
        _reclaims = 0;
        Launcher.ForceForeground(this);
    }

    public void Present()
    {
        _presentedAt = DateTime.Now;
        _reclaims = 0;
        _generation++;
        _dismissing = false;
        OnPresent();
        Place();
        Body.BeginAnimation(OpacityProperty, null);
        Body.Opacity = 0;
        Show();
        Launcher.ForceForeground(this);
        Animate(true);
    }

    public void Dismiss()
    {
        if (_dismissing || !IsVisible) return;
        _dismissing = true;
        int gen = ++_generation;
        Animate(false);
        // Прячем по таймеру, а не по окончанию анимации: событие Completed иногда не приходит,
        // и тогда на экране оставалась пустая прозрачная рамка.
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (gen == _generation) HideNow();
        };
        timer.Start();
    }

    /// <summary>Спрятать сразу и привести окно в исходное состояние.</summary>
    private void HideNow()
    {
        _dismissing = true;
        Hide();
        Body.BeginAnimation(OpacityProperty, null);
        Body.Opacity = 0;
        OnDismissed();
    }

    protected virtual void OnDismissed() { }

    /// <summary>Сделать дело после того, как окно спрячется (чтобы фокус вернулся туда, где был, — для эмодзи, буфера и т.п.).</summary>
    public void RunAfterDismiss(Action action)
    {
        _generation++;
        HideNow();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            try { action(); }
            catch (Exception ex) { MacDialog.Alert(null, L.T("Не получилось"), ex.Message); }
        });
    }

    protected virtual double SlideFrom => 10;

    private void Animate(bool show)
    {
        var duration = TimeSpan.FromMilliseconds(show ? 200 : 120);
        var ease = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn };
        var opacity = new DoubleAnimation(show ? 0 : 1, show ? 1 : 0, duration) { EasingFunction = ease };
        Body.BeginAnimation(OpacityProperty, opacity);
        Body.RenderTransform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(show ? SlideFrom : 0, show ? 0 : SlideFrom * 0.6, duration) { EasingFunction = ease });
    }

    /// <summary>Рабочая область экрана, на котором курсор (DIP).</summary>
    protected Rect ScreenArea()
    {
        NativeMethods.GetCursorPos(out var p);
        var mon = NativeMethods.MonitorFromPoint(p, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new NativeMethods.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        NativeMethods.GetMonitorInfo(mon, ref info);
        var primary = NativeMethods.PrimaryMonitorRect();
        double scale = (primary.Right - primary.Left) / SystemParameters.PrimaryScreenWidth;
        if (scale <= 0 || double.IsNaN(scale)) scale = 1;
        var b = info.rcMonitor;
        return new Rect(b.Left / scale, b.Top / scale, (b.Right - b.Left) / scale, (b.Bottom - b.Top) / scale);
    }
}

/// <summary>Мелкие помощники для разметки «Пуска» и поиска.</summary>
internal static class Ui
{
    public static TextBlock Text(string text, double size = 13.5, FontWeight? weight = null, string brush = "Glass.Text")
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    public static TextBlock Glyph(string glyph, double size, Brush? brush = null)
    {
        var t = new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
            FontSize = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (brush != null) t.Foreground = brush;
        else t.SetResourceReference(TextBlock.ForegroundProperty, "Glass.Text");
        return t;
    }

    public static Brush BrushOf(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;

    /// <summary>Цветная скруглённая плитка со значком (для настроек и команд).</summary>
    public static FrameworkElement GlyphTile(string glyph, string color, double size)
    {
        var c = (Color)ColorConverter.ConvertFromString(color);
        var light = Color.FromArgb(255, (byte)Math.Min(255, c.R + 40), (byte)Math.Min(255, c.G + 40), (byte)Math.Min(255, c.B + 40));
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.24),
            Background = new LinearGradientBrush(light, c, 90),
            Child = Glyph(glyph, size * 0.52, Brushes.White),
        };
    }

    /// <summary>Иконка: файл/программа через Shell, иначе плитка со значком.</summary>
    public static FrameworkElement IconFor(SearchResult r, double size)
    {
        if (r.IconPath == null) return GlyphTile(r.Glyph ?? "", r.GlyphColor, size);
        if (r.Kind == ResultKind.File && IconLoader.IsPicture(r.IconPath)) return PictureTile(r.IconPath, size);
        var img = new Image { Width = size, Height = size, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        Launcher.Icon(r.IconPath, r.Kind == ResultKind.App, size > 40 ? 256 : 96, i => img.Source = i);
        return img;
    }

    /// <summary>
    /// Картинка — своей миниатюрой со скруглёнными углами (как в macOS), а не значком: значок картинки
    /// у Windows часто «лист бумаги» с логотипом просмотрщика, и выглядит как лишняя рамка.
    /// Если Windows миниатюру не строит — обычный значок.
    /// </summary>
    private static FrameworkElement PictureTile(string path, double size)
    {
        var tile = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(Math.Round(size * 0.2)) };
        int px = (int)Math.Ceiling(size * 2);   // с запасом на масштаб экрана
        Launcher.Thumbnail(path, px, thumb =>
        {
            if (thumb != null)
            {
                var brush = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
                tile.Background = brush;
                return;
            }
            var img = new Image { Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            Launcher.Icon(path, false, size > 40 ? 256 : 96, i => img.Source = i);
            tile.Child = img;
        });
        return tile;
    }

    /// <summary>Кнопка-строка с подсветкой при наведении.</summary>
    public static Border HoverBox(UIElement child, Thickness padding, double radius = 8)
    {
        var b = new Border { Child = child, Padding = padding, CornerRadius = new CornerRadius(radius), Background = Brushes.Transparent, Cursor = Cursors.Arrow };
        b.MouseEnter += (_, _) => { if (b.Tag is not "selected") b.SetResourceReference(Border.BackgroundProperty, "Glass.Hover"); };
        b.MouseLeave += (_, _) => { if (b.Tag is not "selected") b.Background = Brushes.Transparent; };
        return b;
    }

    public static Border Separator(Thickness margin)
    {
        var s = new Border { Height = 1, Margin = margin };
        s.SetResourceReference(Border.BackgroundProperty, "Glass.Separator");
        return s;
    }

    /// <summary>Круглая аватарка пользователя (или инициалы).</summary>
    public static FrameworkElement Avatar(double size)
    {
        var pic = UserInfo.Picture;
        if (pic != null)
            return new Ellipse { Width = size, Height = size, Fill = new ImageBrush(pic) { Stretch = Stretch.UniformToFill } };
        var g = new Grid { Width = size, Height = size };
        g.Children.Add(new Ellipse { Fill = new LinearGradientBrush(Color.FromRgb(0x9A, 0x9A, 0xA2), Color.FromRgb(0x6A, 0x6A, 0x72), 90) });
        var t = new TextBlock
        {
            Text = UserInfo.Initials,
            Foreground = Brushes.White,
            FontSize = size * 0.4,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        g.Children.Add(t);
        return g;
    }
}
