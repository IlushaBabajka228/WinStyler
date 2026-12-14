using System.Windows;
using System.Windows.Controls;
using WinStyler.Core.Controls;
using WinStyler.Core.Localization;
using WinStyler.Core.Optimizer;
using WinStyler.Core.Platform;

namespace WinStyler.SettingsUi.Optimizer;

/// <summary>Компоненты Windows. Изменения копятся и применяются вместе — одним запросом прав администратора.</summary>
internal sealed class FeaturesPage : OptimizerPage
{
    private readonly Dictionary<string, bool> _wanted = new(StringComparer.OrdinalIgnoreCase);
    private Snapshot _snap = new();

    public FeaturesPage() : base(L.T("Компоненты"), L.T("Части Windows, которые можно выключить. Edge, WebView2, Защитник и системные библиотеки сюда не входят — их удалять нельзя")) { }

    protected override ScanPart Parts => ScanPart.Features;

    protected override void OnSnapshot(Snapshot s)
    {
        _snap = s;
        foreach (var f in s.Features) if (_wanted.TryGetValue(f.Id, out bool on) && on == f.Enabled) _wanted.Remove(f.Id);
    }

    protected override void Build(Snapshot s, StackPanel panel)
    {
        foreach (var (title, on) in new[] { (L.T("Включены"), true), (L.T("Выключены"), false) })
        {
            var rows = s.Features.Where(f => f.Enabled == on).ToList();
            if (rows.Count == 0) continue;
            panel.Children.Add(Ui.Section(title));
            panel.Children.Add(Ui.Card(rows.Select(Row)));
        }
        if (s.Features.Count == 0 && s.Errors.All(e => e.Part != ScanPart.Features)) panel.Children.Add(Ui.Hint(L.T("В этой Windows таких компонентов нет")));
        panel.Children.Add(Ui.Card(Ui.Row(null, L.T("Все компоненты Windows"), null, new[] { L.T("Остальными компонентами WinStyler не управляет — их список откроет сама Windows") },
            Ui.Button(L.T("Открыть"), () =>
            {
                if (Engine.System.IsMock) MacDialog.Alert(Owner, L.T("Тестовый режим"), L.T("Здесь открылось бы окно Windows"));
                else ShellActions.Open("optionalfeatures.exe");
            }, name: L.T("Все компоненты Windows")))));
    }

    private UIElement Row(FeatureItem f)
    {
        bool want = _wanted.GetValueOrDefault(f.Id, f.Enabled);
        var badges = new List<UIElement>();
        if (f.Enabled) badges.Add(Ui.RiskBadge(f.Risk));
        if (want != f.Enabled) badges.Add(Ui.Badge(want ? L.T("Будет включён") : L.T("Будет выключен"), Ui.Blue));
        var toggle = Ui.Toggle(f.Name, want, on =>
        {
            if (on == f.Enabled) _wanted.Remove(f.Id); else _wanted[f.Id] = on;
            Render();
        });
        // Нужен другому включённому компоненту: сначала выключают тот.
        toggle.IsEnabled = f.Blocked.Length == 0 || !f.Enabled;
        if (!toggle.IsEnabled) toggle.Opacity = 0.45;
        return Ui.Row(null, f.Name, badges, new[] { f.Description, f.Enabled ? f.Caution : "", f.Blocked }, toggle);
    }

    private List<FeatureItem> Pending => _snap.Features.Where(f => _wanted.TryGetValue(f.Id, out bool on) && on != f.Enabled).ToList();

    protected override (string, Button[])? Footer()
    {
        var p = Pending;
        if (p.Count == 0) return null;
        return (L.F("Изменений: {0}. Понадобятся права администратора", p.Count), new[]
        {
            Ui.Button(L.T("Сбросить"), () => { _wanted.Clear(); Render(); }),
            Ui.Button(L.T("Применить…"), () => _ = ApplyAsync(p), accent: true),
        });
    }

    private async Task ApplyAsync(List<FeatureItem> items)
    {
        string text = OptimizerHub.ListText(items.Select(f => _wanted[f.Id] ? (L.F("Включить: {0}", f.Name), "") : (L.F("Выключить: {0}", f.Name), f.Caution)))
                      + "\n\n" + L.T("Windows спросит права администратора один раз. Может понадобиться перезагрузка.");
        var answer = MacDialog.Confirm(Owner, L.T("Изменить компоненты Windows?"), text, L.T("Применить"), false, new[] { (OptimizerHub.RestorePointLabel, true) });
        if (answer == null) return;
        var ops = items.Select(f => f.SetOp(_wanted[f.Id])).ToList();
        _wanted.Clear();
        await OptimizerHub.ApplyAsync(Owner, L.T("Меняю компоненты Windows"), ops, answer[0]);
    }
}

