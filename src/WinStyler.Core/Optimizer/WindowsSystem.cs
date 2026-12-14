using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>Настоящая Windows. Читает всё без прав администратора; системные изменения отдаёт помощнику (<see cref="AdminClient"/>).</summary>
public sealed class WindowsSystem : IOptimizerSystem
{
    public bool IsMock => false;

    public SystemInfo ReadInfo() => SystemApi.ReadInfo();

    public IReadOnlyList<AppItem> ReadApps(CancellationToken ct) => AppScanner.ReadStore(ct).Concat(AppScanner.ReadPrograms(ct)).ToList();

    public IReadOnlyList<FeatureItem> ReadFeatures()
    {
        var state = SystemApi.ReadFeatures();
        foreach (var (id, on) in ComponentStore.ReadCapabilities(FeatureRules.All.Where(r => r.IsCapability))) state[id] = on;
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
        OpKind.Deprovision => ComponentStore.Provisioned().ContainsKey(op.Target) ? "installed" : "absent",
        OpKind.UninstallProgram => AppScanner.ProgramExists(op.Target) ? "installed" : "absent",
        OpKind.Feature => SystemApi.ReadFeatures().TryGetValue(op.Target, out bool on) ? on ? "on" : "off" : null,
        OpKind.Capability => FeatureRules.Find(op.Target) is { } r && ComponentStore.ReadCapabilities(new[] { r })[op.Target] ? "on" : "off",
        OpKind.Service => ServiceRules.State(ServiceControl.ReadStart(op.Target), ServiceControl.IsRunning(op.Target)),
        OpKind.Startup => StartupMarks.ReadRaw(op.Target),
        OpKind.Tweak => TweakRules.Find(op.Target) is { } t ? TweakRules.ReadRaw(t) : null,
        _ => null,
    };

    public bool NeedsAdmin(OptimizerOp op) => SafetyPolicy.NeedsAdmin(op);

    public Task<OpResult> RunAsync(OptimizerOp op, IProgress<double>? progress, CancellationToken ct) => op.Kind switch
    {
        OpKind.RemoveApp => AppScanner.RemoveStore(op.Target, progress, ct),
        OpKind.RestoreApp => AppScanner.RestoreStore(op.Target),
        OpKind.UninstallProgram => AppScanner.UninstallProgram(op.Target, ct),
        _ => Task.Run(() => Execute(op, ct)),
    };

    public Task RunElevatedAsync(IReadOnlyList<OptimizerOp> ops, Action<int> started, Action<int, OpResult> done, CancellationToken ct) =>
        AdminClient.RunAsync(ops, started, done, ct);

    /// <summary>Операции с обычными правами. Всё, что требует администратора, умеет только помощник.</summary>
    private static OpResult Execute(OptimizerOp op, CancellationToken ct)
    {
        try
        {
            switch (op.Kind)
            {
                case OpKind.Startup:
                    StartupMarks.Write(op.Target, op.Value);
                    return new OpResult(true);
                case OpKind.Tweak:
                    TweakRules.Write(TweakRules.Find(op.Target)!, op.Value);
                    return new OpResult(true);
                case OpKind.Clean:
                    long freed = JunkCatalog.Find(op.Target)!.Clean(ct);
                    return new OpResult(true, Freed: freed, Cancelled: ct.IsCancellationRequested);
                default:
                    return OpResult.Fail(L.T("Оптимизатор не знает такой операции — она не выполнена"));
            }
        }
        catch (UnauthorizedAccessException) { return OpResult.Fail(L.T("Windows не дала прав на это изменение")); }
        catch (Exception ex) { return OpResult.Fail(ex.Message); }
    }
}
