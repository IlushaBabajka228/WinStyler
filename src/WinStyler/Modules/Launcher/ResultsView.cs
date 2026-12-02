using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WinStyler.Core.Controls;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Launcher;

/// <summary>
/// Поле поиска + список результатов, общие для Spotlight и «Пуска».
/// Мгновенные результаты (программы, настройки) появляются сразу, файлы из индекса — чуть позже.
/// </summary>
public sealed class SearchSession
{
    private readonly ResultsView _view;
    private CancellationTokenSource? _cts;
    private string _query = "";

    public SearchSession(ResultsView view) => _view = view;

    public string Query => _query;

    public void Update(string text)
    {
        _query = text;
        _cts?.Cancel();
        if (text.Trim().Length == 0)
        {
            _view.Show(Array.Empty<SearchResult>(), null);
            return;
        }
        var quick = SearchEngine.Quick(text);
        _view.Show(SearchEngine.Arrange(quick, out var top), top);

        var cts = _cts = new CancellationTokenSource();
        var dispatcher = _view.Dispatcher;
        Task.Run(async () =>
        {
            await Task.Delay(140, cts.Token);
            var files = await StaTask(() => SearchEngine.Files(text, cts.Token));
            if (files.Count == 0 || cts.IsCancellationRequested) return;
            await dispatcher.InvokeAsync(() =>
            {
                if (cts.IsCancellationRequested) return;
                var all = SearchEngine.Arrange(quick.Concat(files), out var t);
                _view.Show(all, t, keepSelection: true);
            });
        }, cts.Token).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    /// <summary>ADO и индекс Windows — COM, им нужен STA-поток.</summary>
    private static Task<T> StaTask<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>();
        var t = new Thread(() =>
        {
            try { tcs.SetResult(f()); }
            catch (Exception ex) { tcs.SetException(ex); }
        }) { IsBackground = true, Name = "SearchFiles" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return tcs.Task;
    }

    public void Cancel() => _cts?.Cancel();
}

public sealed class ResultsView : Border
{
    private readonly StackPanel _panel = new();
    private readonly ScrollViewer _scroll;
    private readonly List<(SearchResult Result, Border Row)> _rows = new();
    private int _selected = -1;
    private bool _moved;

    /// <summary>Пользователь выбрал результат: (результат, показать в папке).</summary>
    public event Action<SearchResult, bool>? Chosen;

    public double MaxListHeight { get => _scroll.MaxHeight; set => _scroll.MaxHeight = value; }

    public ResultsView()
    {
        _scroll = new ScrollViewer
        {
            Content = _panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(8, 6, 8, 8),
            Focusable = false,
        };
        Child = _scroll;
    }

    public bool HasResults => _rows.Count > 0;

    public SearchResult? Selected => _selected >= 0 && _selected < _rows.Count ? _rows[_selected].Result : null;

    public void Show(IReadOnlyList<SearchResult> results, SearchResult? top, bool keepSelection = false)
    {
        // Выделение сохраняем, только если его двигали стрелками; иначе — снова на лучшее совпадение.
        var previous = keepSelection && _moved ? Selected : null;
        if (!keepSelection) _moved = false;
        _panel.Children.Clear();
        _rows.Clear();
        _selected = -1;

        ResultKind? group = null;
        bool first = true;
        foreach (var r in results)
        {
            if (first && r == top)
            {
                _panel.Children.Add(Header(L.T("Лучшее совпадение"), true));
                Add(r, big: true);
                first = false;
                continue;
            }
            first = false;
            if (group != r.Kind)
            {
                group = r.Kind;
                _panel.Children.Add(Header(SearchEngine.GroupName(r.Kind), _panel.Children.Count == 0));
            }
            Add(r, big: false);
        }

        int index = previous != null ? _rows.FindIndex(x => x.Result.Title == previous.Title && x.Result.Kind == previous.Kind) : -1;
        Select(index >= 0 ? index : 0);
        if (previous == null) _scroll.ScrollToTop();
    }

    private static TextBlock Header(string text, bool first)
    {
        var t = Ui.Text(text, 11.5, FontWeights.SemiBold, "Glass.SubText");
        t.Margin = new Thickness(10, first ? 4 : 10, 0, 4);
        return t;
    }

