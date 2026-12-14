using System.Runtime.InteropServices;
using WinStyler.Core.Localization;
using WinStyler.Core.Optimizer;

namespace WinStyler.Admin;

/// <summary>
/// Помощник с правами администратора. Запускает его только сама программа: WinStyler.Admin.exe имя-канала.
/// Он сам выясняет, кто просит и для какого пользователя, выполняет операции из списка <see cref="AdminPolicy"/> и закрывается.
/// </summary>
internal static class Program
{
    private const int Done = 0, Refused = 2, Crashed = 3;

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetDefaultDllDirectories(uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBoxW(IntPtr owner, string text, string title, uint type);

    private static int Main(string[] args)
    {
        try
        {
            if (!SetDefaultDllDirectories(0x800 /* только System32 */)) return Refuse("cannot restrict DLL search");
            if (!Environment.IsPrivilegedProcess) return Refuse("started without administrator rights");
            if (args.Length != 1) return Refuse("bad arguments");
            // По этому имени установщик видит, что помощник занят, и не меняет файлы у него под руками.
            using var busy = new Mutex(false, "WinStyler.Admin.Busy");
            string dir = Path.GetDirectoryName(Environment.ProcessPath)!;
            if (InstallGuard.Check(dir) is { } why) return Refuse("unprotected folder: " + why);
            return AdminHost.Serve(args[0], new AdminHost.Setup(Path.Combine(dir, AdminProtocol.AppExe), Environment.OSVersion.Version.Build,
                Operations.Execute, Confirm, (e, text) => SecurityLog.Write(e, text))) ? Done : Refused;
        }
        catch (Exception ex)
        {
            SecurityLog.Write(SecurityLog.Event.OperationFailed, "Helper stopped: " + ex);
            return Crashed;
        }
    }

    private static int Refuse(string why)
    {
        SecurityLog.Write(SecurityLog.Event.Refused, "Helper refused to work: " + why);
        return Refused;
    }

    /// <summary>Названия берём из своих правил, а не из просьбы: там могло быть написано что угодно.</summary>
    private static bool Confirm(IReadOnlyList<OptimizerOp> ops)
    {
        var lines = ops.Select(o => "•  " + (o.Kind == OpKind.Feature ? FeatureRules.Find(o.Target)!.Name : ServiceRules.Find(o.Target)!.Id)).Distinct();
        string text = L.T("Эти изменения ослабляют защиту компьютера:") + "\n\n" + string.Join("\n", lines) + "\n\n" + L.T("Выполнить их? Если вы этого не просили, нажмите «Нет».");
        // YESNO, значок предупреждения, по умолчанию «Нет», поверх всех окон.
        return MessageBoxW(IntPtr.Zero, text, "WinStyler", 0x4 | 0x30 | 0x100 | 0x1000 | 0x10000) == 6;
    }
}
