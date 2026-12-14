using System.ComponentModel;
using Microsoft.Win32;
using WinStyler.Core.Localization;
using WinStyler.Core.Optimizer;

namespace WinStyler.Admin;

/// <summary>Сами изменения. Сюда попадает только то, что пропустил <see cref="AdminPolicy"/>; после каждого изменения проверяем результат.</summary>
internal static class Operations
{
    public static OpResult Execute(OptimizerOp op, string sid, CancellationToken ct)
    {
        try
        {
            var r = Run(op, sid, ct);
            return r.Ok && !r.NeedsRestart && !Applied(op, sid) ? OpResult.Fail(L.T("Windows не применила изменение. Возможно, его вернула сама система или политика организации")) : r;
        }
        catch (UnauthorizedAccessException) { return OpResult.Fail(L.T("Windows не дала прав на это изменение")); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 5) { return OpResult.Fail(L.T("Windows не дала прав на это изменение")); }
        catch (Exception ex) { return OpResult.Fail(ex.Message); }
    }

    private static OpResult Run(OptimizerOp op, string sid, CancellationToken ct)
    {
        switch (op.Kind)
        {
            case OpKind.Deprovision:
                if (!ComponentStore.Provisioned().TryGetValue(op.Target, out var full)) return new OpResult(true, Note: L.T("Заготовки для новых пользователей уже нет"));
                return Dism.Run(TimeSpan.FromMinutes(5), "/Remove-ProvisionedAppxPackage", "/PackageName:" + full);

            case OpKind.Feature:
                string feature = FeatureRules.Find(op.Target)!.Id;
                if (op.Value == "on") return Dism.Run(TimeSpan.FromMinutes(30), "/Enable-Feature", "/FeatureName:" + feature, "/All", "/NoRestart");
                var users = FeatureRules.Dependents(feature, id => Dism.IsOn(id) == true).Select(d => d.Name).ToList();
                if (users.Count > 0) return OpResult.Fail(L.F("Сначала выключите: {0}", string.Join(", ", users)));
                // Файлы компонента остаются на диске (без /Remove), поэтому включить обратно можно без интернета.
                return Dism.Run(TimeSpan.FromMinutes(30), "/Disable-Feature", "/FeatureName:" + feature, "/NoRestart");

            case OpKind.Capability:
                return Dism.Run(TimeSpan.FromMinutes(30), op.Value == "on" ? "/Add-Capability" : "/Remove-Capability", "/CapabilityName:" + FeatureRules.Find(op.Target)!.Id, "/NoRestart");

            case OpKind.Service:
                var s = ServiceRules.Parse(op.Value)!.Value;
                return ServiceControl.Set(ServiceRules.Find(op.Target)!.Id, s.Start, s.Running);

            case OpKind.Startup:
                if (!StartupMarks.Exists(op.Target)) return OpResult.Fail(L.T("Этой программы в автозагрузке больше нет"));
                StartupMarks.Write(op.Target, op.Value);
                return new OpResult(true);

            case OpKind.Tweak:
                TweakRules.Write(TweakRules.Find(op.Target)!, op.Value, sid);
                return new OpResult(true, Note: op.Target is "widgets" or "web-search" or "edge-background" ? L.T("Заработает после перезагрузки или нового входа в Windows") : "");

            case OpKind.Clean:
                long freed = SystemJunk.Clean(SystemJunk.Find(op.Target)!, ct);
                return new OpResult(true, Freed: freed, Cancelled: ct.IsCancellationRequested);

            case OpKind.RestorePoint:
                return RestorePoint.Create("WinStyler: Windows Optimizer");

            default:
                return OpResult.Fail(L.T("Оптимизатор не знает такой операции — она не выполнена"));
        }
    }

    /// <summary>Изменение действительно на месте. Где состояния нет (очистка, точка восстановления), верим коду возврата.</summary>
    private static bool Applied(OptimizerOp op, string sid) => op.Kind switch
    {
        OpKind.Deprovision => !ComponentStore.Provisioned().ContainsKey(op.Target),
        // null — DISM не ответила понятно: об успехе она уже сообщила кодом возврата.
        OpKind.Feature => Dism.IsOn(FeatureRules.Find(op.Target)!.Id) is not { } on || on == (op.Value == "on"),
        OpKind.Service => ServiceRules.Parse(op.Value)!.Value.Start is ServiceStart.Other || ServiceControl.ReadStart(op.Target) == ServiceRules.Parse(op.Value)!.Value.Start,
        OpKind.Startup => StartupMarks.IsOn(op.Target, StartupMarks.ReadRaw(op.Target)) == StartupMarks.IsOn(op.Target, op.Value),
        OpKind.Tweak => TweakRules.Find(op.Target) is { } t && TweakRules.ReadRaw(t, sid) == (op.Value == "on" ? TweakRules.LightRaw(t) : op.Value),
        _ => true,
    };
}