/// <summary>Службы. «Отключить всё» намеренно нет: у каждой написано, что перестанет работать.</summary>
internal sealed class ServicesPage : OptimizerPage
{
    private readonly Dictionary<string, ServiceStart> _wanted = new(StringComparer.OrdinalIgnoreCase);
    private Snapshot _snap = new();

    public ServicesPage() : base(L.T("Службы"), L.T("Программы, которые Windows держит в фоне. «Вручную» — служба запустится, только когда понадобится; обычно этого достаточно")) { }

    protected override ScanPart Parts => ScanPart.Services;

    protected override void OnSnapshot(Snapshot s)
    {
        _snap = s;
        foreach (var v in s.Services) if (_wanted.TryGetValue(v.Id, out var w) && w == v.Start) _wanted.Remove(v.Id);
    }

    protected override void Build(Snapshot s, StackPanel panel)
    {
        foreach (var (risk, title) in new[]
                 {
                     (RiskLevel.Green, L.T("Можно отключить — нужны немногим")),
                     (RiskLevel.Yellow, L.T("С осторожностью — прочитайте, что перестанет работать")),
                     (RiskLevel.Red, L.T("Защита, сеть и основа Windows — менять нельзя")),
                 })
        {
            var rows = s.Services.Where(v => v.Risk == risk).OrderByDescending(v => v.IsActive).ToList();
            if (rows.Count == 0) continue;
            panel.Children.Add(Ui.Section(title));
            panel.Children.Add(Ui.Card(rows.Select(Row)));
        }
    }

    private UIElement Row(ServiceItem v)
    {
        var want = _wanted.GetValueOrDefault(v.Id, v.Start);
        var badges = new List<UIElement> { Ui.RiskBadge(v.Risk) };
        if (v.Running) badges.Add(Ui.Badge(L.T("Работает"), Ui.Gray));
        if (want != v.Start) badges.Add(Ui.Badge(L.T("Будет изменена"), Ui.Blue));
        FrameworkElement right;
        if (v.Risk == RiskLevel.Red || v.Start == ServiceStart.Other) right = Ui.Text(ServiceRules.StartName(v.Start), 13, sub: true);
        else
        {
            var starts = new[] { ServiceStart.Auto, ServiceStart.Delayed, ServiceStart.Manual, ServiceStart.Disabled };
            right = Ui.Picker(v.Name, starts.Select(x => (ServiceRules.StartName(x), x)).ToArray(), want, x =>
            {
                if (x == v.Start) _wanted.Remove(v.Id); else _wanted[v.Id] = x;
                Render();
            });
        }
        var row = Ui.Row(null, v.Name, badges, new[] { v.Effect }, right);
        row.ToolTip = v.Id + (v.Description.Length > 0 ? "\n" + v.Description : "");
        ToolTipService.SetInitialShowDelay(row, 900);
        return row;
    }

    private List<ServiceItem> Pending => _snap.Services.Where(v => _wanted.TryGetValue(v.Id, out var w) && w != v.Start).ToList();

    protected override (string, Button[])? Footer()
    {
        var p = Pending;
        if (p.Count == 0) return null;
        return (L.F("Изменений: {0}. Понадобятся права администратора", p.Count), new[]
        {
            Ui.Button(L.T("Сбросить"), () => { _wanted.Clear(); Render(); }),
            Ui.Button(L.T("Применить…"), () => _ = ApplyAsync(p), accent: true),
        });
    }

    private async Task ApplyAsync(List<ServiceItem> items)
    {
        string text = OptimizerHub.ListText(items.Select(v => ($"{v.Name}: {ServiceRules.StartName(v.Start)} → {ServiceRules.StartName(_wanted[v.Id])}", _wanted[v.Id] == ServiceStart.Disabled ? v.Effect : "")))
                      + "\n\n" + L.T("Windows спросит права администратора один раз. Прежние настройки сохранятся в «Истории» — вернуть можно в любой момент.");
        var answer = MacDialog.Confirm(Owner, L.T("Изменить службы?"), text, L.T("Применить"), false, new[] { (OptimizerHub.RestorePointLabel, false) });
        if (answer == null) return;
        var ops = items.Select(v => v.SetOp(_wanted[v.Id])).ToList();
        _wanted.Clear();
        await OptimizerHub.ApplyAsync(Owner, L.T("Меняю службы"), ops, answer[0]);
    }
}

