using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WinStyler.Core.Controls;
using WinStyler.Core.Settings;
using WinStyler.Modules.Actions;
using WinStyler.Core.Localization;

namespace WinStyler.SettingsUi;

/// <summary>Список своих кнопок / биндов строки меню с добавлением, правкой и удалением.</summary>
public sealed class ActionsList : ContentControl
{
    private static List<CustomAction> Actions => SettingsStore.Current.MenuBar.Actions;

    public ActionsList() => Rebuild();

    private void Rebuild()
    {
        var card = new StackPanel();
        foreach (var a in Actions.ToList())
        {
            var row = new DockPanel();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(buttons, Dock.Right);
            var edit = new Button { Content = L.T("Изменить"), Style = SettingsPage.Res<Style>("MacButton") };
            var del = new Button { Content = L.T("Удалить"), Style = SettingsPage.Res<Style>("MacButton"), Margin = new Thickness(6, 0, 0, 0) };
            var action = a;
            edit.Click += (_, _) => { if (ActionEditor.Edit(Window.GetWindow(this), action, false)) Save(); };
            del.Click += (_, _) => { Actions.Remove(action); Save(); };
            buttons.Children.Add(edit);
            buttons.Children.Add(del);
            row.Children.Add(buttons);

            var icon = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(a.Label) ? "•" : a.Label, Width = 34, FontSize = 16, VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI Emoji, Segoe UI Symbol"),
            }.WithResource(TextBlock.ForegroundProperty, "Theme.Text");
            row.Children.Add(icon);
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = a.Title }.WithResource(TextBlock.ForegroundProperty, "Theme.Text"));
            string hk = a.Hotkey.Length == 0 ? L.T("без горячей клавиши")
                : HotkeyService.Failed.Contains(a.Hotkey) ? L.F("{0} — занято другой программой", a.Hotkey) : a.Hotkey;
            info.Children.Add(new TextBlock
            {
                Text = $"{hk} · {(a.ShowInMenuBar ? L.T("в строке меню") : L.T("только бинд"))} · {a.Target}",
                Style = SettingsPage.Res<Style>("Hint"), TextTrimming = TextTrimming.CharacterEllipsis,
            });
            row.Children.Add(info);
            card.Children.Add(new Border { Style = SettingsPage.Res<Style>("Row"), Child = row });
        }

        var add = new Button { Content = L.T("Добавить…"), Style = SettingsPage.Res<Style>("AccentButton"), HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += (_, _) =>
        {
            var m = new MacMenu();
            m.Header(L.T("Готовые"));
            foreach (var (title, label, target) in ActionRunner.Presets)
            {
                var (t, l, g) = (title, label, target);
                m.Item($"{l}  {t}", () => AddNew(new CustomAction { Title = t, Label = l, Target = g }));
            }
            m.Separator().Item(L.T("Своя программа, файл, ссылка или команда…"), () => AddNew(new CustomAction()));
            m.ShowBelow(add, 4);
        };
        var addRow = new DockPanel();
        addRow.Children.Add(add);
        card.Children.Add(new Border { Style = SettingsPage.Res<Style>("RowLast"), Child = addRow });

        Content = new Border { Style = SettingsPage.Res<Style>("Card"), Child = card };
    }

    private void AddNew(CustomAction a)
    {
        if (!ActionEditor.Edit(Window.GetWindow(this), a, true)) return;
        Actions.Add(a);
        Save();
    }

    private void Save()
    {
        SettingsStore.NotifyChanged();
        Rebuild();
    }
}
