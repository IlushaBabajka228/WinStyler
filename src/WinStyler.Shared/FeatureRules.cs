using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>Компоненты Windows, которыми можно управлять. Остальные — только через окно самой Windows.</summary>
public static class FeatureRules
{
    /// <param name="Needs">Что должно быть включено, чтобы этот работал.</param>
    /// <param name="Package">Для возможностей (FoD): начало имени пакета в реестре — так видно, установлена ли она, без прав администратора.</param>
    public sealed record Rule(string Id, RiskLevel Risk, string Name, string Description, string Caution, string[] Needs, string Package = "")
    {
        public bool IsCapability => Package.Length > 0;
    }

    private static readonly Lazy<Rule[]> _all = new(() => Build().ToArray());
    public static IReadOnlyList<Rule> All => _all.Value;
    public static Rule? Find(string id) => All.FirstOrDefault(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<Rule> Build()
    {
        const RiskLevel g = RiskLevel.Green, y = RiskLevel.Yellow;
        string[] none = Array.Empty<string>();
        string virt = L.T("Нужно для виртуальных машин, эмуляторов Android, Docker и WSL");
        string old = L.T("Старые программы и игры, которым он нужен, перестанут запускаться");
        string net = L.T("Чтобы вернуть, понадобится интернет");

        yield return new("WindowsMediaPlayer", g, L.T("Проигрыватель Windows Media (старый)"), L.T("Плеер из Windows 7–10"), L.T("Старые программы, которые показывают видео через него, могут остаться без видео"), none);
        yield return new("WorkFolders-Client", g, L.T("Рабочие папки"), L.T("Синхронизация файлов с сервером организации"), L.T("Нужны, только если их настроил администратор на работе"), none);
        yield return new("Printing-XPSServices-Features", g, L.T("Печать в XPS"), L.T("Виртуальный принтер «Microsoft XPS Document Writer»"), "", none);
        yield return new("Printing-PrintToPDFServices-Features", y, L.T("Печать в PDF"), L.T("Виртуальный принтер «Microsoft Print to PDF»"), L.T("Программы не смогут сохранять документы в PDF через печать"), none);
        yield return new("Printing-Foundation-InternetPrinting-Client", g, L.T("Печать через интернет"), L.T("Подключение к принтерам по адресу http://"), L.T("Некоторые сетевые принтеры подключены именно так"), none);
        yield return new("SMB1Protocol", y, L.T("Общие папки SMB 1.0"), L.T("Устаревший и небезопасный протокол общих папок"), L.T("Старые сетевые диски, роутеры с USB и приставки могут перестать открываться. Включать без нужды не стоит"), none);
        yield return new("LegacyComponents", y, L.T("Компоненты прежних версий"), L.T("Набор для старых программ"), old, none);
        yield return new("DirectPlay", y, "DirectPlay", L.T("Сеть для игр 1990–2000-х годов"), old, new[] { "LegacyComponents" });
        yield return new("NetFx3", y, ".NET Framework 3.5", L.T("Нужен старым программам"), old, none);
        yield return new("VirtualMachinePlatform", y, L.T("Платформа виртуальной машины"), L.T("Основа для WSL 2 и эмуляторов Android"), virt, none);
        yield return new("HypervisorPlatform", y, L.T("Платформа гипервизора Windows"), L.T("Ускорение VirtualBox, VMware и эмуляторов"), virt, none);
        yield return new("Microsoft-Windows-Subsystem-Linux", y, L.T("Подсистема Windows для Linux (WSL)"), L.T("Запуск Linux внутри Windows"), L.T("Установленные системы Linux перестанут запускаться; их файлы останутся"), new[] { "VirtualMachinePlatform" });
        yield return new("Microsoft-Hyper-V-All", y, "Hyper-V", L.T("Виртуальные машины Windows. Есть только в Pro и выше"), virt, none);
        yield return new("Containers-DisposableClientVM", y, L.T("Песочница Windows"), L.T("Чистая одноразовая Windows для проверки подозрительных файлов"), L.T("Открыть подозрительный файл отдельно от системы будет негде"), none);

        yield return new("Browser.InternetExplorer~~~~0.0.11.0", y, L.T("Режим Internet Explorer"), L.T("Открывает в Edge старые сайты: банк-клиенты, госпорталы, рабочие системы"),
            L.T("Такие сайты перестанут открываться.") + " " + net, none, "Microsoft-Windows-InternetExplorer-Optional-Package~");
        yield return new("XPS.Viewer~~~~0.0.1.0", g, L.T("Просмотр XPS"), L.T("Открывает документы .xps и .oxps"), net, none, "Microsoft-Windows-Xps-Xps-Viewer-Opt-Package~");
        yield return new("App.StepsRecorder~~~~0.0.1.0", g, L.T("Запись действий"), L.T("Старая программа для записи шагов со снимками экрана"), net, none, "Microsoft-Windows-StepsRecorder-Package~");
        yield return new("MathRecognizer~~~~0.0.1.0", g, L.T("Распознавание формул"), L.T("Панель рукописного ввода формул"), net, none, "Microsoft-Windows-TabletPCMath-Package~");
    }

    /// <summary>Кто из включённых сломается, если выключить id.</summary>
    public static IEnumerable<Rule> Dependents(string id, Func<string, bool> enabled) =>
        All.Where(r => r.Needs.Contains(id, StringComparer.OrdinalIgnoreCase) && enabled(r.Id));
}