/// <summary>Автозагрузка: те же выключатели, что в «Диспетчере задач». Сами программы и их записи не удаляются.</summary>
internal sealed class StartupPage : OptimizerPage
{
    private readonly HashSet<string> _open = new(StringComparer.OrdinalIgnoreCase);

    public StartupPage() : base(L.T("Автозагрузка"), L.T("Что запускается вместе с Windows. Выключение не удаляет программу: её можно открыть самому и включить обратно")) { }

    protected override ScanPart Parts => ScanPart.Startup;

    protected override void Build(Snapshot s, StackPanel panel)
    {
        foreach (var (title, on) in new[] { (L.T("Запускаются с Windows"), true), (L.T("Выключены"), false) })
        {
            var rows = s.Startup.Where(i => i.Enabled == on).ToList();
            if (rows.Count == 0) continue;
            panel.Children.Add(Ui.Section(title));
            panel.Children.Add(Ui.Card(rows.Select(Row)));
        }
        if (s.Startup.Count == 0) panel.Children.Add(Ui.Hint(L.T("В автозагрузке пусто")));
        panel.Children.Add(Ui.Hint(L.T("Программы, которые запускаются через «Планировщик заданий» или как служба, здесь не показаны")));
    }

    private UIElement Row(StartupItem i)
    {
        var badges = new List<UIElement>();
        if (i.FileMissing) badges.Add(Ui.Badge(L.T("Файла нет"), Ui.Yellow));
        if (i.Locked.Length > 0) badges.Add(Ui.Badge(i.Locked, Ui.Red));
        else if (i.NeedsAdmin) badges.Add(Ui.Badge(L.T("Нужны права администратора"), Ui.Gray));
        var toggle = Ui.Toggle(i.Name, i.Enabled, on => _ = SetAsync(i, on));
        // Защиту Windows выключить нельзя, а включить обратно — можно.
        toggle.IsEnabled = i.Locked.Length == 0 || !i.Enabled;
        if (!toggle.IsEnabled) toggle.Opacity = 0.45;
        bool open = _open.Contains(i.Id);
        var more = Ui.Link(open ? L.T("Скрыть") : L.T("Подробнее"), () => { if (!_open.Remove(i.Id)) _open.Add(i.Id); Render(); });
        System.Windows.Automation.AutomationProperties.SetName(more, L.F("Подробнее: {0}", i.Name));
        var line = string.Join(" · ", new[] { i.Publisher, i.Source }.Where(x => x.Length > 0));
        var right = Ui.Horizontal(more, toggle);
        toggle.Margin = new Thickness(8, 0, 0, 0);
        var row = Ui.Row(OptimizerIcons.Make(i.IconPath.Length > 0 ? i.IconPath : i.FilePath, i.Name), i.Name, badges, new[] { line }, right);
        if (!open) return row;

        var sp = new StackPanel();
        sp.Children.Add(row);
        var info = new StackPanel { Margin = new Thickness(42, 8, 0, 0) };
        info.Children.Add(Ui.Text(i.FilePath.Length > 0 ? i.FilePath : L.T("Приложение из Microsoft Store: отдельного файла нет"), 12));
        if (i.Command.Length > 0 && i.Command != i.FilePath) info.Children.Add(Ui.Text(L.F("Команда: {0}", i.Command), 12, sub: true));
        if (i.FilePath.Length > 0 && !i.FileMissing)
        {
            var show = Ui.Button(L.T("Показать файл"), () =>
            {
                if (Engine.System.IsMock) MacDialog.Alert(Owner, L.T("Тестовый режим"), i.FilePath);
                else ShellActions.Open("explorer.exe", $"/select,\"{i.FilePath}\"");
            });
            show.HorizontalAlignment = HorizontalAlignment.Left;
            show.Margin = new Thickness(0, 8, 0, 2);
            info.Children.Add(show);
        }
        sp.Children.Add(info);
        return sp;
    }

    private async Task SetAsync(StartupItem i, bool on)
    {
        await OptimizerHub.ApplyAsync(Owner, on ? L.T("Включаю в автозагрузке") : L.T("Убираю из автозагрузки"), new[] { i.SetOp(on) });
        Render(); // отказ в правах: переключатель возвращается на место
    }
}

/// <summary>Очистка: сначала размер, потом удаление только отмеченного.</summary>
internal sealed class JunkPage : OptimizerPage
{
    private readonly HashSet<string> _chosen = JunkCatalog.All.Where(c => c.Default).Select(c => c.Id).ToHashSet();

    public JunkPage() : base(L.T("Очистка"), L.T("Временные файлы и кэш. Документы, загрузки и обновления Windows не трогаются, занятые файлы пропускаются")) { }

