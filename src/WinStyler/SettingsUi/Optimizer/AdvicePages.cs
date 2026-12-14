using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using WinStyler.Core.Controls;
using WinStyler.Core.Localization;
using WinStyler.Core.Optimizer;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;

namespace WinStyler.SettingsUi.Optimizer;

/// <summary>Список предлагаемых изменений с галочками: общий для «Лёгкого режима» и «Рекомендаций».</summary>
internal static class PlanView
{
    public static string Key(PlanItem i) => i.Op.Kind + "|" + i.Op.Target;

    public static UIElement Row(PlanItem i, HashSet<string> chosen, Action changed)
    {
        var badges = new List<UIElement>();
        if (i.NeedsAdmin) badges.Add(Ui.Badge(L.T("Права администратора"), Ui.Gray));
        if (!i.CanUndo) badges.Add(Ui.Badge(L.T("Вернуть нельзя"), Ui.Yellow));
        return Ui.Row(null, i.Title, badges, new[] { i.Why, i.Effect }, null, Ui.Check(i.Title, chosen.Contains(Key(i)), on =>
        {
            if (on) chosen.Add(Key(i)); else chosen.Remove(Key(i));
            changed();
        }));
    }

    /// <summary>Показать список и применить, если согласны. false — отказались или получилось не всё.</summary>
    public static async Task<bool> ApplyAsync(Window owner, string question, string title, IReadOnlyList<PlanItem> items)
    {
        bool removes = items.Any(i => i.Op.Kind is OpKind.RemoveApp or OpKind.UninstallProgram), admin = items.Any(i => i.NeedsAdmin);
        string text = string.Join("\n\n", items.GroupBy(i => i.Section).Select(g => g.Key + "\n" + OptimizerHub.ListText(g.Select(i => (i.Title, i.Effect)))));
        if (admin) text += "\n\n" + L.T("Windows спросит права администратора один раз.");
        text += "\n\n" + (items.All(i => i.CanUndo) ? L.T("Всё это можно вернуть в «Истории».") : L.T("Вернуть в «Истории» можно всё, кроме пунктов с меткой «Вернуть нельзя»."));
        var answer = MacDialog.Confirm(owner, question, text, L.T("Применить"), removes, new[] { (OptimizerHub.RestorePointLabel, admin && items.Count > 1) });
        return answer != null && await OptimizerHub.ApplyAsync(owner, title, items.Select(i => i.Op).ToList(), answer[0]);
    }
}

/// <summary>Лёгкий режим: профиль только предлагает список, применяется лишь то, что отмечено.</summary>
internal sealed class LightPage : OptimizerPage
{
    private LightProfile? _profile;
    private HashSet<string> _chosen = new();
    private List<PlanItem> _plan = new();

    public LightPage() : base(L.T("Лёгкий режим"), L.T("Выберите, насколько облегчить Windows, и проверьте список. Применится только отмеченное, и почти всё можно вернуть")) { }

    protected override ScanPart Parts => ScanPart.Info | ScanPart.Startup | ScanPart.Services | ScanPart.Tweaks;

    protected override void OnSnapshot(Snapshot s)
    {
        if (_profile == null) { Select(s, Advisor.Suggest(s.Info)); return; }
        // Новые данные: список обновляем, а выбор пользователя сохраняем.
        var known = _plan.Select(PlanView.Key).ToHashSet();
        _plan = Advisor.Plan(s, _profile.Value);
        _chosen.IntersectWith(_plan.Select(PlanView.Key));
        _chosen.UnionWith(_plan.Where(i => i.Checked && !known.Contains(PlanView.Key(i))).Select(PlanView.Key));
    }

    private void Select(Snapshot s, LightProfile p)
    {
        _profile = p;
        _plan = Advisor.Plan(s, p);
        _chosen = _plan.Where(i => i.Checked).Select(PlanView.Key).ToHashSet();
    }

