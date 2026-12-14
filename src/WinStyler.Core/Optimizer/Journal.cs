using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using WinStyler.Core.Settings;

namespace WinStyler.Core.Optimizer;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum JournalStatus { Started, Done, Failed, Cancelled }

/// <summary>Запись об одной операции: что было, что стало и чем закончилось.</summary>
public sealed class JournalEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime Time { get; set; } = DateTime.Now;
    public OpKind Kind { get; set; }
    public string Target { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Точное состояние до операции.</summary>
    public string? Old { get; set; }
    public string? New { get; set; }
    public JournalStatus Status { get; set; }
    public string Error { get; set; } = "";
    public string Note { get; set; } = "";
    public bool NeedsRestart { get; set; }
    /// <summary>Сколько освободила очистка.</summary>
    public long Freed { get; set; }
    /// <summary>Это возврат более ранней операции.</summary>
    public bool IsUndo { get; set; }
    /// <summary>Операцию уже вернули.</summary>
    public bool Undone { get; set; }
}

/// <summary>История изменений: %APPDATA%\WinStyler\optimizer-history.json.</summary>
public sealed class Journal
{
    private const int Keep = 500;
    private readonly string? _file;
    private readonly List<JournalEntry> _entries = new();
    private readonly object _lock = new();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string DefaultFile => Path.Combine(SettingsStore.Dir, "optimizer-history.json");

    /// <param name="file">null — только в памяти (тесты).</param>
    public Journal(string? file)
    {
        _file = file;
        if (file == null || !File.Exists(file)) return;
        try { _entries = JsonSerializer.Deserialize<List<JournalEntry>>(File.ReadAllText(file), Json) ?? new(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Не прочитали — сохраним копию: в ней исходные значения, терять их нельзя.
            try { File.Copy(file, file + ".broken", true); } catch { /* ignore */ }
        }
    }

    /// <summary>Записи, новые — первыми.</summary>
    public IReadOnlyList<JournalEntry> Entries { get { lock (_lock) return _entries.AsEnumerable().Reverse().ToList(); } }

    public void Add(JournalEntry e)
    {
        lock (_lock)
        {
            _entries.Add(e);
            if (_entries.Count > Keep) _entries.RemoveRange(0, _entries.Count - Keep);
            Save();
        }
    }

    public void Remove(JournalEntry e)
    {
        lock (_lock) { _entries.Remove(e); Save(); }
    }

    public void Update(Action change)
    {
        lock (_lock) { change(); Save(); }
    }

    /// <summary>Ошибку записи не глотаем: без сохранённого исходного состояния менять Windows нельзя.</summary>
    private void Save()
    {
        if (_file == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_entries, Json));
        File.Move(_file + ".tmp", _file, true);
    }

    /// <summary>Можно ли вернуть: у операции есть обратная, её ещё не вернули, и после неё ту же цель не меняли.</summary>
    public bool CanUndo(JournalEntry e)
    {
        if (UndoOp(e) == null) return false;
        lock (_lock)
        {
            int at = _entries.IndexOf(e);
            return at >= 0 && !_entries.Skip(at + 1).Any(x => x.Kind == e.Kind && x.Target.Equals(e.Target, StringComparison.OrdinalIgnoreCase) && Counts(x));
        }
    }

    /// <summary>Started бывает, если программу закрыли посреди операции: изменение могло пройти — вернуть дать надо.</summary>
    private static bool Counts(JournalEntry e) => !e.IsUndo && !e.Undone && (e.Status is JournalStatus.Done or JournalStatus.Started);

    public static OptimizerOp? UndoOp(JournalEntry e)
    {
        if (!Counts(e)) return null;
        return e.Kind switch
        {
            OpKind.RemoveApp => new OptimizerOp(OpKind.RestoreApp, e.Target, e.Title),
            OpKind.Feature or OpKind.Capability or OpKind.Service or OpKind.Startup or OpKind.Tweak when e.Old != null => new OptimizerOp(e.Kind, e.Target, e.Title, e.Old),
            _ => null,
        };
    }
}
