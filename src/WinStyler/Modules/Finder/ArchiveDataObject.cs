using System.IO;
using System.Windows;
using WinStyler.Core.Archives;

namespace WinStyler.Modules.Finder;

/// <summary>
/// Объекты из архива, которые отдаём другой программе. Пути известны заранее, а сами файлы
/// появляются во временной папке только когда понадобились (<see cref="Ensure"/>).
/// </summary>
internal sealed class ArchiveBundle
{
    private readonly List<(string Folder, List<ArchiveNode> Nodes)> _groups = new();
    private readonly Func<IReadOnlyCollection<string>, string, Task<ExtractResult?>> _extract;
    private Task<bool>? _work;

    public string[] Paths { get; }

    public ArchiveBundle(string archive, IReadOnlyList<ArchiveNode> nodes, Func<IReadOnlyCollection<string>, string, Task<ExtractResult?>> extract)
    {
        _extract = extract;
        string root = ArchiveTemp.NewFolder();
        // В результатах поиска бывают одинаковые имена из разных папок — раскладываем их по отдельным папкам.
        var paths = new List<string>();
        foreach (var node in nodes)
        {
            int g = _groups.FindIndex(x => !x.Nodes.Any(n => n.Name.Equals(node.Name, StringComparison.OrdinalIgnoreCase)));
            if (g < 0)
            {
                g = _groups.Count;
                _groups.Add((Path.Combine(root, g.ToString()), new()));
            }
            _groups[g].Nodes.Add(node);
            paths.Add(Path.Combine(_groups[g].Folder, node.Name));
        }
        Paths = paths.ToArray();
    }

    /// <summary>Распаковать, если ещё не распаковано; окна при этом не замирают. false — отменили или ошибка.</summary>
    public bool Ensure()
    {
        if (_work is { IsCompletedSuccessfully: true, Result: true } && Paths.All(p => File.Exists(p) || Directory.Exists(p))) return true;
        if (_work is { IsCompleted: true }) _work = null; // прошлый раз отменили или файлы уже убраны
        return ArchiveJobs.Wait(() => _work ??= Run());
    }

    private async Task<bool> Run()
    {
        foreach (var (folder, nodes) in _groups)
            if (await _extract(nodes.Select(n => n.Path).ToList(), folder) is not { Created.Count: > 0 }) return false;
        return true;
    }
}

/// <summary>Список файлов для буфера обмена и перетаскивания, за которым стоит <see cref="ArchiveBundle"/>.</summary>
/// <param name="extractOnRead">true (буфер обмена) — распаковать, когда список запросили; false (перетаскивание) — это сделает тот, кто тащит.</param>
internal sealed class ArchiveDataObject(ArchiveBundle bundle, bool extractOnRead) : IDataObject
{
    private const string PreferredEffect = "Preferred DropEffect";

    public object? GetData(string format, bool autoConvert)
    {
        if (format == PreferredEffect) return new MemoryStream(BitConverter.GetBytes((int)DragDropEffects.Copy));
        if (format != DataFormats.FileDrop) return null;
        if (!extractOnRead) return bundle.Paths;
        if (!bundle.Ensure()) return null;
        return bundle.Paths.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
    }

    public object? GetData(string format) => GetData(format, true);
    public object? GetData(Type format) => null;
    public bool GetDataPresent(string format, bool autoConvert) => format == DataFormats.FileDrop || format == PreferredEffect;
    public bool GetDataPresent(string format) => GetDataPresent(format, true);
    public bool GetDataPresent(Type format) => false;
    public string[] GetFormats(bool autoConvert) => new[] { DataFormats.FileDrop, PreferredEffect };
    public string[] GetFormats() => GetFormats(true);

    public void SetData(object data) { }
    public void SetData(string format, object data) { }
    public void SetData(Type format, object data) { }
    public void SetData(string format, object data, bool autoConvert) { }
}