    protected override ScanPart Parts => ScanPart.Junk;

    protected override void Build(Snapshot s, StackPanel panel)
    {
        if (s.Junk.Count == 0)
        {
            if (s.Errors.Any(e => e.Part == ScanPart.Junk)) return;
            var wait = Ui.Spinner();
            wait.Margin = new Thickness(0, 60, 0, 12);
            panel.Children.Add(wait);
            var t = Ui.Text(L.T("Считаю размер временных файлов…"), 12.5, sub: true);
            t.TextAlignment = TextAlignment.Center;
            panel.Children.Add(t);
            return;
        }
        bool all = JunkCatalog.All.All(c => _chosen.Contains(c.Id));
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var select = Ui.Link(all ? L.T("Снять выбор") : L.T("Выбрать всё"), () =>
        {
            if (all) _chosen.Clear(); else _chosen.UnionWith(JunkCatalog.All.Select(c => c.Id));
            Render();
        });
        DockPanel.SetDock(select, Dock.Right);
        head.Children.Add(select);
        var found = Ui.Section(L.F("Нашлось: {0}", FileOperations.FormatSize(s.Junk.Sum(j => j.Bytes ?? 0))));
        found.VerticalAlignment = VerticalAlignment.Center;
        found.Margin = new Thickness(6, 0, 0, 0);
        head.Children.Add(found);
        panel.Children.Add(head);
        panel.Children.Add(Ui.Card(s.Junk.Select(Row)));

        var history = Engine.Journal.Entries.Where(e => e.Kind == OpKind.Clean).Take(12).ToList();
        if (history.Count == 0) return;
        panel.Children.Add(Ui.Section(L.T("История очистки")));
        panel.Children.Add(Ui.Card(history.Select(e => Ui.Row(null, e.Title, null, new[] { FileOperations.FormatDate(e.Time), e.Error },
            Ui.Text(e.Status == JournalStatus.Failed ? L.T("Ошибка") : FileOperations.FormatSize(e.Freed), 13, sub: true)))));
    }

    private UIElement Row(JunkSize j)
    {
        var c = JunkCatalog.Find(j.Id)!;
        var size = Ui.Text(j.Bytes is { } b ? b > 0 ? FileOperations.FormatSize(b) : L.T("Пусто") : "—", 13, sub: true);
        size.VerticalAlignment = VerticalAlignment.Center;
        var toggle = Ui.Toggle(c.Title, _chosen.Contains(c.Id), on => { if (on) _chosen.Add(c.Id); else _chosen.Remove(c.Id); Render(); });
        toggle.Margin = new Thickness(14, 0, 0, 0);
        string note = c.Admin ? j.Bytes == null ? L.T("Нужны права администратора, без них размер не узнать") : L.T("Нужны права администратора") : "";
        return Ui.Row(Ui.Tile(c.Glyph, c.Color), c.Title, null, new[] { c.Hint, note }, Ui.Horizontal(size, toggle));
    }

    protected override (string, Button[])? Footer()
    {
        if (OptimizerHub.Snap is not { Junk.Count: > 0 } s) return null;
        var chosen = s.Junk.Where(j => _chosen.Contains(j.Id) && j.Bytes != 0).ToList();
        long total = chosen.Sum(j => j.Bytes ?? 0);
        var clean = Ui.Button(total > 0 ? L.F("Очистить {0}", FileOperations.FormatSize(total)) : L.T("Очистить"), () => _ = CleanAsync(chosen), accent: true);
        clean.IsEnabled = chosen.Count > 0;
        return (chosen.Count > 0 ? L.T("Браузеры и программы лучше закрыть: занятые ими файлы останутся") : L.T("Отметьте, что удалить"), new[] { clean });
    }

    private async Task CleanAsync(List<JunkSize> items)
    {
        var cats = items.Select(j => (Size: j.Bytes, Cat: JunkCatalog.Find(j.Id)!)).ToList();
        string text = OptimizerHub.ListText(cats.Select(c => (c.Cat.Title + (c.Size > 0 ? " — " + FileOperations.FormatSize(c.Size.Value) : ""), c.Cat.Hint)))
                      + "\n\n" + L.T("Вернуть удалённое будет нельзя.");
        if (!MacDialog.Confirm(Owner, L.T("Удалить эти файлы?"), text, L.T("Удалить"), true)) return;
        await OptimizerHub.ApplyAsync(Owner, L.T("Очищаю"), cats.Select(c => new OptimizerOp(OpKind.Clean, c.Cat.Id, c.Cat.Title)).ToList());
    }
}
