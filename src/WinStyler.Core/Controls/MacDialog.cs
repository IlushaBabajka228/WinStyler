using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WinStyler.Core.Interop;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Controls;

/// <summary>
/// Окно-вопрос в стиле macOS (вместо серого MessageBox Windows):
/// заголовок, пояснение и кнопки справа. Enter — главная кнопка, Esc — отмена.
/// </summary>
public sealed class MacDialog : Window
{
    private bool _result;
    private readonly TextBox? _input;

    private MacDialog(string title, string text, string ok, string? cancel, bool destructive, string? input = null)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Transparent;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 13;
        Title = title;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        var panel = new StackPanel { Width = 300, Margin = new Thickness(20, 18, 20, 16) };
        var head = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13.5, TextWrapping = TextWrapping.Wrap };
        head.SetResourceReference(TextBlock.ForegroundProperty, "Glass.Text");
        panel.Children.Add(head);
        if (!string.IsNullOrEmpty(text))
        {
            var body = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            body.SetResourceReference(TextBlock.ForegroundProperty, "Glass.SubText");
            panel.Children.Add(body);
        }

        if (input != null)
        {
            _input = new TextBox { Text = input, FontSize = 13, Padding = new Thickness(7, 5, 7, 5), Margin = new Thickness(0, 12, 0, 0), BorderThickness = new Thickness(1) };
            _input.SetResourceReference(BackgroundProperty, "Glass.Control");
            _input.SetResourceReference(ForegroundProperty, "Glass.Text");
            _input.SetResourceReference(BorderBrushProperty, "Glass.Separator");
            _input.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Glass.Text");
            _input.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.SelectionBrushProperty, "Theme.Accent");
            panel.Children.Add(_input);
            Loaded += (_, _) => { _input.Focus(); _input.SelectAll(); };
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        if (cancel != null) buttons.Children.Add(MakeButton(cancel, primary: false, destructive: false, () => Finish(false)));
        buttons.Children.Add(MakeButton(ok, primary: true, destructive, () => Finish(true)));
        panel.Children.Add(buttons);

        var chrome = new Border { Child = panel };
        chrome.SetResourceReference(Border.BackgroundProperty, "Glass.MenuTint");
        Content = chrome;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Finish(false); e.Handled = true; }
            else if (e.Key == Key.Enter) { Finish(true); e.Handled = true; }
        };
        Loaded += (_, _) =>
        {
            panel.Opacity = 0;
            panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        };
    }

    private Border MakeButton(string text, bool primary, bool destructive, Action click)
    {
        var label = new TextBlock { Text = text, HorizontalAlignment = HorizontalAlignment.Center };
        var b = new Border
        {
            Child = label, CornerRadius = new CornerRadius(6), Padding = new Thickness(16, 5, 16, 6), MinWidth = 86,
            Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand,
        };
        if (primary && destructive)
        {
            b.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A));
            label.Foreground = Brushes.White;
        }
        else if (primary)
        {
            b.SetResourceReference(Border.BackgroundProperty, "Theme.Accent");
            label.SetResourceReference(TextBlock.ForegroundProperty, "Theme.AccentText");
        }
        else
        {
            b.SetResourceReference(Border.BackgroundProperty, "Theme.Hover");
            label.SetResourceReference(TextBlock.ForegroundProperty, "Glass.Text");
        }
        b.MouseEnter += (_, _) => b.Opacity = 0.85;
        b.MouseLeave += (_, _) => b.Opacity = 1;
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    private void Finish(bool ok)
    {
        _result = ok;
        Close();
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
        Glass.SetBorderColor(hwnd, ThemeManager.IsDark ? Color.FromRgb(0x55, 0x55, 0x5A) : Color.FromRgb(0xC8, 0xC8, 0xCE));
    }

    private static bool Run(Window? owner, MacDialog d)
    {
        if (owner is { IsVisible: true })
        {
            d.Owner = owner;
            d.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        d.ShowDialog();
        return d._result;
    }

    /// <summary>Спросить подтверждение. destructive — главная кнопка красная (удаление).</summary>
    public static bool Confirm(Window? owner, string title, string text, string ok, bool destructive = false, string? cancel = null) =>
        Run(owner, new MacDialog(title, text, ok, cancel ?? L.T("Отмена"), destructive));

    /// <summary>Спросить строку (например, название). null — отменили или ввели пустое.</summary>
    public static string? Prompt(Window? owner, string title, string initial, string ok)
    {
        var d = new MacDialog(title, "", ok, L.T("Отмена"), false, initial);
        if (!Run(owner, d)) return null;
        var text = d._input?.Text.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    /// <summary>Просто сообщение с кнопкой «ОК».</summary>
    public static void Alert(Window? owner, string title, string text = "") =>
        Run(owner, new MacDialog(title, text, L.T("ОК"), null, false));
}
