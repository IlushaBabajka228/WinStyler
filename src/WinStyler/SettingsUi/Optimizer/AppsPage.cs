using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WinStyler.Core.Controls;
using WinStyler.Core.Localization;
using WinStyler.Core.Optimizer;
using WinStyler.Core.Platform;
using WinStyler.Core.Theming;

namespace WinStyler.SettingsUi.Optimizer;

/// <summary>Удаление приложений: поиск, группы, сортировка, выбор нескольких. Удалённые здесь же показаны отдельно — их можно вернуть.</summary>
internal sealed class AppsPage : OptimizerPage
{
    private enum Filter { All, Optional, Microsoft, Games, Vendor, Other, Removed }
    private enum Sort { Status, Name, Size }

    /// <summary>Строка списка: установленное приложение или удалённое раньше (запись истории).</summary>
    internal sealed record Item(AppsPage Page, AppItem? App, JournalEntry? Removed)
    {
        public string Id => App?.Id ?? Removed!.Target;
        public string Name => App?.Name ?? Removed!.Title;
    }

    private readonly HashSet<string> _chosen = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _open = new(StringComparer.OrdinalIgnoreCase);
    private List<Item> _items = new();
    private Filter _filter = Filter.All;
    private Sort _sort = Sort.Status;
    private Grid? _view;
    private readonly TextBox _search = new();
    private readonly WrapPanel _filters = new();
    private readonly ListBox _list;
    private readonly TextBlock _empty = Ui.Text(L.T("Ничего не нашлось"), sub: true);

