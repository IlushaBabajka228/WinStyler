using System.Text.Json.Serialization;

namespace WinStyler.Core.Optimizer;

/// <summary>Что умеет делать Windows Optimizer. Других операций нет: выполнить произвольную команду нельзя.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OpKind>))]
public enum OpKind
{
    /// <summary>Удалить Store-приложение у текущего пользователя. Target — PackageFamilyName.</summary>
    RemoveApp,
    /// <summary>Вернуть Store-приложение. Target — PackageFamilyName.</summary>
    RestoreApp,
    /// <summary>Убрать заготовку приложения для новых пользователей (provisioned). Target — PackageFamilyName.</summary>
    Deprovision,
    /// <summary>Запустить деинсталлятор обычной программы. Target — «источник|ключ» раздела Uninstall.</summary>
    UninstallProgram,
    /// <summary>Компонент Windows. Value — on / off.</summary>
    Feature,
    /// <summary>Дополнительная возможность Windows (Feature on Demand). Value — on / off.</summary>
    Capability,
    /// <summary>Служба. Value — «auto|delayed|manual|disabled;running|stopped».</summary>
    Service,
    /// <summary>Автозагрузка. Target — «источник|имя». Value — on / off или «raw:…» — точное прежнее значение.</summary>
    Startup,
    /// <summary>Фоновая функция / эффект. Value — on (облегчить) или «raw:…» — точные прежние значения.</summary>
    Tweak,
    /// <summary>Очистка. Target — id группы.</summary>
    Clean,
    /// <summary>Точка восстановления Windows.</summary>
    RestorePoint,
}

/// <summary>Одна операция: что сделать и с чем. Команд внутри нет — только вид, цель и значение.</summary>
public sealed record OptimizerOp(OpKind Kind, string Target, string Title, string Value = "");

/// <summary>Чем закончилась операция.</summary>
public sealed record OpResult(bool Ok, string Error = "", string Note = "", bool NeedsRestart = false, long Freed = 0, bool Cancelled = false)
{
    public static OpResult Fail(string error) => new(false, error);
    public static readonly OpResult Cancel = new(false, Cancelled: true);
}

/// <summary>Насколько рискованно менять.</summary>
public enum RiskLevel { Green, Yellow, Red }

public enum AppGroup { Microsoft, Games, Vendor, Other }

/// <summary>Установленное приложение: из Store (Id — PackageFamilyName) или обычная программа (Id — ключ Uninstall).</summary>
public sealed record AppItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    public string Description { get; init; } = "";
    /// <summary>Что случится после удаления (если есть о чём предупредить).</summary>
    public string Caution { get; init; } = "";
    public AppGroup Group { get; init; } = AppGroup.Other;
    public bool IsStore { get; init; }
    /// <summary>Часто не нужно: есть в нашем списке необязательных предустановленных приложений.</summary>
    public bool Optional { get; init; }
    /// <summary>Есть заготовка для новых пользователей Windows.</summary>
    public bool Provisioned { get; init; }
    public string IconPath { get; init; } = "";
    public string Location { get; init; } = "";
    public long Size { get; init; }
    public DateTime? Installed { get; init; }
    /// <summary>Когда запускали (по журналу Windows). null — записи нет, и это НЕ значит «не пользовались».</summary>
    public DateTime? LastUsed { get; init; }

    public OptimizerOp RemoveOp => new(IsStore ? OpKind.RemoveApp : OpKind.UninstallProgram, Id, Name);
}

public sealed record FeatureItem(string Id, bool IsCapability, string Name, string Description, string Caution, RiskLevel Risk, bool Enabled)
{
    /// <summary>Почему нельзя выключить сейчас (нужен другому компоненту); пусто — можно.</summary>
    public string Blocked { get; init; } = "";
    public OptimizerOp SetOp(bool on) => new(IsCapability ? OpKind.Capability : OpKind.Feature, Id, Name, on ? "on" : "off");
}

public enum ServiceStart { Auto, Delayed, Manual, Disabled, Other }

public sealed record ServiceItem(string Id, string Name, string Description, string Effect, RiskLevel Risk, ServiceStart Start, bool Running)
{
    public OptimizerOp SetOp(ServiceStart start) => new(OpKind.Service, Id, Name, ServiceRules.State(start, start != ServiceStart.Disabled && Running));
    /// <summary>Сейчас занимает память или стартует вместе с Windows.</summary>
    public bool IsActive => Running || Start is ServiceStart.Auto or ServiceStart.Delayed;
}

