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
    private int _choice = -1;
    private readonly TextBox? _input;
    private readonly PasswordBox? _password;
    private readonly List<CheckBox> _checks = new();

    private MacDialog(string title, string text, string ok, string? cancel, bool destructive, string? input = null, bool password = false, IReadOnlyList<(string Label, bool On)>? checks = null)
        : this(title, text, checks != null ? 400 : password ? 340 : 300)
    {
        var panel = _panel;
        if (input != null)
        {
            _input = new TextBox { Text = input };
            AddField(_input);
            _input.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Glass.Text");
            _input.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.SelectionBrushProperty, "Theme.Accent");
            Loaded += (_, _) => { _input.Focus(); _input.SelectAll(); };
        }
        if (password)
        {
            _password = new PasswordBox();
            AddField(_password);
            _password.SetResourceReference(PasswordBox.CaretBrushProperty, "Glass.Text");
            _password.SetResourceReference(PasswordBox.SelectionBrushProperty, "Theme.Accent");
            Loaded += (_, _) => _password.Focus();
        }

        foreach (var (label, on) in checks ?? Array.Empty<(string, bool)>()) AddCheck(label, on);

        var buttons = ButtonRow();
        if (cancel != null) buttons.Children.Add(MakeButton(cancel, primary: false, destructive: false, () => Finish(false)));
        buttons.Children.Add(MakeButton(ok, primary: true, destructive, () => Finish(true)));
        panel.Children.Add(buttons);

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Finish(false); e.Handled = true; }
            else if (e.Key == Key.Enter) { Finish(true); e.Handled = true; }
        };
    }

    /// <summary>Вопрос с несколькими ответами: главный — последний (справа). Esc — ни один.</summary>
    private MacDialog(string title, string text, IReadOnlyList<string> choices, string? check) : this(title, text, 440)
    {
        if (check != null) AddCheck(check, false);
        var buttons = ButtonRow();
        for (int i = 0; i < choices.Count; i++)
        {
            int index = i;
            buttons.Children.Add(MakeButton(choices[i], primary: i == choices.Count - 1, destructive: false, () => { _choice = index; Finish(true); }));
        }
        _panel.Children.Add(buttons);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Finish(false); e.Handled = true; }
            else if (e.Key == Key.Enter) { _choice = choices.Count - 1; Finish(true); e.Handled = true; }
        };
    }

    private readonly StackPanel _panel;

    /// <summary>Общее для всех видов: само окно, заголовок и пояснение.</summary>
    private MacDialog(string title, string text, double width)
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

        var panel = _panel = new StackPanel { Width = width, Margin = new Thickness(20, 18, 20, 16) };
        var head = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13.5, TextWrapping = TextWrapping.Wrap };
        head.SetResourceReference(TextBlock.ForegroundProperty, "Glass.Text");
        panel.Children.Add(head);
        if (!string.IsNullOrEmpty(text))
        {
            var body = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap };
            body.SetResourceReference(TextBlock.ForegroundProperty, "Glass.SubText");
            // Длинный список (например, что удаляем) прокручивается, а кнопки всегда остаются на экране.
            panel.Children.Add(new ScrollViewer
            {
                Content = body, MaxHeight = 320, Margin = new Thickness(0, 6, 0, 0), Focusable = false,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            });
        }

        var chrome = new Border { Child = panel };
        chrome.SetResourceReference(Border.BackgroundProperty, "Glass.MenuTint");
        Content = chrome;

        Loaded += (_, _) =>
        {
            panel.Opacity = 0;
            panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        };
    }

    private static StackPanel ButtonRow() =>
        new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };

    /// <summary>Переключатель под текстом; нажимается и подпись.</summary>
    private void AddCheck(string text, bool on)
    {
        var box = new CheckBox { Style = (Style)Application.Current.FindResource("MacToggle"), IsChecked = on };
        System.Windows.Automation.AutomationProperties.SetName(box, text);
        _checks.Add(box);
        var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        DockPanel.SetDock(box, Dock.Right);
        row.Children.Add(box);
        var label = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 12, 0) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Glass.Text");
        label.MouseLeftButtonUp += (_, _) => box.IsChecked = box.IsChecked != true;
        row.Children.Add(label);
        _panel.Children.Add(row);
    }

    private void AddField(Control field)
    {
        field.FontSize = 13;
        field.Padding = new Thickness(7, 5, 7, 5);
        field.Margin = new Thickness(0, 12, 0, 0);
        field.BorderThickness = new Thickness(1);
        field.SetResourceReference(BackgroundProperty, "Glass.Control");
        field.SetResourceReference(ForegroundProperty, "Glass.Text");
        field.SetResourceReference(BorderBrushProperty, "Glass.Separator");
        _panel.Children.Add(field);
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

    /// <summary>Подтверждение с переключателями. null — отменили, иначе — какие включены.</summary>
    public static bool[]? Confirm(Window? owner, string title, string text, string ok, bool destructive, IReadOnlyList<(string Label, bool On)> checks)
    {
        var d = new MacDialog(title, text, ok, L.T("Отмена"), destructive, checks: checks);
        return Run(owner, d) ? d._checks.Select(c => c.IsChecked == true).ToArray() : null;
    }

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

    /// <summary>Спросить пароль. null — отменили или ничего не ввели.</summary>
    public static string? Password(Window? owner, string title, string text, string ok)
    {
        var d = new MacDialog(title, text, ok, L.T("Отмена"), false, password: true);
        return Run(owner, d) && d._password!.Password.Length > 0 ? d._password.Password : null;
    }

    /// <summary>
    /// Вопрос с несколькими ответами; возвращает номер нажатой кнопки или -1 (Esc). Главная кнопка — последняя.
    /// <paramref name="check"/> — подпись переключателя под текстом («Применить ко всем»).
    /// </summary>
    public static (int Choice, bool Checked) Choose(Window? owner, string title, string text, IReadOnlyList<string> choices, string? check = null)
    {
        var d = new MacDialog(title, text, choices, check);
        Run(owner, d);
        return (d._choice, d._checks.Count > 0 && d._checks[0].IsChecked == true);
    }
}