    public AppsPage() : base(L.T("Приложения"), L.T("Системных частей Windows, Edge, WebView2 и драйверов в списке нет: без них ломаются другие программы"))
    {
        _list = new ListBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0), Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        // Строки создаются только видимые: список на сотни программ открывается мгновенно.
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Pixel);
        var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(FocusableProperty, false));
        _list.ItemContainerStyle = style;
        _list.ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(AppRow)) };
        _search.TextChanged += (_, _) => Fill();
    }

    protected override ScanPart Parts => ScanPart.Apps;
    protected override void Build(Snapshot s, StackPanel panel) { }

    protected override void OnSnapshot(Snapshot s)
    {
        _items = s.Apps.Select(a => new Item(this, a, null)).ToList();
        // Что удалили здесь и можно вернуть. Одно приложение могли удалять не раз — CanUndo оставит последнюю запись.
        var installed = s.Apps.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _items.AddRange(Engine.Journal.Entries.Where(e => e.Kind == OpKind.RemoveApp && !installed.Contains(e.Target) && Engine.Journal.CanUndo(e)).Select(e => new Item(this, null, e)));
        _chosen.IntersectWith(installed);
    }

    protected override FrameworkElement Fill(Snapshot s)
    {
        _view ??= MakeView();
        if (_view.Children.Count > 3) _view.Children.RemoveAt(3);
        if (s.Errors.FirstOrDefault(e => e.Part == ScanPart.Apps) is { } error)
        {
            var warn = Ui.Text(error.Text, 12.5, sub: true);
            Grid.SetRow(warn, 3);
            _view.Children.Add(warn);
        }
        Fill();
        return _view;
    }

    private Grid MakeView()
    {
        var g = new Grid { Margin = new Thickness(30, 0, 30, 14), MaxWidth = 760 };
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) g.RowDefinitions.Add(new RowDefinition { Height = h });

        // Поиск и сортировка
        _search.BorderThickness = new Thickness(0);
        _search.Background = Brushes.Transparent;
        _search.VerticalContentAlignment = VerticalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetName(_search, L.T("Поиск по названию"));
        _search.SetResourceReference(Control.ForegroundProperty, "Theme.Text");
        _search.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Theme.Text");
        var placeholder = Ui.Text(L.T("Поиск по названию"), 13, sub: true);
        placeholder.IsHitTestVisible = false;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.Margin = new Thickness(3, 0, 0, 0);
        _search.TextChanged += (_, _) => placeholder.Visibility = _search.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        var field = new Grid();
        field.Children.Add(placeholder);
        field.Children.Add(_search);
        var box = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 5, 8, 5), Child = field, Margin = new Thickness(0, 0, 10, 0) }.WithResource(Border.BackgroundProperty, "Theme.Field");
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        _sortHost.Content = SortPicker();
        DockPanel.SetDock(_sortHost, Dock.Right);
        top.Children.Add(_sortHost);
        top.Children.Add(box);
        g.Children.Add(top);

        _filters.Margin = new Thickness(0, 0, 0, 10);
        Grid.SetRow(_filters, 1);
        g.Children.Add(_filters);

        var inside = new Grid();
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        inside.Children.Add(_list);
        inside.Children.Add(_empty);
        var card = new Border { Style = SettingsPage.Res<Style>("Card"), Padding = new Thickness(0, 4, 0, 4), Margin = new Thickness(0), Child = inside };
        Grid.SetRow(card, 2);
        g.Children.Add(card);
        return g;
    }

    private readonly ContentControl _sortHost = new() { Focusable = false };

    private Button SortPicker() => Ui.Picker(L.T("Сортировка"), new[] { (L.T("Сначала необязательные"), Sort.Status), (L.T("По названию"), Sort.Name), (L.T("По размеру"), Sort.Size) }, _sort, v =>
    {
        _sort = v;
        _sortHost.Content = SortPicker();
        Fill();
    });

    private bool Fits(Item i, Filter f) => f switch
    {
        Filter.All => i.App != null,
        Filter.Optional => i.App is { Optional: true },
        Filter.Microsoft => i.App is { Group: AppGroup.Microsoft },
        Filter.Games => i.App is { Group: AppGroup.Games },
        Filter.Vendor => i.App is { Group: AppGroup.Vendor },
        Filter.Other => i.App is { Group: AppGroup.Other },
        _ => i.Removed != null,
    };

    private void Fill()
    {
        if (_view == null) return;
        _filters.Children.Clear();
        foreach (var (f, name) in new[]
                 {
                     (Filter.All, L.T("Все")), (Filter.Optional, L.T("Необязательные")), (Filter.Microsoft, "Microsoft"), (Filter.Games, L.T("Игры и Xbox")),
                     (Filter.Vendor, L.T("Производитель")), (Filter.Other, L.T("Остальные")), (Filter.Removed, L.T("Удалённые")),
                 })
        {
            int n = _items.Count(i => Fits(i, f));
            if (n == 0 && f != Filter.All && f != _filter) continue;
            var b = Ui.Button($"{name}  {n}", () => { _filter = f; Fill(); }, accent: f == _filter);
            b.Padding = new Thickness(11, 4, 11, 4);
            b.Margin = new Thickness(0, 0, 6, 6);
            _filters.Children.Add(b);
        }

        string q = _search.Text.Trim();
        var found = _items.Where(i => Fits(i, _filter) && (q.Length == 0 || i.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || i.App?.Publisher.Contains(q, StringComparison.CurrentCultureIgnoreCase) == true));
        found = _sort switch
        {
            Sort.Name => found.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase),
            Sort.Size => found.OrderByDescending(i => i.App?.Size ?? 0).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => found.OrderByDescending(i => i.App?.Optional == true).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase),
        };
        var rows = found.ToList();
        _list.ItemsSource = rows;
        _empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- Действия ----------

    private IEnumerable<AppItem> Chosen => _items.Where(i => i.App != null && _chosen.Contains(i.Id)).Select(i => i.App!);

    protected override (string, Button[])? Footer()
    {
        var chosen = Chosen.ToList();
        if (chosen.Count == 0) return null;
        long size = chosen.Sum(a => a.Size);
        return (L.F("Выбрано: {0}", Advisor.CountApps(chosen.Count)) + (size > 0 ? " · " + FileOperations.FormatSize(size) : ""), new[]
        {
            Ui.Button(L.T("Снять выбор"), () => { _chosen.Clear(); _list.Items.Refresh(); UpdateFooter(); }),
            Ui.Button(L.T("Удалить выбранные…"), () => _ = RemoveAsync(chosen), accent: true),
        });
    }

    private void Choose(string id, bool on)
    {
        if (on) _chosen.Add(id); else _chosen.Remove(id);
        UpdateFooter();
    }

    private async Task RemoveAsync(List<AppItem> apps)
    {
        bool store = apps.Any(a => a.IsStore), programs = apps.Any(a => !a.IsStore), provisioned = apps.Any(a => a.Provisioned);
        string text = OptimizerHub.ListText(apps.Select(a => (a.Name, a.Caution)));
        if (store) text += "\n\n" + L.T("Приложения из Microsoft Store удалятся только у вас; у других пользователей этого компьютера останутся. Их настройки и данные пропадут, само приложение можно вернуть.");
        if (programs) text += "\n\n" + L.T("У обычных программ откроется их собственная программа удаления. Вернуть их можно, только установив заново.");

        var checks = new List<(string, bool)> { (OptimizerHub.RestorePointLabel, false) };
        if (provisioned) checks.Add((L.T("Не ставить и новым пользователям Windows (нужны права администратора)"), false));
        var answer = MacDialog.Confirm(Owner, apps.Count == 1 ? L.F("Удалить «{0}»?", apps[0].Name) : L.F("Удалить {0}?", Advisor.CountApps(apps.Count)), text, L.T("Удалить"), true, checks);
        if (answer == null) return;

        var ops = apps.Select(a => a.RemoveOp).ToList();
        if (provisioned && answer[1]) ops.AddRange(apps.Where(a => a.Provisioned).Select(a => new OptimizerOp(OpKind.Deprovision, a.Id, a.Name)));
        await OptimizerHub.ApplyAsync(Owner, L.T("Удаляю приложения"), ops, answer[0]);
    }

    // ---------- Строка ----------

    /// <summary>Строка списка; список использует её повторно, поэтому она пересобирается при смене данных.</summary>
    internal sealed class AppRow : Border
    {
        public AppRow()
        {
            Padding = new Thickness(16, 9, 16, 9);
            BorderThickness = new Thickness(0, 0, 0, 1);
            SetResourceReference(BorderBrushProperty, "Theme.Separator");
            DataContextChanged += (_, _) => Build();
        }

        private void Build()
        {
            if (DataContext is not Item item) { Child = null; return; }
            var page = item.Page;
            if (item.App is not { } a)
            {
                var back = Ui.Button(L.T("Вернуть"), () => _ = OptimizerHub.UndoAsync(page.Owner, item.Removed!), name: L.F("Вернуть {0}", item.Name));
                Child = Ui.Row(OptimizerIcons.Make("", item.Name), item.Name, new[] { Ui.Badge(L.T("Удалено"), Ui.Gray) }, new[] { FileOperations.FormatDate(item.Removed!.Time) }, back);
                return;
            }

            bool open = page._open.Contains(a.Id);
            var badges = new List<UIElement>();
            if (a.Optional) badges.Add(Ui.Badge(L.T("Необязательное"), Ui.Blue));
            var facts = new[] { a.Publisher, a.Size > 0 ? FileOperations.FormatSize(a.Size) : "", a.LastUsed is { } d ? L.F("запускали {0}", d.ToString("d", System.Globalization.CultureInfo.CurrentCulture)) : "" };
            var more = Ui.Link(open ? L.T("Скрыть") : L.T("Подробнее"), () => { if (!page._open.Remove(a.Id)) page._open.Add(a.Id); Build(); });
            System.Windows.Automation.AutomationProperties.SetName(more, L.F("Подробнее: {0}", a.Name));
            var right = Ui.Horizontal(more, Ui.Button(L.T("Удалить…"), () => _ = page.RemoveAsync(new List<AppItem> { a }), name: L.F("Удалить {0}", a.Name)));
            var row = Ui.Row(OptimizerIcons.Make(a.IconPath, a.Name), a.Name, badges, new[] { a.Description, string.Join(" · ", facts.Where(f => f.Length > 0)) }, right,
                Ui.Check(L.F("Выбрать {0}", a.Name), page._chosen.Contains(a.Id), on => page.Choose(a.Id, on)));
            if (!open) { Child = row; return; }

            var sp = new StackPanel();
            sp.Children.Add(row);
            var info = new Grid { Margin = new Thickness(78, 8, 0, 2) };
            info.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            info.ColumnDefinitions.Add(new ColumnDefinition());
            void Add(string name, string value)
            {
                if (value.Length == 0) return;
                int r = info.RowDefinitions.Count;
                info.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var n = Ui.Text(name, 12, sub: true);
                var v = Ui.Text(value, 12);
                n.Margin = v.Margin = new Thickness(0, 1, 8, 2);
                Grid.SetRow(n, r); Grid.SetRow(v, r); Grid.SetColumn(v, 1);
                info.Children.Add(n); info.Children.Add(v);
            }
            Add(L.T("Категория"), a.Group switch { AppGroup.Microsoft => "Microsoft", AppGroup.Games => L.T("Игры и Xbox"), AppGroup.Vendor => L.T("Производитель"), _ => L.T("Остальные") });
            Add(L.T("Состояние"), L.T("Установлено") + (a.Provisioned ? ", " + L.T("ставится и новым пользователям Windows") : ""));
            Add(L.T("Версия"), a.Version);
            Add(L.T("Установлено"), a.Installed is { } when ? when.ToString("d", System.Globalization.CultureInfo.CurrentCulture) : "");
            Add(L.T("Папка"), a.Location);
            Add(L.T("После удаления"), a.Caution);
            Add(L.T("Можно вернуть"), a.IsStore ? L.T("Да: с этого компьютера или из Microsoft Store") : L.T("Только установить заново"));
            sp.Children.Add(info);
            Child = sp;
        }
    }
}
