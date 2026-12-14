using System.ComponentModel;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>Настоящая Windows. Читает всё без прав администратора; системные изменения отдаёт помощнику (<see cref="ElevatedWorker"/>).</summary>
public sealed class WindowsSystem : IOptimizerSystem
{
    public bool IsMock => false;

    public SystemInfo ReadInfo() => SystemApi.ReadInfo();

    public IReadOnlyList<AppItem> ReadApps(CancellationToken ct) => AppScanner.ReadStore(ct).Concat(AppScanner.ReadPrograms(ct)).ToList();

    public IReadOnlyList<FeatureItem> ReadFeatures()
    {
        var state = SystemApi.ReadFeatures();
        foreach (var (id, on) in SystemApi.ReadCapabilities(FeatureRules.All.Where(r => r.IsCapability))) state[id] = on;
        return DescribeFeatures(state);
    }

    /// <summary>Описания + «нужен другому компоненту». Чего в этой Windows нет, того нет и в списке.</summary>
    internal static List<FeatureItem> DescribeFeatures(IReadOnlyDictionary<string, bool> state)
    {
        bool On(string id) => state.TryGetValue(id, out var v) && v;
        var result = new List<FeatureItem>();
        foreach (var r in FeatureRules.All)
        {
            if (!state.TryGetValue(r.Id, out bool on)) continue;
            var users = on ? FeatureRules.Dependents(r.Id, On).Select(d => d.Name).ToList() : new List<string>();
            result.Add(new FeatureItem(r.Id, r.IsCapability, r.Name, r.Description, r.Caution, r.Risk, on)
            {
                Blocked = users.Count > 0 ? L.F("Сначала выключите: {0}", string.Join(", ", users)) : "",
            });
        }
        return result;
    }

    public IReadOnlyList<ServiceItem> ReadServices() => ServiceRules.All.Select(ServiceControl.Read).OfType<ServiceItem>().ToList();

    public IReadOnlyList<StartupItem> ReadStartup() => StartupScanner.Read(AppScanner.StoreNames());

    public IReadOnlyList<TweakItem> ReadTweaks()
    {
        int build = Environment.OSVersion.Version.Build;
        return TweakRules.All.Where(r => r.Fits(build))
            .Select(r => new TweakItem(r.Id, r.Name, r.Description, r.Effect, r.Risk, TweakRules.ReadRaw(r) == TweakRules.LightRaw(r), r.NeedsAdmin)).ToList();
    }

    public JunkSize MeasureJunk(string id, CancellationToken ct) => new(id, JunkCatalog.Find(id)?.Measure(ct));

    public string? ReadState(OptimizerOp op) => op.Kind switch
    {
        OpKind.RemoveApp or OpKind.RestoreApp => AppScanner.IsInstalled(op.Target) ? "installed" : "absent",
        OpKind.Deprovision => AppScanner.Provisioned().ContainsKey(op.Target) ? "installed" : "absent",
        OpKind.UninstallProgram => AppScanner.ProgramExists(op.Target) ? "installed" : "absent",
        OpKind.Feature => SystemApi.ReadFeatures().TryGetValue(op.Target, out bool on) ? on ? "on" : "off" : null,
        OpKind.Capability => FeatureRules.Find(op.Target) is { } r && SystemApi.ReadCapabilities(new[] { r })[op.Target] ? "on" : "off",
        OpKind.Service => ServiceRules.State(ServiceControl.ReadStart(op.Target), ServiceControl.IsRunning(op.Target)),
        OpKind.Startup => StartupScanner.ReadRaw(op.Target),
        OpKind.Tweak => TweakRules.Find(op.Target) is { } t ? TweakRules.ReadRaw(t) : null,
        _ => null,
    };

    public bool NeedsAdmin(OptimizerOp op) => SafetyPolicy.NeedsAdmin(op);

    public Task<OpResult> RunAsync(OptimizerOp op, IProgress<double>? progress, CancellationToken ct) => op.Kind switch
    {
        OpKind.RemoveApp => AppScanner.RemoveStore(op.Target, progress, ct),
        OpKind.RestoreApp => AppScanner.RestoreStore(op.Target),
        OpKind.UninstallProgram => AppScanner.UninstallProgram(op.Target, ct),
        _ => Task.Run(() => Execute(op, null, ct)),
    };

    public Task RunElevatedAsync(IReadOnlyList<OptimizerOp> ops, Action<int> started, Action<int, OpResult> done, CancellationToken ct) =>
        ElevatedWorker.RunAsync(ops, started, done, ct);

    /// <summary>Синхронные операции: их выполняет и сама программа (без прав), и помощник (с правами).</summary>
    /// <param name="sid">Чей раздел реестра менять, если помощник работает под другой учётной записью.</param>
    internal static OpResult Execute(OptimizerOp op, string? sid, CancellationToken ct)
    {
        try
        {
            switch (op.Kind)
            {
                case OpKind.Deprovision:
                    return AppScanner.Deprovision(op.Target);
                case OpKind.Feature:
                    if (op.Value == "off")
                    {
                        var state = SystemApi.ReadFeatures();
                        var users = FeatureRules.Dependents(op.Target, id => state.GetValueOrDefault(id)).Select(d => d.Name).ToList();
                        if (users.Count > 0) return OpResult.Fail(L.F("Сначала выключите: {0}", string.Join(", ", users)));
                    }
                    // Файлы компонента остаются на диске (без /Remove), поэтому включить обратно можно без интернета.
                    return AppScanner.Dism(op.Value == "on"
                        ? new[] { "/Online", "/Enable-Feature", "/FeatureName:" + op.Target, "/All", "/NoRestart" }
                        : new[] { "/Online", "/Disable-Feature", "/FeatureName:" + op.Target, "/NoRestart" }, TimeSpan.FromMinutes(30));
                case OpKind.Capability:
                    return AppScanner.Dism(new[] { "/Online", op.Value == "on" ? "/Add-Capability" : "/Remove-Capability", "/CapabilityName:" + op.Target, "/NoRestart" }, TimeSpan.FromMinutes(30));
                case OpKind.Service:
                    var s = ServiceRules.Parse(op.Value)!.Value;
                    return ServiceControl.Set(op.Target, s.Start, s.Running);
                case OpKind.Startup:
                    StartupScanner.Write(op.Target, op.Value);
                    return new OpResult(true);
                case OpKind.Tweak:
                    TweakRules.Write(TweakRules.Find(op.Target)!, op.Value, sid);
                    return new OpResult(true, Note: op.Target is "widgets" or "web-search" or "edge-background" ? L.T("Заработает после перезагрузки или нового входа в Windows") : "");
                case OpKind.Clean:
                    long freed = JunkCatalog.Find(op.Target)!.Clean(ct);
                    return new OpResult(true, Freed: freed, Cancelled: ct.IsCancellationRequested);
                case OpKind.RestorePoint:
                    return SystemApi.CreateRestorePoint("WinStyler: Windows Optimizer");
                default:
                    return OpResult.Fail(L.T("Оптимизатор не знает такой операции — она не выполнена"));
            }
        }
        catch (UnauthorizedAccessException) { return OpResult.Fail(L.T("Windows не дала прав на это изменение")); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 5) { return OpResult.Fail(L.T("Windows не дала прав на это изменение")); }
        catch (Exception ex) { return OpResult.Fail(ex.Message); }
    }
}
