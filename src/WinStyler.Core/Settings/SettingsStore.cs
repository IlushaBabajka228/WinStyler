using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;

namespace WinStyler.Core.Settings;

/// <summary>Загрузка, сохранение и уведомления об изменении настроек.</summary>
public static class SettingsStore
{
    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinStyler");

    public static string FilePath => Path.Combine(Dir, "settings.json");
    private static string LegacyDockPath => Path.Combine(Dir, "dock.json");

    public static AppSettings Current { get; private set; } = new();

    /// <summary>Что-то поменялось — модули должны перечитать настройки.</summary>
    public static event Action? Changed;

    private static DispatcherTimer? _saveTimer;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Самый первый запуск (не было ни settings.json, ни dock.json).</summary>
    public static bool IsFirstRun { get; private set; }

    /// <summary>Настройки прочитаны с диска. До этого сохранять нельзя — записали бы пустые значения поверх настоящих.</summary>
    private static bool _loaded;

    public static void Load()
    {
        _loaded = true;
        IsFirstRun = !File.Exists(FilePath) && !File.Exists(LegacyDockPath);
        Current = ReadFile() ?? MigrateFromDock() ?? new AppSettings { Dock = { Items = DefaultApps.Detect() } };
        Save();
    }

    /// <summary>Только посмотреть язык в файле (без загрузки и сохранения — так можно и в повторной копии).</summary>
    public static string? PeekLanguage()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
            return doc.RootElement.TryGetProperty("Appearance", out var a) && a.TryGetProperty("Language", out var l) ? l.GetString() : null;
        }
        catch
        {
            return null;
        }
    }

    private static AppSettings? ReadFile()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json);
        }
        catch
        {
            // Битый файл — сохраним копию, чтобы ничего не потерять, и начнём заново.
            try { File.Copy(FilePath, FilePath + ".broken", true); } catch { /* ignore */ }
            return null;
        }
    }

    /// <summary>Переносим настройки из первой версии (dock.json).</summary>
    private static AppSettings? MigrateFromDock()
    {
        try
        {
            if (!File.Exists(LegacyDockPath)) return null;
            var old = JsonSerializer.Deserialize<LegacyDockSettings>(File.ReadAllText(LegacyDockPath), Json);
            if (old == null) return null;

            var s = new AppSettings();
            s.Appearance.Theme = old.Theme;
            s.Appearance.IconStyle = old.IconStyle;
            s.Dock.IconSize = old.IconSize;
            s.Dock.Magnification = old.Magnification;
            s.Dock.MagnifyRange = old.MagnifyRange;
            s.Dock.Position = old.Position;
            s.Dock.AutoHide = old.AutoHide;
            s.Dock.AnimateLaunch = old.AnimateLaunch;
            s.Dock.ShowIndicators = old.ShowIndicators;
            s.Dock.ShowRunningApps = old.ShowRunningApps;
            s.Dock.ShowStartButton = old.ShowStartButton;
            s.Dock.ShowTrash = old.ShowTrash;
            s.Dock.Items = old.Items;
            s.Dock.CustomIcons = old.CustomIcons;
            s.Windows.ReplaceTaskbar = old.ReplaceTaskbar;
            s.Windows.TaskbarHiddenByUs = old.TaskbarHiddenByUs;
            s.Windows.OriginalTaskbarAutoHide = old.OriginalTaskbarAutoHide;

            File.Move(LegacyDockPath, LegacyDockPath + ".bak", true);
            return s;
        }
        catch
        {
            return null;
        }
    }

    public static void Save()
    {
        if (!_loaded) return;
        try
        {
            Directory.CreateDirectory(Dir);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
            File.Move(tmp, FilePath, true); // атомарная замена — файл не побьётся при сбое
        }
        catch
        {
            // Не критично: попробуем в следующий раз.
        }
    }

    /// <summary>Сохранить чуть погодя (чтобы не писать на диск на каждый сдвиг ползунка).</summary>
    public static void SaveSoon()
    {
        if (_saveTimer == null)
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); Save(); };
        }
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Сообщить всем модулям, что настройки изменились, и сохранить.</summary>
    public static void NotifyChanged()
    {
        Changed?.Invoke();
        SaveSoon();
    }

    /// <summary>Перечитать файл с диска (если его поправили руками).</summary>
    public static void ReloadFromDisk()
    {
        var fresh = ReadFile();
        if (fresh == null) return;
        // Состояние панели задач берём текущее, чтобы не потерять, как было до нас.
        fresh.Windows.TaskbarHiddenByUs = Current.Windows.TaskbarHiddenByUs;
        fresh.Windows.OriginalTaskbarAutoHide = Current.Windows.OriginalTaskbarAutoHide;
        Current = fresh;
        Changed?.Invoke();
    }

    private sealed class LegacyDockSettings
    {
        public double IconSize { get; set; } = 52;
        public double Magnification { get; set; } = 0.6;
        public double MagnifyRange { get; set; } = 3;
        public DockPosition Position { get; set; } = DockPosition.Bottom;
        public ThemeMode Theme { get; set; } = ThemeMode.Dark;
        public IconStyle IconStyle { get; set; } = IconStyle.MacOS;
        public bool AutoHide { get; set; }
        public bool AnimateLaunch { get; set; } = true;
        public bool ShowIndicators { get; set; } = true;
        public bool ShowRunningApps { get; set; } = true;
        public bool ShowStartButton { get; set; } = true;
        public bool ShowTrash { get; set; } = true;
        public bool ReplaceTaskbar { get; set; }
        public List<DockEntry> Items { get; set; } = new();
        public Dictionary<string, string> CustomIcons { get; set; } = new();
        public bool TaskbarHiddenByUs { get; set; }
        public bool OriginalTaskbarAutoHide { get; set; }
    }
}