public sealed record StartupItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Command { get; init; } = "";
    public string FilePath { get; init; } = "";
    public string IconPath { get; init; } = "";
    public string Publisher { get; init; } = "";
    /// <summary>Откуда запускается — понятным текстом.</summary>
    public string Source { get; init; } = "";
    public bool Enabled { get; init; }
    public bool NeedsAdmin { get; init; }
    /// <summary>Трогать нельзя (защита Windows, политика организации); текст — почему.</summary>
    public string Locked { get; init; } = "";
    public bool FileMissing { get; init; }
    public OptimizerOp SetOp(bool on) => new(OpKind.Startup, Id, Name, on ? "on" : "off");
}

/// <summary>Фоновая функция Windows; Applied — уже облегчена.</summary>
public sealed record TweakItem(string Id, string Name, string Description, string Effect, RiskLevel Risk, bool Applied, bool NeedsAdmin)
{
    public OptimizerOp ApplyOp => new(OpKind.Tweak, Id, Name, "on");
}

public enum DiskKind { Unknown, Ssd, Hdd }

public sealed record SystemInfo
{
    public string Windows { get; init; } = "";
    public int Build { get; init; }
    public string Cpu { get; init; } = "";
    public int Cores { get; init; }
    public long RamTotal { get; init; }
    public long RamUsed { get; init; }
    public long DiskTotal { get; init; }
    public long DiskFree { get; init; }
    public string DiskName { get; init; } = "C:";
    public DiskKind Disk { get; init; }
    public TimeSpan Uptime { get; init; }
    public bool RestartPending { get; init; }
    /// <summary>Есть настоящие принтеры (не «Печать в PDF» и т.п.).</summary>
    public bool HasPrinters { get; init; }

    public bool IsWindows11 => Build >= 22000;
    /// <summary>Слабый компьютер: мало памяти, мало ядер или обычный жёсткий диск.</summary>
    public bool IsWeak => RamTotal > 0 && RamTotal < 9L << 30 || Cores is > 0 and <= 4 || Disk == DiskKind.Hdd;
}

/// <summary>Размер группы очистки. Bytes == null — без прав администратора не посчитать.</summary>
public sealed record JunkSize(string Id, long? Bytes);

/// <summary>Части сканирования: после изменения перечитываем только то, что могло поменяться.</summary>
[Flags]
public enum ScanPart { None = 0, Info = 1, Apps = 2, Startup = 4, Services = 8, Tweaks = 16, Features = 32, Junk = 64, All = 127 }

/// <summary>Что не удалось прочитать.</summary>
public sealed record ScanError(ScanPart Part, string Text);

/// <summary>Всё, что нашли при сканировании.</summary>
public sealed record Snapshot
{
    public SystemInfo Info { get; init; } = new();
    public IReadOnlyList<AppItem> Apps { get; init; } = Array.Empty<AppItem>();
    public IReadOnlyList<FeatureItem> Features { get; init; } = Array.Empty<FeatureItem>();
    public IReadOnlyList<ServiceItem> Services { get; init; } = Array.Empty<ServiceItem>();
    public IReadOnlyList<StartupItem> Startup { get; init; } = Array.Empty<StartupItem>();
    public IReadOnlyList<TweakItem> Tweaks { get; init; } = Array.Empty<TweakItem>();
    public IReadOnlyList<JunkSize> Junk { get; init; } = Array.Empty<JunkSize>();
    /// <summary>Что не удалось прочитать — показываем, а не прячем.</summary>
    public IReadOnlyList<ScanError> Errors { get; init; } = Array.Empty<ScanError>();
    public DateTime Taken { get; init; } = DateTime.Now;
}

/// <summary>
/// Слой работы с Windows. Настоящий — <see cref="WindowsSystem"/>, для тестов — <see cref="MockSystem"/>.
/// </summary>
public interface IOptimizerSystem
{
    bool IsMock { get; }
    SystemInfo ReadInfo();
    IReadOnlyList<AppItem> ReadApps(CancellationToken ct);
    IReadOnlyList<FeatureItem> ReadFeatures();
    IReadOnlyList<ServiceItem> ReadServices();
    IReadOnlyList<StartupItem> ReadStartup();
    IReadOnlyList<TweakItem> ReadTweaks();
    JunkSize MeasureJunk(string id, CancellationToken ct);

    /// <summary>Точное нынешнее состояние цели — чтобы потом вернуть. null — состояния нет (очистка, точка восстановления).</summary>
    string? ReadState(OptimizerOp op);

    /// <summary>Нужны ли права администратора.</summary>
    bool NeedsAdmin(OptimizerOp op);

    /// <summary>Выполнить одну операцию с правами пользователя.</summary>
    Task<OpResult> RunAsync(OptimizerOp op, IProgress<double>? progress, CancellationToken ct);

    /// <summary>Выполнить операции с правами администратора — одним запросом Windows на все сразу.</summary>
    Task RunElevatedAsync(IReadOnlyList<OptimizerOp> ops, Action<int> started, Action<int, OpResult> done, CancellationToken ct);
}
