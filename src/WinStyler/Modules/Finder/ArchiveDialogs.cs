using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;
using WinStyler.Core.Archives;
using WinStyler.Core.Controls;
using WinStyler.Core.Localization;
using WinStyler.Core.Platform;
using WinStyler.Core.Theming;

namespace WinStyler.Modules.Finder;

/// <summary>Общий вид окон для архивов — такой же, как у «Переименовать несколько».</summary>
internal abstract class ArchiveDialog : Window
{
    private const double LabelWidth = 120;
    protected readonly StackPanel Body = new() { Margin = new Thickness(22, 16, 22, 20) };

    protected ArchiveDialog(Window owner, string title)
    {
        Title = title;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        if (owner.IsVisible)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Dress(this);
        Body.Children.Add(new TextBlock
        {
            Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 14), TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Content = Body;
    }

    /// <summary>Окно без системного заголовка, в цветах темы.</summary>
    internal static void Dress(Window w)
    {
        w.ResizeMode = ResizeMode.NoResize;
        w.ShowInTaskbar = false;
        w.FontFamily = (FontFamily)w.FindResource("UiFont");
        w.FontSize = 13;
        TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
        w.SetResourceReference(ForegroundProperty, "Theme.Text");
        w.SetResourceReference(BackgroundProperty, "Theme.WindowBg");
        WindowChrome.SetWindowChrome(w, new WindowChrome
        {
            CaptionHeight = 40, GlassFrameThickness = new Thickness(-1), ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0),
        });
        w.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            Glass.SetDarkFrame(hwnd, ThemeManager.IsDark);
            Glass.SetRoundCorners(hwnd, true);
        };
    }

    protected static TextBox Field(string text)
    {
        var tb = new TextBox { Text = text, Padding = new Thickness(7, 5, 7, 5), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
        tb.SetResourceReference(BackgroundProperty, "Theme.Field");
        tb.SetResourceReference(ForegroundProperty, "Theme.Text");
        tb.SetResourceReference(BorderBrushProperty, "Theme.Separator");
        tb.SetResourceReference(TextBoxBase.CaretBrushProperty, "Theme.Text");
        tb.SetResourceReference(TextBoxBase.SelectionBrushProperty, "Theme.Accent");
        return tb;
    }

    protected void Row(string label, FrameworkElement value)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock { Text = label, VerticalAlignment = value is TextBlock ? VerticalAlignment.Top : VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 10, 0) }
            .WithResource(TextBlock.ForegroundProperty, "Theme.SubText"));
        Grid.SetColumn(value, 1);
        g.Children.Add(value);
        Body.Children.Add(g);
    }

    protected void Row(string label, string value) => Row(label, new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap });

    /// <summary>Поле с папкой и кнопкой «Выбрать…».</summary>
    protected TextBox FolderRow(string label, string folder)
    {
        var box = Field(folder);
        var browse = new Button { Content = L.T("Выбрать…"), Style = (Style)FindResource("MacButton"), Margin = new Thickness(8, 0, 0, 0) };
        browse.Click += (_, _) =>
        {
            var dlg = new OpenFolderDialog { Title = label };
            // Папки может ещё не быть («распаковать в новую») — открываем ближайшую существующую.
            for (string? d = box.Text.Trim(); !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
                if (Directory.Exists(d)) { dlg.InitialDirectory = d; break; }
            if (dlg.ShowDialog(this) == true) box.Text = dlg.FolderName;
        };
        var row = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(box);
        Row(label, row);
        // У длинного пути важен конец — сама папка, а не «C:\Users\…».
        box.Loaded += (_, _) => box.ScrollToHorizontalOffset(double.MaxValue);
        box.TextChanged += (_, _) => { if (!box.IsKeyboardFocused) Dispatcher.BeginInvoke(() => box.ScrollToHorizontalOffset(double.MaxValue), System.Windows.Threading.DispatcherPriority.Loaded); };
        return box;
    }

    /// <summary>Переключатель с подписью слева.</summary>
    protected CheckBox ToggleRow(string label, bool on)
    {
        var toggle = new CheckBox { Style = (Style)FindResource("MacToggle"), IsChecked = on };
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(toggle, Dock.Right);
        row.Children.Add(toggle);
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
        text.MouseLeftButtonUp += (_, _) => toggle.IsChecked = toggle.IsChecked != true;
        row.Children.Add(text);
        Body.Children.Add(row);
        return toggle;
    }

    protected Button Buttons(string ok, Action apply, string? cancel = null, Button? extra = null)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        if (extra != null) buttons.Children.Add(extra);
        if (cancel != null)
            buttons.Children.Add(new Button { Content = cancel, Style = (Style)FindResource("MacButton"), MinWidth = 90, Margin = new Thickness(0, 0, 8, 0), IsCancel = true });
        var main = new Button { Content = ok, Style = (Style)FindResource("AccentButton"), MinWidth = 110, IsDefault = true, IsCancel = cancel == null };
        main.Click += (_, _) => apply();
        buttons.Children.Add(main);
        Body.Children.Add(buttons);
        return main;
    }

    /// <summary>Полный путь к папке или null (с сообщением), если введено не то.</summary>
    protected string? CheckFolder(string text)
    {
        text = Environment.ExpandEnvironmentVariables(text.Trim().Trim('"'));
        if (!Path.IsPathFullyQualified(text) || text.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || ArchivePath.IsInArchive(text))
        {
            MacDialog.Alert(this, L.T("Укажите папку на диске"), L.T("Например: C:\\Users\\Имя\\Documents"));
            return null;
        }
        return Path.GetFullPath(text);
    }

    protected static string Counts(int files, int folders)
    {
        string text = FileOperations.Plural(files, L.T("файл"), L.T("файла"), L.T("файлов"));
        return folders == 0 ? text : text + ", " + FileOperations.Plural(folders, L.T("папка"), L.T("папки"), L.T("папок"));
    }

    protected static string Ratio(long size, long packed) =>
        size <= 0 ? "—" : packed >= size ? L.T("не сжат") : L.F("{0:0} % (экономия {1})", packed * 100.0 / size, FileOperations.FormatSize(size - packed));
}