    private void Add(SearchResult r, bool big)
    {
        double icon = big ? 40 : 28;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var img = Ui.IconFor(r, icon);
        img.Margin = new Thickness(0, 0, 12, 0);
        img.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(img);

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = Ui.Text(r.Title, big ? 16 : 14, big ? FontWeights.SemiBold : FontWeights.Normal);
        texts.Children.Add(title);
        if (r.Subtitle.Length > 0)
        {
            var sub = Ui.Text(r.Subtitle, 11.5, null, "Glass.SubText");
            sub.TextTrimming = TextTrimming.CharacterEllipsis;
            texts.Children.Add(sub);
        }
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        var hint = Ui.Text(r.Kind == ResultKind.Calc ? L.T("↵ Копировать") : L.T("↵ Открыть"), 11.5, null, "Glass.SubText");
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.Margin = new Thickness(12, 0, 4, 0);
        hint.Visibility = Visibility.Hidden;
        Grid.SetColumn(hint, 2);
        grid.Children.Add(hint);

        var row = Ui.HoverBox(grid, new Thickness(10, big ? 8 : 5, 10, big ? 8 : 5));
        int index = _rows.Count;
        row.MouseLeftButtonUp += (_, e) =>
        {
            Select(index);
            Chosen?.Invoke(r, false);
            e.Handled = true;
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            Select(index);
            ContextMenuFor(r, row);
            e.Handled = true;
        };
        _rows.Add((r, row));
        _panel.Children.Add(row);
    }

    private void ContextMenuFor(SearchResult r, FrameworkElement anchor)
    {
        var m = new MacMenu();
        m.Item(r.Kind == ResultKind.Calc ? L.T("Скопировать") : L.T("Открыть"), () => Chosen?.Invoke(r, false));
        if (r.OpenAdmin != null) m.Item(L.T("Запустить от имени администратора"), () => Chosen?.Invoke(AsAdmin(r), false));
        if (r.App != null)
        {
            m.Separator();
            bool pinned = Launcher.IsPinned(r.App);
            m.Item(pinned ? L.T("Открепить от «Пуска»") : L.T("Закрепить в «Пуске»"), () => Launcher.Pin(r.App, !pinned));
            var app = r.App;
            m.Item(L.T("Добавить в группу…"), () => Dispatcher.BeginInvoke(() => StartMenuWindow.GroupPicker(anchor, app)));
            if (Launcher.CanAddToDock(r.App)) m.Item(L.T("Добавить в Dock"), () => Launcher.AddToDock(r.App));
        }
        if (r.RevealPath != null) m.Item(L.T("Показать в папке"), () => Chosen?.Invoke(r, true));
        if (r.CopyText != null && r.Kind != ResultKind.Calc) m.Item(r.Kind is ResultKind.File or ResultKind.Folder ? L.T("Скопировать путь") : L.T("Скопировать ссылку"), () => Clipboard.SetText(r.CopyText));
        m.ShowAtCursor(anchor);
    }

    private void Select(int index)
    {
        if (_selected >= 0 && _selected < _rows.Count) Paint(_rows[_selected].Row, false);
        _selected = _rows.Count == 0 ? -1 : Math.Clamp(index, 0, _rows.Count - 1);
        if (_selected >= 0)
        {
            var row = _rows[_selected].Row;
            Paint(row, true);
            row.BringIntoView();
        }
    }

    private static void Paint(Border row, bool selected)
    {
        row.Tag = selected ? "selected" : null;
        if (selected) row.SetResourceReference(BackgroundProperty, "Theme.Accent");
        else row.Background = Brushes.Transparent;
        foreach (var t in Texts(row))
        {
            if (selected) t.Foreground = Brushes.White;
            else t.SetResourceReference(TextBlock.ForegroundProperty, t.FontSize >= 14 ? "Glass.Text" : "Glass.SubText");
        }
        if (row.Child is Grid g && g.Children.Count > 2) g.Children[2].Visibility = selected ? Visibility.Visible : Visibility.Hidden;
    }

    private static IEnumerable<TextBlock> Texts(Border row)
    {
        if (row.Child is not Grid g) yield break;
        foreach (var c in g.Children)
        {
            if (c is StackPanel sp) foreach (var t in sp.Children.OfType<TextBlock>()) yield return t;
            else if (c is TextBlock tb && tb.FontFamily.Source != "Segoe Fluent Icons") yield return tb;
        }
    }

    private static SearchResult AsAdmin(SearchResult r) => new() { Title = r.Title, Kind = ResultKind.Command, Open = r.OpenAdmin! };

    /// <summary>Клавиши навигации из поля поиска. true — обработано.</summary>
    public bool HandleKey(KeyEventArgs e)
    {
        if (_rows.Count == 0) return false;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Down: _moved = true; Select(_selected + 1); return true;
            case Key.Up: _moved = true; Select(_selected - 1); return true;
            case Key.PageDown: _moved = true; Select(_selected + 6); return true;
            case Key.PageUp: _moved = true; Select(_selected - 6); return true;
            case Key.Enter when Selected is { OpenAdmin: not null } a && ctrl && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift):
                Chosen?.Invoke(AsAdmin(a), false);
                return true;
            case Key.Enter when Selected is { } r:
                if (ctrl && r.RevealPath == null) return true;
                Chosen?.Invoke(r, ctrl);
                return true;
            case Key.C when ctrl && Selected is { CopyText: { } text }:
                Clipboard.SetText(text);
                return true;
        }
        return false;
    }
}