    protected override void Build(Snapshot s, StackPanel panel)
    {
        var i = s.Info;
        string disk = i.Disk switch { DiskKind.Ssd => "SSD", DiskKind.Hdd => L.T("жёсткий диск"), _ => L.T("тип диска неизвестен") };
        var facts = string.Join(" · ", L.F("память {0}", Ui.Ram(i.RamTotal)), FileOperations.Plural(i.Cores, L.T("ядро"), L.T("ядра"), L.T("ядер")), disk, L.F("в автозагрузке {0}", s.Startup.Count(x => x.Enabled)));
        panel.Children.Add(Ui.Card(Ui.Row(Ui.Tile("\uE7F4", Ui.Blue), i.IsWeak ? L.T("Компьютеру пригодится облегчение") : L.T("Компьютер справляется и так"), null,
            new[] { facts, i.IsWeak ? "" : L.T("Сильного ускорения не ждите: на таком компьютере разница будет небольшой") }, null)));

        var suggested = Advisor.Suggest(i);
        var cards = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(-5, 0, -5, 13) };
        foreach (var (p, name, about) in new[]
                 {
                     (LightProfile.Balanced, "Balanced", L.T("Автозагрузка и запись игр. Windows выглядит и работает как обычно")),
                     (LightProfile.Performance, "Performance", L.T("Ещё фоновые функции, ненужные службы и список лишних приложений")),
                     (LightProfile.Minimal, "Minimal", L.T("Ещё анимации, прозрачность и службы на ваш выбор. Для слабых компьютеров")),
                 })
            cards.Children.Add(Profile(s, p, name, about, p == suggested));
        panel.Children.Add(cards);

        if (_plan.Count == 0) panel.Children.Add(Ui.Hint(L.T("Для этого профиля уже всё сделано")));
        foreach (var g in _plan.GroupBy(x => x.Section))
        {
            panel.Children.Add(Ui.Section(g.Key));
            panel.Children.Add(Ui.Card(g.Select(x => PlanView.Row(x, _chosen, UpdateFooter))));
        }
    }

    private FrameworkElement Profile(Snapshot s, LightProfile p, string name, string about, bool suggested)
    {
        bool on = p == _profile;
        var sp = new StackPanel();
        var head = new WrapPanel();
        head.Children.Add(Ui.Text(name, 15, bold: true));
        if (suggested) head.Children.Add(Ui.Badge(L.T("Подходит вам"), Ui.Green));
        sp.Children.Add(head);
        var t = Ui.Text(about, 12, sub: true);
        t.Margin = new Thickness(0, 5, 0, 0);
        sp.Children.Add(t);
        var card = new Button { Content = new Border { Style = SettingsPage.Res<Style>("Card"), Padding = new Thickness(14, 12, 14, 13), Margin = new Thickness(0), BorderThickness = new Thickness(2), Child = sp } };
        var border = (Border)card.Content;
        if (on) border.SetResourceReference(Border.BorderBrushProperty, "Theme.Accent");
        card.Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        card.Margin = new Thickness(5);
        card.Cursor = Cursors.Hand;
        card.Focusable = false;
        AutomationProperties.SetName(card, name);
        AutomationProperties.SetItemStatus(card, on ? L.T("Выбрано") : "");
        card.Click += (_, _) => { Select(s, p); Render(); };
        return card;
    }

    protected override (string, Button[])? Footer()
    {
        if (_plan.Count == 0) return null;
        var items = _plan.Where(i => _chosen.Contains(PlanView.Key(i))).ToList();
        var apply = Ui.Button(L.T("Применить выбранное…"), () => _ = ApplyAsync(items), accent: true);
        apply.IsEnabled = items.Count > 0;
        return (L.F("Отмечено {0} из {1}", items.Count, _plan.Count), new[] { apply });
    }

    private async Task ApplyAsync(List<PlanItem> items) =>
        await PlanView.ApplyAsync(Owner, L.T("Применить эти изменения?"), L.T("Облегчаю Windows"), items);
}

/// <summary>Рекомендации с полным объяснением.</summary>
internal sealed class AdvicePage : OptimizerPage
{
    private readonly HashSet<string> _open = new();
    private readonly Dictionary<string, HashSet<string>> _chosen = new();
    private static List<string> Dismissed => SettingsStore.Current.Optimizer.Dismissed;

    public AdvicePage() : base(L.T("Рекомендации"), L.T("Составлены по тому, что нашлось на этом компьютере")) { }

    protected override ScanPart Parts => ScanPart.All;