/// <summary>«Распаковать…»: куда, сколько файлов и сколько места займёт.</summary>
internal sealed class ExtractDialog : ArchiveDialog
{
    public string Destination { get; private set; } = "";
    public bool OpenAfter { get; private set; }

    public ExtractDialog(Window owner, ArchiveIndex index, IReadOnlyCollection<ArchiveNode> nodes, string name, string destination)
        : base(owner, L.F("Распаковать «{0}»", name))
    {
        var box = FolderRow(L.T("Куда"), destination);
        int folders = nodes.Sum(n => n.SelfAndDescendants().Count(x => x.IsFolder));
        Row(L.T("Содержимое"), Counts(nodes.Sum(n => n.FileCount), folders));
        Row(L.T("Займёт места"), FileOperations.FormatSize(nodes.Aggregate(0L, (sum, n) => ArchiveIndex.Sum(sum, n.Size))));
        if (index.UnsafeCount > 0) Row(L.T("Внимание"), L.F("Объекты с опасными путями будут пропущены: {0}", index.UnsafeCount));
        var open = ToggleRow(L.T("Показать папку после распаковки"), true);
        Buttons(L.T("Распаковать"), () =>
        {
            if (CheckFolder(box.Text) is not { } dir) return;
            Destination = dir;
            OpenAfter = open.IsChecked == true;
            DialogResult = true;
        }, L.T("Отмена"));
    }
}

/// <summary>«Создать архив…»: имя, папка и степень сжатия.</summary>
internal sealed class CompressDialog : ArchiveDialog
{
    private static readonly CompressionLevel[] Levels = { CompressionLevel.NoCompression, CompressionLevel.Fastest, CompressionLevel.Optimal, CompressionLevel.SmallestSize };

    public string Archive { get; private set; } = "";
    public CompressionLevel Level { get; private set; } = CompressionLevel.Optimal;

    public CompressDialog(Window owner, int count, string name, string folder)
        : base(owner, L.F("Сжать {0}", FileOperations.Plural(count, L.T("объект"), L.T("объекта"), L.T("объектов"))))
    {
        var nameBox = Field(name);
        Row(L.T("Имя архива"), nameBox);
        var folderBox = FolderRow(L.T("Куда"), folder);
        Row(L.T("Сжатие"), Segments(new[] { L.T("Без сжатия"), L.T("Быстро"), L.T("Обычное"), L.T("Сильное") }, 2, i => Level = Levels[i]));
        Buttons(L.T("Создать"), () =>
        {
            string file = nameBox.Text.Trim();
            if (ArchivePath.IsZipName(file)) file = file[..^4].TrimEnd();
            if (file.Length == 0 || ArchivePath.Sanitize(file) != file || file.Contains('\\'))
            {
                MacDialog.Alert(this, L.T("Такое имя не подойдёт"), L.T("Имя не может содержать символы  \\ / : * ? \" < > |"));
                return;
            }
            if (CheckFolder(folderBox.Text) is not { } dir) return;
            string path = Path.Combine(dir, file + ".zip");
            if (Directory.Exists(path))
            {
                MacDialog.Alert(this, L.F("«{0}» уже существует.", file + ".zip"), L.T("Это папка. Выберите другое имя."));
                return;
            }
            if (File.Exists(path) && !MacDialog.Confirm(this, L.F("Заменить «{0}»?", file + ".zip"),
                    L.T("Такой архив уже есть в этой папке. Его содержимое будет потеряно."), L.T("Заменить"), destructive: true))
                return;
            Archive = path;
            DialogResult = true;
        }, L.T("Отмена"));
        Loaded += (_, _) => { nameBox.Focus(); nameBox.SelectAll(); };
    }

