using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using WinStyler.Core.Controls;
using WinStyler.Core.Interop;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;
using WinStyler.Modules.Actions;
using WinStyler.Core.Localization;

namespace WinStyler.SettingsUi;

/// <summary>Окно "Своя кнопка / бинд": что запускать, значок в строке меню и горячая клавиша.</summary>
public sealed class ActionEditor : Window
{
    private readonly CustomAction _a;
    private bool _ok;

    private ActionEditor(CustomAction a, bool isNew)
    {
        _a = a;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = Brushes.Transparent;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 13;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        var panel = new StackPanel { Width = 380, Margin = new Thickness(22, 18, 22, 16) };
        panel.Children.Add(new TextBlock { Text = isNew ? L.T("Новая кнопка или бинд") : L.T("Кнопка или бинд"), FontWeight = FontWeights.SemiBold, FontSize = 14 }
            .WithResource(TextBlock.ForegroundProperty, "Theme.Text"));

        var title = Row(panel, L.T("Название"), a.Title, 336);
        var label = Row(panel, L.T("Значок в строке меню (текст или эмодзи)"), a.Label, 120);

        var targetRow = new DockPanel();
        var browse = new Button { Content = L.T("Обзор…"), Style = SettingsPage.Res<Style>("MacButton"), Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(browse, Dock.Right);
        targetRow.Children.Add(browse);
        var target = StylePage.Field(a.Target, double.NaN);
        targetRow.Children.Add(target);
        Caption(panel, L.T("Что открыть: программа, файл, папка, ссылка или команда"));
        panel.Children.Add(targetRow);
        browse.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Title = L.T("Что запускать"), Filter = L.T("Программы и файлы|*.*") };
            if (dlg.ShowDialog(this) == true) Text(target).Text = dlg.FileName;
        };

        var args = Row(panel, L.T("Параметры (необязательно)"), a.Arguments ?? "", 336);

        Caption(panel, L.T("Горячая клавиша — нажмите сочетание (Backspace — убрать)"));
        var hotkey = StylePage.Field(a.Hotkey, 200);
        var hk = Text(hotkey);
        hk.IsReadOnly = true;
        hk.IsReadOnlyCaretVisible = false;
        hk.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.Back or Key.Delete) { hk.Text = ""; return; }
            if (key == Key.Tab) return;
            if (HotkeyService.Format(Keyboard.Modifiers, key) is string combo)
            {
                if (Keyboard.Modifiers == ModifierKeys.None || Keyboard.Modifiers == ModifierKeys.Shift)
                    hk.Text = L.T("Нужен Ctrl, Alt или Win");
                else hk.Text = combo;
            }
        };
        hotkey.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(hotkey);

        var show = new CheckBox { IsChecked = a.ShowInMenuBar, Style = SettingsPage.Res<Style>("MacToggle"), VerticalAlignment = VerticalAlignment.Center };
        var showRow = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(show, Dock.Right);
        showRow.Children.Add(show);
        showRow.Children.Add(new TextBlock { Text = L.T("Показывать кнопку в строке меню"), VerticalAlignment = VerticalAlignment.Center }.WithResource(TextBlock.ForegroundProperty, "Theme.Text"));
        panel.Children.Add(showRow);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var cancel = new Button { Content = L.T("Отмена"), Style = SettingsPage.Res<Style>("MacButton"), MinWidth = 90 };
        var save = new Button { Content = L.T("Сохранить"), Style = SettingsPage.Res<Style>("AccentButton"), MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close();
        save.Click += (_, _) =>
        {
            if (Text(target).Text.Trim().Length == 0) { Text(target).Focus(); return; }
            _a.Title = Text(title).Text.Trim().Length > 0 ? Text(title).Text.Trim() : System.IO.Path.GetFileNameWithoutExtension(Text(target).Text.Trim());
            _a.Label = Text(label).Text.Trim();
            _a.Target = Text(target).Text.Trim();
            _a.Arguments = Text(args).Text.Trim().Length > 0 ? Text(args).Text.Trim() : null;
            _a.Hotkey = HotkeyService.TryParse(hk.Text, out _, out _) ? hk.Text : "";
            _a.ShowInMenuBar = show.IsChecked == true;
            _ok = true;
            Close();
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);

        var chrome = new Border { Child = panel };
        chrome.SetResourceReference(Border.BackgroundProperty, "Theme.WindowBg");
        Content = chrome;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Loaded += (_, _) => Text(title).Focus();
    }

    private static TextBox Text(Border field) => (TextBox)field.Child;

    private static void Caption(Panel panel, string text) =>
        panel.Children.Add(new TextBlock { Text = text, FontSize = 12, Margin = new Thickness(0, 12, 0, 5) }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText"));

    private static Border Row(Panel panel, string caption, string value, double width)
    {
        Caption(panel, caption);
        var f = StylePage.Field(value, width);
        f.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(f);
        return f;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.AddExStyle(hwnd, NativeMethods.WS_EX_TOOLWINDOW);
        Glass.SetRoundCorners(hwnd, true);
        Glass.SetDarkFrame(hwnd, ThemeManager.IsDark);
    }

    /// <summary>Показать редактор. true — пользователь сохранил.</summary>
    public static bool Edit(Window? owner, CustomAction a, bool isNew)
    {
        var w = new ActionEditor(a, isNew);
        if (owner != null)
        {
            w.Owner = owner;
            w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        w.ShowDialog();
        return w._ok;
    }
}