    protected override void Build(Snapshot s, StackPanel panel)
    {
        var list = Advisor.Recommend(s, Dismissed);
        foreach (var r in list) panel.Children.Add(Card(r));
        if (list.Count == 0)
            panel.Children.Add(Ui.Card(Ui.Row(Ui.Tile("\uE73E", Ui.Green), L.T("Советовать нечего"), null, new[] { L.T("Ничего лишнего не нашлось или вы скрыли все рекомендации") }, null)));
        if (OptimizerHub.Scanning && s.Junk.Count == 0) panel.Children.Add(Ui.Hint(L.T("Ещё считаю временные файлы…")));
        if (Dismissed.Count > 0)
        {
            var back = Ui.Link(L.F("Показать скрытые рекомендации ({0})", Dismissed.Count), () => { Dismissed.Clear(); SettingsStore.SaveSoon(); Render(); });
            back.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(back);
        }
    }

    private UIElement Card(Recommendation r)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 14, 0, 14) };
        sp.Children.Add(Ui.Row(Ui.Tile(r.Glyph, r.Color), r.Title, null, new[] { r.Problem }, null));
        var facts = new Grid { Margin = new Thickness(42, 10, 0, 0) };
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        facts.ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var (name, value) in new[] { (L.T("Что сделать"), r.Solution), (L.T("Что это даст"), r.Benefit), (L.T("Чем грозит"), r.Risk) })
        {
            int row = facts.RowDefinitions.Count;
            facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var n = Ui.Text(name, 12.5, sub: true);
            var v = Ui.Text(value, 12.5);
            n.Margin = v.Margin = new Thickness(0, 2, 8, 3);
            Grid.SetRow(n, row); Grid.SetRow(v, row); Grid.SetColumn(v, 1);
            facts.Children.Add(n); facts.Children.Add(v);
        }
        sp.Children.Add(facts);

        if (!_chosen.TryGetValue(r.Id, out var chosen)) _chosen[r.Id] = chosen = r.Items.Where(i => i.Checked).Select(PlanView.Key).ToHashSet();
        bool open = _open.Contains(r.Id);
        if (open && r.Items.Count > 0)
        {
            var items = new StackPanel { Margin = new Thickness(42, 8, 0, 0) };
            foreach (var i in r.Items)
                items.Children.Add(new Border { Style = SettingsPage.Res<Style>(i == r.Items[^1] ? "RowLast" : "Row"), Child = PlanView.Row(i, chosen, Render) });
            sp.Children.Add(items);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(42, 12, 0, 0) };
        if (r.Items.Count > 0)
        {
            var items = r.Items.Where(i => chosen.Contains(PlanView.Key(i))).ToList();
            var apply = Ui.Button(L.F("Применить ({0})…", items.Count), () => _ = PlanView.ApplyAsync(Owner, r.Title, L.T("Применяю рекомендацию"), items), accent: true);
            apply.IsEnabled = items.Count > 0;
            buttons.Children.Add(apply);
            buttons.Children.Add(Ui.Button(open ? L.T("Свернуть список") : L.F("Выбрать из списка ({0})", r.Items.Count), () => { if (!_open.Remove(r.Id)) _open.Add(r.Id); Render(); }));
        }
        else buttons.Children.Add(Ui.Button(L.T("Открыть список"), () => Go(r.Page), accent: true));
        buttons.Children.Add(Ui.Link(L.T("Не показывать"), () => { Dismissed.Add(r.Id); SettingsStore.SaveSoon(); Render(); }));
        foreach (FrameworkElement b in buttons.Children) b.Margin = new Thickness(0, 0, 8, 0);
        sp.Children.Add(buttons);
        return new Border { Style = SettingsPage.Res<Style>("Card"), Child = sp, Margin = new Thickness(0, 0, 0, 14) };
    }
}

/// <summary>История изменений и возврат.</summary>
internal sealed class RestorePage : OptimizerPage
{
    private int _show = 40;

    public RestorePage() : base(L.T("История"), L.T("Всё, что оптимизатор менял в Windows. Прежние значения сохранены, поэтому изменение можно вернуть")) { }

    protected override ScanPart Parts => ScanPart.None;

