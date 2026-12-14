using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>
/// Что вообще разрешено делать. Проверяется дважды: перед операцией в программе и ещё раз в помощнике с правами администратора —
/// он не доверяет тому, что ему прислали. Правило простое: чего нет в списках, то запрещено.
/// </summary>
public static class SafetyPolicy
{
    /// <summary>Почему операцию выполнять нельзя; null — можно.</summary>
    public static string? Check(OptimizerOp op, int build)
    {
        string unknown = L.T("Оптимизатор не знает такой операции — она не выполнена");
        switch (op.Kind)
        {
            case OpKind.RemoveApp or OpKind.Deprovision:
                if (!AppRules.IsFamilyName(op.Target)) return unknown;
                return AppRules.IsProtected(AppRules.PackageOf(op.Target)) ? L.T("На этом приложении держится Windows или другие программы — удалять его нельзя") : null;

            case OpKind.RestoreApp:
                return AppRules.IsFamilyName(op.Target) ? null : unknown;

            case OpKind.UninstallProgram:
                return AppScanner.IsValidProgramId(op.Target) ? null : unknown;

            case OpKind.Feature or OpKind.Capability:
                var f = FeatureRules.Find(op.Target);
                return f == null || f.Risk == RiskLevel.Red || f.IsCapability != (op.Kind == OpKind.Capability) || op.Value is not ("on" or "off") ? unknown : null;

            case OpKind.Service:
                var s = ServiceRules.Find(op.Target);
                if (s == null || ServiceRules.Parse(op.Value) == null) return unknown;
                return s.Risk == RiskLevel.Red ? L.T("Эта служба нужна для защиты и работы Windows — менять её нельзя") : null;

            case OpKind.Startup:
                if (!StartupScanner.IsValidId(op.Target) || !StartupScanner.IsValidValue(op.Target, op.Value)) return unknown;
                return StartupScanner.LockReason(op.Target).Length > 0 && !StartupScanner.IsOn(op.Target, op.Value) ? L.T("Это часть защиты Windows — выключать нельзя") : null;

            case OpKind.Tweak:
                var t = TweakRules.Find(op.Target);
                if (t == null || op.Value != "on" && TweakRules.ParseRaw(t, op.Value) == null) return unknown;
                return t.Fits(build) ? null : L.T("Эта настройка не подходит к вашей версии Windows");

            case OpKind.Clean:
                return JunkCatalog.Find(op.Target) == null ? unknown : null;

            case OpKind.RestorePoint:
                return null;

            default:
                return unknown;
        }
    }

    public static bool NeedsAdmin(OptimizerOp op) => op.Kind switch
    {
        OpKind.Deprovision or OpKind.Feature or OpKind.Capability or OpKind.Service or OpKind.RestorePoint => true,
        OpKind.Startup => StartupScanner.NeedsAdmin(op.Target),
        OpKind.Tweak => TweakRules.Find(op.Target)?.NeedsAdmin == true,
        OpKind.Clean => JunkCatalog.Find(op.Target)?.Admin == true,
        _ => false,
    };
}
