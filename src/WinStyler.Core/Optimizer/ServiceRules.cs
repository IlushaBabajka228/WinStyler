using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>
/// Службы, которые показывает оптимизатор. Менять можно только «зелёные» и «жёлтые» из этого списка;
/// «красные» видны, чтобы было понятно, что их не трогают. Служб вне списка для оптимизатора не существует.
/// </summary>
public static class ServiceRules
{
    public sealed record Rule(string Id, RiskLevel Risk, string Effect);

    private static readonly Lazy<Rule[]> _all = new(() => Build().ToArray());
    public static IReadOnlyList<Rule> All => _all.Value;

    public static Rule? Find(string id) => All.FirstOrDefault(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<Rule> Build()
    {
        Rule G(string id, string effect) => new(id, RiskLevel.Green, effect);
        Rule Y(string id, string effect) => new(id, RiskLevel.Yellow, effect);
        Rule R(string id, string effect) => new(id, RiskLevel.Red, effect);

        yield return G("XblAuthManager", L.T("Вход в Xbox Live. Не нужна, если вы не играете в игры из Microsoft Store и Game Pass"));
        yield return G("XblGameSave", L.T("Сохранения игр Xbox в облаке. Не нужна без игр Xbox и Game Pass"));
        yield return G("XboxNetApiSvc", L.T("Сетевая игра Xbox Live. Не нужна без игр Xbox"));
        yield return G("MapsBroker", L.T("Обновление офлайн-карт. Не нужна, если вы не пользуетесь «Картами» Windows"));
        yield return G("RetailDemo", L.T("Демонстрационный режим для витрин магазинов"));
        yield return G("Fax", L.T("Отправка факсов через модем"));
        yield return G("WMPNetworkSvc", L.T("Раздача музыки и видео из старого проигрывателя Windows Media по домашней сети"));
        yield return G("RemoteRegistry", L.T("Правка реестра этого компьютера по сети. Дома не нужна"));
        yield return G("WalletService", L.T("Служба закрытого приложения «Кошелёк»"));

        yield return Y("XboxGipSvc", L.T("Геймпады Xbox. Без неё фирменный геймпад может не работать"));
        yield return Y("GamingServices", L.T("Установка и запуск игр Game Pass. Без неё они не запустятся"));
        yield return Y("DiagTrack", L.T("Отправка диагностических данных в Microsoft. Без неё могут не работать часть советов по неполадкам и программа Windows Insider"));
        yield return Y("dmwappushservice", L.T("Служебные сообщения для управления устройством. На рабочем компьютере может быть нужна организации"));
        yield return Y("Spooler", L.T("Печать. Без неё не работают ни принтеры, ни «Печать в PDF»"));
        yield return Y("SysMain", L.T("Заранее загружает частые программы в память. На жёстком диске лучше оставить: без неё программы открываются дольше"));
        yield return Y("WSearch", L.T("Индекс поиска Windows. Без неё поиск WinStyler и Windows не найдёт файлы"));
        yield return Y("PhoneSvc", L.T("Звонки через «Связь с телефоном»"));
        yield return Y("lfsvc", L.T("Определение местоположения для погоды, карт и поиска устройства"));
        yield return Y("stisvc", L.T("Сканеры и некоторые камеры"));
        yield return Y("wisvc", L.T("Программа Windows Insider. Без неё не придут предварительные сборки"));
        yield return Y("WerSvc", L.T("Отчёты об ошибках программ. Без неё сложнее понять, почему программа упала"));
        yield return Y("SCardSvr", L.T("Смарт-карты и некоторые ключи электронной подписи"));

        string keep = L.T("Защита и работа Windows — отключать нельзя");
        foreach (var id in new[] { "WinDefend", "mpssvc", "BFE", "SecurityHealthService", "wscsvc", "wuauserv", "UsoSvc", "BITS", "CryptSvc", "EventLog", "RpcSs", "Schedule" })
            yield return R(id, keep);
        string net = L.T("Сеть и интернет — отключать нельзя");
        foreach (var id in new[] { "Dhcp", "Dnscache", "nsi", "WlanSvc", "LanmanWorkstation" })
            yield return R(id, net);
    }

    public static string State(ServiceStart start, bool running) => $"{start.ToString().ToLowerInvariant()};{(running ? "running" : "stopped")}";

    /// <summary>Разобрать «auto;running». Любая другая строка — null (например, подправленный руками журнал).</summary>
    public static (ServiceStart Start, bool Running)? Parse(string value)
    {
        var p = value.Split(';');
        if (p.Length != 2 || p[1] is not ("running" or "stopped")) return null;
        ServiceStart? start = p[0] switch
        {
            "auto" => ServiceStart.Auto, "delayed" => ServiceStart.Delayed, "manual" => ServiceStart.Manual, "disabled" => ServiceStart.Disabled, _ => null,
        };
        return start is { } s ? (s, p[1] == "running") : null;
    }

    public static string StartName(ServiceStart s) => s switch
    {
        ServiceStart.Auto => L.T("Автоматически"),
        ServiceStart.Delayed => L.T("Автоматически, с задержкой"),
        ServiceStart.Manual => L.T("Вручную"),
        ServiceStart.Disabled => L.T("Отключена"),
        _ => "—",
    };
}