    protected override void Build(Snapshot s, StackPanel panel)
    {
        bool mock = Engine.System.IsMock;
        panel.Children.Add(Ui.Card(
            Ui.Row(Ui.Tile("\uE777", Ui.Blue), L.T("Точка восстановления Windows"), null, new[] { L.T("Снимок системных файлов и настроек. Личные файлы и приложения из Store в него не входят") },
                Ui.Button(L.T("Создать…"), () => _ = CreatePointAsync())),
            Ui.Row(Ui.Tile("\uE81C", "#5E5CE6"), L.T("Восстановление системы"), null, new[] { L.T("Вернуть всю Windows к одной из точек — окно самой Windows") },
                Ui.Button(L.T("Открыть"), () =>
                {
                    if (mock) MacDialog.Alert(Owner, L.T("Тестовый режим"), L.T("Здесь открылось бы окно Windows"));
                    else ShellActions.Open("rstrui.exe");
                }, name: L.T("Восстановление системы")))));

        var entries = Engine.Journal.Entries;
        panel.Children.Add(Ui.Section(L.T("Изменения")));
        if (entries.Count == 0)
        {
            panel.Children.Add(Ui.Card(Ui.Row(null, L.T("Пока пусто"), null, new[] { L.T("Здесь появится всё, что вы измените через оптимизатор") }, null)));
            return;
        }
        panel.Children.Add(Ui.Card(entries.Take(_show).Select(Row)));
        if (entries.Count > _show) panel.Children.Add(Ui.Button(L.F("Показать ещё ({0})", entries.Count - _show), () => { _show += 100; Render(); }));
        panel.Children.Add(Ui.Hint(L.T("Вернуть нельзя: удалённые файлы и программы, которые удалил их собственный деинсталлятор, — их ставят заново. Если одно и то же меняли несколько раз, сначала возвращается последнее изменение.")));
    }

    private UIElement Row(JournalEntry e)
    {
        var badge = e.Undone ? Ui.Badge(L.T("Возвращено"), Ui.Gray) : e.Status switch
        {
            JournalStatus.Done => Ui.Badge(e.NeedsRestart ? L.T("Готово после перезагрузки") : L.T("Готово"), Ui.Green),
            JournalStatus.Failed => Ui.Badge(L.T("Ошибка"), Ui.Red),
            JournalStatus.Cancelled => Ui.Badge(L.T("Отменено"), Ui.Gray),
            _ => Ui.Badge(L.T("Прервано"), Ui.Yellow), // программу закрыли посреди операции
        };
        string kind = OptimizerHub.KindName(e.Kind) + (e.IsUndo && e.Kind != OpKind.RestoreApp ? " — " + L.T("возврат") : "");
        string old = OptimizerHub.StateName(e, e.Old), now = OptimizerHub.StateName(e, e.New);
        string change = e.Kind == OpKind.Clean ? L.F("освобождено {0}", FileOperations.FormatSize(e.Freed))
            : e.Kind is OpKind.RemoveApp or OpKind.UninstallProgram or OpKind.RestoreApp or OpKind.Deprovision or OpKind.RestorePoint || old.Length == 0 ? ""
            : e.Status == JournalStatus.Done && now.Length > 0 ? $"{old} → {now}" : L.F("было: {0}", old);
        string line = string.Join(" · ", new[] { kind, change, FileOperations.FormatDate(e.Time) }.Where(x => x.Length > 0));
        var undo = Engine.Journal.CanUndo(e) ? Ui.Button(L.T("Вернуть"), () => _ = UndoAsync(e), name: L.F("Вернуть {0}", e.Title)) : null;
        return Ui.Row(null, e.Title, new[] { badge }, new[] { line, e.Error, e.Note }, undo);
    }

    private async Task UndoAsync(JournalEntry e)
    {
        string old = OptimizerHub.StateName(e, e.Old);
        string text = e.Kind == OpKind.RemoveApp ? L.T("Приложение установится снова, но его прежние данные не вернутся.") : L.F("Станет как было: {0}.", old);
        if (SafetyPolicy.NeedsAdmin(Journal.UndoOp(e)!)) text += " " + L.T("Windows спросит права администратора.");
        if (!MacDialog.Confirm(Owner, L.F("Вернуть «{0}»?", e.Title), text, L.T("Вернуть"))) return;
        await OptimizerHub.UndoAsync(Owner, e);
    }

    private async Task CreatePointAsync()
    {
        if (!MacDialog.Confirm(Owner, L.T("Создать точку восстановления?"), L.T("Windows спросит права администратора. Обычно это занимает меньше минуты."), L.T("Создать"))) return;
        await OptimizerHub.ApplyAsync(Owner, L.T("Создаю точку восстановления"), new[] { new OptimizerOp(OpKind.RestorePoint, "", L.T("Точка восстановления Windows")) });
    }
}
