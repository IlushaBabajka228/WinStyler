using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using WinStyler.Core.Controls;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Core.Theming;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Finder;

/// <summary>
/// Переименование нескольких файлов сразу, как "Переименовать N объектов" в Finder:
/// заменить текст, добавить текст или задать формат "Имя 1, Имя 2…". Результат виден сразу.
/// </summary>
public sealed class BatchRenameWindow : Window
{
    private enum Mode { Replace, Add, Format }

    private readonly List<string> _paths;
    private Mode _mode = Mode.Replace;
    private bool _before;

    private readonly TextBox _find = Field(), _replace = Field(), _add = Field(), _base = Field(), _start = Field();
    private readonly StackPanel _fields = new();
    private readonly StackPanel _preview = new();
    private readonly TextBlock _error = new() { FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly Button _ok;
    private readonly StackPanel _modeBar = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _whereBar = new() { Orientation = Orientation.Horizontal };

    public BatchRenameWindow(List<string> paths)
    {
        _paths = paths.OrderBy(p => Path.GetFileName(p.TrimEnd('\\')), Comparer<string>.Create(FileOperations.CompareNatural)).ToList();
        Title = L.T("Переименовать");
        Width = 500;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = (FontFamily)FindResource("UiFont");
        FontSize = 13;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        SetResourceReference(ForegroundProperty, "Theme.Text");
        SetResourceReference(BackgroundProperty, "Theme.WindowBg");
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 40, GlassFrameThickness = new Thickness(-1), ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0),
        });
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Glass.SetDarkFrame(hwnd, ThemeManager.IsDark);
            Glass.SetRoundCorners(hwnd, true);
        };

        string baseName = Path.GetFileNameWithoutExtension(_paths[0].TrimEnd('\\'));
        _base.Text = baseName;
        _start.Text = "1";

        var root = new StackPanel { Margin = new Thickness(22, 16, 22, 20) };
        root.Children.Add(new TextBlock
        {
            Text = L.F("Переименовать {0}", FileOperations.Plural(_paths.Count, L.T("объект"), L.T("объекта"), L.T("объектов"))),
            FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 14),
        });

        BuildSegments(_modeBar, new[] { L.T("Заменить текст"), L.T("Добавить текст"), L.T("Формат") }, i => { _mode = (Mode)i; BuildFields(); Update(); }, 0);
        root.Children.Add(_modeBar);
        _fields.Margin = new Thickness(0, 14, 0, 0);
        root.Children.Add(_fields);

        root.Children.Add(new TextBlock { Text = L.T("Результат"), FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 6) });
        var previewBox = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 10, 6), MaxHeight = 210,
            Child = new ScrollViewer { Content = _preview, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false },
        };
        previewBox.SetResourceReference(Border.BackgroundProperty, "Theme.ContentBg");
        root.Children.Add(previewBox);
        _error.Foreground = TagStore.Brush(TagColor.Red);
        root.Children.Add(_error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var cancel = new Button { Content = L.T("Отмена"), Style = (Style)FindResource("MacButton"), MinWidth = 90, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        _ok = new Button { Content = L.T("Переименовать"), Style = (Style)FindResource("AccentButton"), MinWidth = 120, IsDefault = true };
        cancel.Click += (_, _) => DialogResult = false;
        _ok.Click += (_, _) => Apply();
        buttons.Children.Add(cancel);
        buttons.Children.Add(_ok);
        root.Children.Add(buttons);

        Content = root;
        foreach (var tb in new[] { _find, _replace, _add, _base, _start }) tb.TextChanged += (_, _) => Update();
        BuildFields();
        Update();
        Loaded += (_, _) => _find.Focus();
    }

    private static TextBox Field()
    {
        var tb = new TextBox { Padding = new Thickness(7, 5, 7, 5), BorderThickness = new Thickness(1) };
        tb.SetResourceReference(BackgroundProperty, "Theme.Field");
        tb.SetResourceReference(ForegroundProperty, "Theme.Text");
        tb.SetResourceReference(BorderBrushProperty, "Theme.Separator");
        tb.SetResourceReference(TextBoxBase.CaretBrushProperty, "Theme.Text");
        tb.SetResourceReference(TextBoxBase.SelectionBrushProperty, "Theme.Accent");
        return tb;
    }

    /// <summary>Сегментированный переключатель, как в macOS.</summary>
    private void BuildSegments(StackPanel bar, string[] titles, Action<int> onPick, int selected)
    {
        bar.Children.Clear();
        var host = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(2) };
        host.SetResourceReference(Border.BackgroundProperty, "Theme.Field");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        host.Child = row;
        for (int i = 0; i < titles.Length; i++)
        {
            int index = i;
            var seg = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(12, 4, 12, 5), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            seg.Child = new TextBlock { Text = titles[i], FontSize = 12.5 };
            if (i == selected) seg.SetResourceReference(Border.BackgroundProperty, "Theme.SidebarSelected");
            seg.MouseLeftButtonUp += (_, _) =>
            {
                foreach (Border s in row.Children) s.Background = Brushes.Transparent;
                seg.SetResourceReference(Border.BackgroundProperty, "Theme.SidebarSelected");
                onPick(index);
            };
            row.Children.Add(seg);
        }
        bar.Children.Add(host);
    }

    private void BuildFields()
    {
        _fields.Children.Clear();
        void Labeled(string label, Control field)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText"));
            Grid.SetColumn(field, 1);
            if (field.Parent is Panel old) old.Children.Remove(field);
            g.Children.Add(field);
            _fields.Children.Add(g);
        }
        void Where()
        {
            BuildSegments(_whereBar, new[] { L.T("После имени"), L.T("Перед именем") }, i => { _before = i == 1; Update(); }, _before ? 1 : 0);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(new TextBlock { Text = L.T("Куда"), VerticalAlignment = VerticalAlignment.Center }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText"));
            if (_whereBar.Parent is Panel old) old.Children.Remove(_whereBar);
            Grid.SetColumn(_whereBar, 1);
            g.Children.Add(_whereBar);
            _fields.Children.Add(g);
        }

        switch (_mode)
        {
            case Mode.Replace:
                Labeled(L.T("Найти"), _find);
                Labeled(L.T("Заменить на"), _replace);
                Dispatcher.BeginInvoke(() => _find.Focus());
                break;
            case Mode.Add:
                Labeled(L.T("Текст"), _add);
                Where();
                Dispatcher.BeginInvoke(() => _add.Focus());
                break;
            default:
                Labeled(L.T("Имя"), _base);
                Labeled(L.T("Начать с номера"), _start);
                Where();
                Dispatcher.BeginInvoke(() => { _base.Focus(); _base.SelectAll(); });
                break;
        }
    }

    /// <summary>Новые имена для всех файлов (расширения не трогаем).</summary>
    private List<string> NewNames()
    {
        int.TryParse(_start.Text.Trim(), out int n);
        int digits = Math.Max(1, (n + _paths.Count - 1).ToString().Length);
        var result = new List<string>();
        for (int i = 0; i < _paths.Count; i++)
        {
            string p = _paths[i].TrimEnd('\\');
            bool dir = Directory.Exists(p);
            string name = Path.GetFileName(p);
            string stem = dir ? name : Path.GetFileNameWithoutExtension(name);
            string ext = dir ? "" : Path.GetExtension(name);
            stem = _mode switch
            {
                Mode.Replace => _find.Text.Length > 0 ? stem.Replace(_find.Text, _replace.Text, StringComparison.CurrentCultureIgnoreCase) : stem,
                Mode.Add => _before ? _add.Text + stem : stem + _add.Text,
                _ => _before
                    ? (n + i).ToString().PadLeft(digits, '0') + " " + _base.Text.Trim()
                    : _base.Text.Trim() + " " + (n + i).ToString().PadLeft(digits, '0'),
            };
            result.Add(stem + ext);
        }
        return result;
    }

    private string? Problem(List<string> names)
    {
        var bad = Path.GetInvalidFileNameChars();
        if (names.Any(n => n.Trim().Length == 0 || n.StartsWith('.') && n.Length == 1)) return L.T("Имя не может быть пустым.");
        if (names.Any(n => n.IndexOfAny(bad) >= 0)) return L.T("Имя не может содержать символы  \\ / : * ? \" < > |");
        if (names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1)) return L.T("Получаются одинаковые имена.");
        var own = _paths.Select(p => p.TrimEnd('\\')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < names.Count; i++)
        {
            string target = Path.Combine(Path.GetDirectoryName(_paths[i].TrimEnd('\\'))!, names[i]);
            if (!own.Contains(target) && (File.Exists(target) || Directory.Exists(target)))
                return L.F("«{0}» уже существует.", names[i]);
        }
        return null;
    }

    private void Update()
    {
        var names = NewNames();
        _preview.Children.Clear();
        for (int i = 0; i < Math.Min(names.Count, 60); i++)
        {
            string old = Path.GetFileName(_paths[i].TrimEnd('\\'));
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock { Text = old, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText"));
            var arrow = new TextBlock { Text = "→", HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText");
            Grid.SetColumn(arrow, 1);
            row.Children.Add(arrow);
            var now = new TextBlock { Text = names[i], TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, FontWeight = names[i] != old ? FontWeights.SemiBold : FontWeights.Normal };
            Grid.SetColumn(now, 2);
            row.Children.Add(now);
            _preview.Children.Add(row);
        }
        if (names.Count > 60)
            _preview.Children.Add(new TextBlock { Text = L.F("…и ещё {0}", names.Count - 60), FontSize = 12, Margin = new Thickness(0, 4, 0, 0) }.WithResource(TextBlock.ForegroundProperty, "Theme.SubText"));

        string? problem = Problem(names);
        _error.Text = problem ?? "";
        _error.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
        _ok.IsEnabled = problem == null && names.Where((n, i) => n != Path.GetFileName(_paths[i].TrimEnd('\\'))).Any();
    }

    private void Apply()
    {
        var names = NewNames();
        if (Problem(names) != null) return;
        // В два шага (через временные имена), чтобы "файл 2 → файл 1" не упёрлось в ещё не переименованный "файл 1".
        var temp = new List<(string TempPath, string Original, string Final)>();
        try
        {
            for (int i = 0; i < _paths.Count; i++)
            {
                string from = _paths[i].TrimEnd('\\');
                if (Path.GetFileName(from) == names[i]) continue;
                string tmpName = $".wsrename-{Guid.NewGuid():N}";
                string tmpPath = FileOperations.Rename(from, tmpName);
                temp.Add((tmpPath, from, names[i]));
            }
            foreach (var (tmpPath, original, final) in temp)
            {
                string done = FileOperations.Rename(tmpPath, final);
                TagStore.Move(original, done);
            }
            DialogResult = true;
        }
        catch (Exception ex)
        {
            // Возвращаем на место то, что успело уйти во временные имена.
            foreach (var (tmpPath, original, _) in temp)
            {
                try
                {
                    if (File.Exists(tmpPath) || Directory.Exists(tmpPath)) FileOperations.Rename(tmpPath, Path.GetFileName(original));
                }
                catch { /* ignore */ }
            }
            MessageBox.Show(this, L.F("Не удалось переименовать:\n{0}", ex.Message), L.T("Переименовать"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
