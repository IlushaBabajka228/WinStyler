using System.Security.AccessControl;
using WinStyler.Core.Localization;
using WinStyler.Core.Optimizer;

namespace WinStyler.Admin;

/// <summary>
/// Запуск DISM. Во временную папку она распаковывает свои библиотеки и оттуда же их запускает, поэтому обычная папка Temp
/// пользователя не годится: даём новую, куда могут писать только администраторы.
/// </summary>
internal static class Dism
{
    public static OpResult Run(TimeSpan timeout, params string[] args)
    {
        var r = Start(timeout, args);
        if (r.TimedOut) return OpResult.Fail(L.T("Windows не ответила за отведённое время"));
        if (r.Code is 0 or 3010) return new OpResult(true, NeedsRestart: r.Code == 3010);
        // Полезное — последние строки перед путём к журналу DISM.
        var lines = r.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.Contains("dism.log", StringComparison.OrdinalIgnoreCase) && !l.StartsWith('[')).ToList();
        return OpResult.Fail(L.F("DISM, код {0}: {1}", r.Code, string.Join(" ", lines.Skip(Math.Max(3, lines.Count - 2)))));
    }

    /// <summary>Включён ли компонент; null — не удалось узнать. Ждущий перезагрузки считаем уже переключённым.</summary>
    public static bool? IsOn(string feature)
    {
        var r = Start(TimeSpan.FromMinutes(3), "/English", "/Get-FeatureInfo", "/FeatureName:" + feature);
        if (r.Code != 0) return null;
        string? state = r.Text.Split('\n').Select(l => l.Split(':', 2)).FirstOrDefault(p => p.Length == 2 && p[0].Trim() == "State")?[1].Trim();
        return state switch
        {
            "Enabled" or "Enable Pending" => true,
            "Disabled" or "Disable Pending" or "Disabled with Payload Removed" => false,
            _ => null,
        };
    }

    private static CommandRunner.Output Start(TimeSpan timeout, params string[] args)
    {
        string temp = Path.Combine(Path.GetDirectoryName(Environment.SystemDirectory)!, "Temp", "WinStyler-" + Guid.NewGuid().ToString("N"));
        var acl = new DirectorySecurity();
        // Владелец — администраторы; доступ есть только у них и у SYSTEM, ничего не наследуется.
        acl.SetSecurityDescriptorSddlForm("O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)");
        acl.CreateDirectory(temp);
        try { return CommandRunner.RunSystem("dism.exe", args.Prepend("/Online"), timeout, temp); }
        finally
        {
            try { Directory.Delete(temp, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* DISM ещё держит файл: папка закрыта, уберёт очистка системы */ }
        }
    }
}
