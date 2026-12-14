using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>
/// Что можно делать с правами администратора. Здесь весь список: чего нет, то запрещено.
/// Программа проверяет операции ради понятных сообщений, а помощник — ещё раз и всерьёз: присланному он не верит.
/// </summary>
public static class AdminPolicy
{
    public const int MaxOps = 500, MaxText = 400;

    public static bool NeedsAdmin(OptimizerOp op) => op.Kind switch
    {
        OpKind.Deprovision or OpKind.Feature or OpKind.Capability or OpKind.Service or OpKind.RestorePoint => true,
        OpKind.Startup => StartupMarks.NeedsAdmin(op.Target),
        OpKind.Tweak => TweakRules.Find(op.Target)?.NeedsAdmin == true,
        OpKind.Clean => SystemJunk.Find(op.Target) != null,
        _ => false,
    };

    /// <summary>Почему операцию администратора выполнять нельзя; null — можно.</summary>
    public static string? Check(OptimizerOp op, int build)
    {
        string unknown = L.T("Оптимизатор не знает такой операции — она не выполнена");
        // Из JSON вместо строки может прийти null, хотя тип этого не допускает.
        if (op is not { Target: not null, Title: not null, Value: not null } || op.Target.Length > MaxText || op.Title.Length > MaxText || op.Value.Length > MaxText) return unknown;
        if (op.Target.Any(char.IsControl) || op.Value.Any(char.IsControl) || !NeedsAdmin(op)) return unknown;
        switch (op.Kind)
        {
            case OpKind.Deprovision:
                return CheckPackage(op.Target, unknown);

            case OpKind.Feature or OpKind.Capability:
                var f = FeatureRules.Find(op.Target);
                return f == null || f.Risk == RiskLevel.Red || f.IsCapability != (op.Kind == OpKind.Capability) || op.Value is not ("on" or "off") ? unknown : null;

            case OpKind.Service:
                var s = ServiceRules.Find(op.Target);
                if (s == null || ServiceRules.Parse(op.Value) == null) return unknown;
                return s.Risk == RiskLevel.Red ? L.T("Эта служба нужна для защиты и работы Windows — менять её нельзя") : null;

            case OpKind.Startup:
                return CheckStartup(op, unknown);

            case OpKind.Tweak:
                return CheckTweak(op, build, unknown);

            case OpKind.Clean or OpKind.RestorePoint:
                return null;

            default:
                return unknown;
        }
    }

    internal static string? CheckPackage(string family, string unknown) => !AppRules.IsFamilyName(family) ? unknown
        : AppRules.IsProtected(AppRules.PackageOf(family)) ? L.T("На этом приложении держится Windows или другие программы — удалять его нельзя") : null;

    internal static string? CheckStartup(OptimizerOp op, string unknown)
    {
        if (!StartupMarks.IsValidId(op.Target) || !StartupMarks.IsValidValue(op.Target, op.Value)) return unknown;
        return StartupMarks.LockReason(op.Target).Length > 0 && !StartupMarks.IsOn(op.Target, op.Value) ? L.T("Это часть защиты Windows — выключать нельзя") : null;
    }

    internal static string? CheckTweak(OptimizerOp op, int build, string unknown)
    {
        var t = TweakRules.Find(op.Target);
        if (t == null || op.Value != "on" && TweakRules.ParseRaw(t, op.Value) == null) return unknown;
        return t.Fits(build) ? null : L.T("Эта настройка не подходит к вашей версии Windows");
    }

    /// <summary>
    /// Операция ослабляет защиту компьютера. Окно UAC не говорит, что именно будет сделано, поэтому о таком помощник
    /// переспрашивает сам: в его окне (с правами администратора) обычная программа не может нажать «Да» за человека.
    /// </summary>
    public static bool Weakens(OptimizerOp op) => op.Kind switch
    {
        OpKind.Feature => op.Target.Equals("SMB1Protocol", StringComparison.OrdinalIgnoreCase) && op.Value == "on",
        OpKind.Service => op.Target.Equals("RemoteRegistry", StringComparison.OrdinalIgnoreCase) && ServiceRules.Parse(op.Value) is { } s && (s.Running || s.Start != ServiceStart.Disabled),
        _ => false,
    };
}