    private static FrameworkElement Segments(string[] titles, int selected, Action<int> pick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var host = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(2), Child = row, HorizontalAlignment = HorizontalAlignment.Left };
        host.SetResourceReference(Border.BackgroundProperty, "Theme.Field");
        for (int i = 0; i < titles.Length; i++)
        {
            int index = i;
            var seg = new Border
            {
                CornerRadius = new CornerRadius(5), Padding = new Thickness(10, 4, 10, 5), Cursor = Cursors.Hand, Background = Brushes.Transparent,
                Child = new TextBlock { Text = titles[i], FontSize = 12.5 },
            };
            if (i == selected) seg.SetResourceReference(Border.BackgroundProperty, "Theme.SidebarSelected");
            seg.MouseLeftButtonUp += (_, _) =>
            {
                foreach (Border s in row.Children) s.Background = Brushes.Transparent;
                seg.SetResourceReference(Border.BackgroundProperty, "Theme.SidebarSelected");
                pick(index);
            };
            row.Children.Add(seg);
        }
        return host;
    }
}

/// <summary>Свойства архива или объекта внутри него.</summary>
internal sealed class ArchivePropertiesWindow : ArchiveDialog
{
    /// <param name="node">Объект внутри архива; null — сам архив.</param>
    /// <param name="shownPath">Где лежит архив на самом деле (для архива, открытого из другого архива).</param>
    public ArchivePropertiesWindow(Window owner, ArchiveIndex index, ArchiveNode? node, string shownPath)
        : base(owner, node?.Name ?? Path.GetFileName(shownPath))
    {
        string location = Path.GetDirectoryName(shownPath) ?? "";
        if (node == null)
        {
            Row(L.T("Тип"), L.F("Архив {0}", index.Format) + (index.CanEdit ? "" : L.T(" (только чтение)")));
            Row(L.T("Где"), location);
            Row(L.T("Размер архива"), Bytes(index.Stamp.Length));
            Row(L.T("После распаковки"), Bytes(index.TotalSize));
            Row(L.T("Содержимое"), Counts(index.FileCount, index.FolderCount));
            Row(L.T("Сжатие"), Ratio(index.TotalSize, index.Stamp.Length));
            var methods = index.Entries.Where(e => !e.IsFolder && e.Method.Length > 0).Select(e => e.Method).Distinct().Take(4).ToList();
            if (methods.Count > 0) Row(L.T("Способ сжатия"), string.Join(", ", methods));
            Row(L.T("Пароль"), index.HasEncrypted ? L.T("Есть") : L.T("Нет"));
            Row(L.T("Изменён"), FileOperations.FormatDate(index.Stamp.Written.ToLocalTime()));
            if (index.UnsafeCount > 0) Row(L.T("Внимание"), L.F("Объекты с опасными путями будут пропущены: {0}", index.UnsafeCount));
            if (index.Comment.Length > 0) Row(L.T("Комментарий"), index.Comment.Length > 400 ? index.Comment[..400] + "…" : index.Comment);
        }
        else
        {
            Row(L.T("Тип"), node.IsFolder ? L.T("Папка") : FileOperations.TypeName(Path.GetExtension(node.Name)));
            Row(L.T("Где"), ArchivePath.Combine(shownPath, ArchivePath.Parent(node.Path)));
            Row(L.T("Размер"), Bytes(node.Size));
            if (node.PackedSize > 0)
            {
                Row(L.T("В архиве занимает"), Bytes(node.PackedSize));
                Row(L.T("Сжатие"), Ratio(node.Size, node.PackedSize));
            }
            if (node.IsFolder) Row(L.T("Содержимое"), Counts(node.FileCount, node.SelfAndDescendants().Count(n => n.IsFolder) - 1));
            if (node.Entry is { IsFolder: false } e)
            {
                if (e.Method.Length > 0) Row(L.T("Способ сжатия"), e.Method);
                Row(L.T("Пароль"), e.Encrypted ? L.T("Есть") : L.T("Нет"));
                if (e.Crc != 0) Row("CRC-32", e.Crc.ToString("X8"));
            }
            if (node.Modified != default) Row(L.T("Изменён"), FileOperations.FormatDate(node.Modified));
        }

        Button? windows = null;
        if (node == null)
        {
            windows = new Button { Content = L.T("Свойства Windows…"), Style = (Style)FindResource("MacButton"), Margin = new Thickness(0, 0, 8, 0) };
            windows.Click += (_, _) =>
            {
                Close();
                FileOperations.ShowProperties(index.File);
            };
        }
        Buttons(L.T("ОК"), Close, extra: windows);
    }

    private static string Bytes(long n) => L.F("{0} ({1:N0} байт)", FileOperations.FormatSize(n), n);
}
