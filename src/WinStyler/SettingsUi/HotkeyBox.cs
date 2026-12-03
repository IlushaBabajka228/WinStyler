using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WinStyler.Core.Localization;
using WinStyler.Modules.Actions;

namespace WinStyler.SettingsUi;

/// <summary>
/// Поле «нажмите сочетание»: запоминает нажатое сочетание с Ctrl, Alt или Win; Backspace / Delete — убрать.
/// </summary>
public static class HotkeyBox
{
    /// <summary>Само поле (рамка с TextBox внутри); текущее сочетание — в <see cref="Value"/>.</summary>
    public static Border Create(string current, double width, Action<string>? changed = null)
    {
        var field = StylePage.Field(current, width);
        var tb = (TextBox)field.Child;
        tb.IsReadOnly = true;
        tb.IsReadOnlyCaretVisible = false;
        tb.Cursor = Cursors.Hand;
        tb.ToolTip = L.T("Нажмите сочетание клавиш (Backspace — убрать)");
        tb.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Tab) return;
            e.Handled = true;
            if (key is Key.Back or Key.Delete)
            {
                tb.Text = "";
                changed?.Invoke("");
                return;
            }
            if (HotkeyService.Format(Keyboard.Modifiers, key) is not string combo) return;
            if (Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
            {
                tb.Text = L.T("Нужен Ctrl, Alt или Win");
                return;
            }
            tb.Text = combo;
            changed?.Invoke(combo);
        };
        return field;
    }

    /// <summary>Сочетание из поля, если оно настоящее (а не подсказка), иначе пустая строка.</summary>
    public static string Value(Border field)
    {
        string text = ((TextBox)field.Child).Text;
        return HotkeyService.TryParse(text, out _, out _) ? text : "";
    }
}
