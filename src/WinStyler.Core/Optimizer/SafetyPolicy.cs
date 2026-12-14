using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>
/// Что вообще разрешено делать оптимизатору. Операции администратора проверяет <see cref="AdminPolicy"/> (и ещё раз — помощник),
/// остальные выполняет сама программа с обычными правами. Чего нет в списках, то запрещено.
/// </summary>
public static class SafetyPolicy
{
    /// <summary>Почему операцию выполнять нельзя; null — можно.</summary>
    public static string? Check(OptimizerOp op, int build)
    {
        if (NeedsAdmin(op)) return AdminPolicy.Check(op, build);
        string unknown = L.T("Оптимизатор не знает такой операции — она не выполнена");
        return op.Kind switch
        {
            OpKind.RemoveApp => AdminPolicy.CheckPackage(op.Target, unknown),
            OpKind.RestoreApp => AppRules.IsFamilyName(op.Target) ? null : unknown,
            OpKind.UninstallProgram => AppScanner.IsValidProgramId(op.Target) ? null : unknown,
            OpKind.Startup => AdminPolicy.CheckStartup(op, unknown),
            OpKind.Tweak => AdminPolicy.CheckTweak(op, build, unknown),
            OpKind.Clean => JunkCatalog.Find(op.Target) == null ? unknown : null,
            _ => unknown,
        };
    }

    public static bool NeedsAdmin(OptimizerOp op) => AdminPolicy.NeedsAdmin(op);
}
