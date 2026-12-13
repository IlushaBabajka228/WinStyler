using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using WinStyler.Core.Archives;
using WinStyler.Core.Platform;
using WinStyler.Core.Localization;

namespace WinStyler.Modules.Finder;

/// <summary>Файл, папка или диск в окне Проводника.</summary>
public sealed class FileEntry : INotifyPropertyChanged
{
    public required string Path { get; set; }
    public required string Name { get; set; }
    public bool IsFolder { get; init; }
    public bool IsDrive { get; init; }
    public bool IsHidden { get; init; }

    /// <summary>Для объектов в Корзине — откуда удалён (полный путь), иначе null.</summary>
    public string? RestorePath { get; init; }
    public bool IsTrashed => RestorePath != null;

    /// <summary>Для объектов внутри архива — запись оглавления: файла на диске у них нет. Иначе null.</summary>
    public ArchiveNode? Archived { get; init; }
    public bool IsArchived => Archived != null;

    /// <summary>Сам архив на диске — открываем его как папку.</summary>
    public bool IsArchiveFile => !IsFolder && !IsArchived && !IsTrashed && ArchivePath.IsArchiveName(Path);

    private long _size = -1;

    /// <summary>Размер файла; у папки — -1, пока не посчитан в фоне.</summary>
    public long Size
    {
        get => _size;
        set
        {
            if (_size == value) return;
            _size = value;
            OnChanged();
            OnChanged(nameof(SizeText));
        }
    }

    /// <summary>Сколько объектов внутри папки (когда посчитан размер).</summary>
    public int ItemCount { get; set; } = -1;

    /// <summary>Заполненность диска 0..1 (для полоски под значком диска), -1 — неизвестно.</summary>
    public double Fill { get; init; } = -1;
    public bool HasFill => Fill >= 0;
    public bool IsAlmostFull => Fill > 0.9;
    public DateTime Modified { get; init; }

    /// <summary>Доп. строка: для дисков — свободное место, в результатах поиска — где лежит файл.</summary>
    public string? Extra { get; init; }

    /// <summary>Показывать ли расширения (общая настройка для всех окон).</summary>
    public static bool ShowExtensions { get; set; } = true;

    public string Extension => IsFolder ? "" : System.IO.Path.GetExtension(Name);

    public string DisplayName =>
        IsFolder || ShowExtensions || string.IsNullOrEmpty(System.IO.Path.GetFileNameWithoutExtension(Name))
            ? Name
            : System.IO.Path.GetFileNameWithoutExtension(Name);

    public string ModifiedText => FileOperations.FormatDate(Modified);
    public string SizeText => IsDrive ? Extra ?? "—" : IsFolder && Size < 0 ? "—" : FileOperations.FormatSize(Size);
    public string Kind => IsDrive ? L.T("Диск") : IsFolder ? L.T("Папка") : FileOperations.TypeName(Extension);

    /// <summary>Последняя колонка списка: тип, а в Корзине — откуда удалён.</summary>
    public string KindColumn => IsTrashed ? Extra ?? "" : Kind;

    /// <summary>Подпись под значком: для дисков — свободное место.</summary>
    public string Subtitle => IsDrive ? Extra ?? "" : "";

    // ----- Иконки грузятся лениво: только когда строка реально появилась на экране -----

    private ImageSource? _icon, _smallIcon;
    private bool _iconRequested, _smallRequested;

    public ImageSource? Icon
    {
        get
        {
            if (!_iconRequested)
            {
                _iconRequested = true;
                FinderIcons.Request(this, large: true, img => { _icon = img; OnChanged(nameof(Icon)); });
            }
            return _icon;
        }
    }

    public ImageSource? SmallIcon
    {
        get
        {
            if (!_smallRequested)
            {
                _smallRequested = true;
                FinderIcons.Request(this, large: false, img => { _smallIcon = img; OnChanged(nameof(SmallIcon)); });
            }
            return _smallIcon;
        }
    }

    // ----- Состояние в окне -----

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private bool _isRenaming;
    public bool IsRenaming { get => _isRenaming; set => Set(ref _isRenaming, value); }

    /// <summary>Файл вырезан (Ctrl+X) — показываем полупрозрачным, пока не вставят.</summary>
    private bool _isCut;
    public bool IsCut { get => _isCut; set { if (Set(ref _isCut, value)) OnChanged(nameof(Dim)); } }

    /// <summary>Папка подсвечена, потому что над ней держат перетаскиваемые файлы.</summary>
    private bool _isDropTarget;
    public bool IsDropTarget { get => _isDropTarget; set => Set(ref _isDropTarget, value); }

    public double Dim => IsCut || IsHidden ? 0.5 : 1;

    // ----- Цветные теги -----

    private List<TagColor>? _tags;
    public List<TagColor> Tags => _tags ??= IsDrive || IsArchived || Path.StartsWith("::") ? new() : TagStore.Get(Path);
    public bool HasTags => Tags.Count > 0;
    public IEnumerable<Brush> TagBrushes => Tags.Select(t => (Brush)TagStore.Brush(t));

    public void RefreshTags()
    {
        _tags = null;
        OnChanged(nameof(Tags));
        OnChanged(nameof(HasTags));
        OnChanged(nameof(TagBrushes));
    }


    public void RefreshName()
    {
        OnChanged(nameof(Name));
        OnChanged(nameof(DisplayName));
        RefreshTags();
    }

    public static FileEntry From(FileSystemInfo info, string? extra = null)
    {
        bool dir = (info.Attributes & FileAttributes.Directory) != 0;
        return new FileEntry
        {
            Path = info.FullName,
            Name = info.Name,
            IsFolder = dir,
            IsHidden = (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0,
            Size = dir ? -1 : ((FileInfo)info).Length,
            Modified = info.LastWriteTime,
            Extra = extra,
        };
    }

    public static FileEntry FromArchive(string archive, ArchiveNode node, string? extra = null) => new()
    {
        Path = ArchivePath.Combine(archive, node.Path),
        Name = node.Name,
        IsFolder = node.IsFolder,
        IsHidden = node.Name.StartsWith('.') || ((node.Entry?.Attributes ?? 0) & FileAttributes.Hidden) != 0,
        Archived = node,
        Size = node.IsFolder && !Core.Settings.SettingsStore.Current.Explorer.FolderSizes ? -1 : node.Size,
        Modified = node.Modified,
        Extra = extra,
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set(ref bool field, bool value, [CallerMemberName] string? name = null)
    {
        if (field == value) return false;
        field = value;
        OnChanged(name);
        return true;
    }

    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
