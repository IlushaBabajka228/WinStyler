using WinStyler.Core.Localization;
using WinStyler.Core.Platform;

namespace WinStyler.Core.Optimizer;

public enum HealthState { Good, Attention, Bad }

/// <summary>Один измеренный показатель. Никаких выдуманных баллов.</summary>
public sealed record HealthCheck(string Title, string Value, HealthState State, string Advice = "");

/// <summary>Предлагаемое изменение, которое пользователь может отметить или снять.</summary>
public sealed record PlanItem(OptimizerOp Op, string Section, string Title, string Why, string Effect, bool Checked, bool NeedsAdmin, bool CanUndo);

public enum LightProfile { Balanced, Performance, Minimal }

/// <summary>Рекомендация: что заметили, что предлагаем, что это даст и чем грозит.</summary>
public sealed record Recommendation(string Id, string Glyph, string Color, string Title, string Problem, string Solution, string Benefit, string Risk)
{
    /// <summary>Что применить прямо отсюда (пусто — нужно выбрать на странице <see cref="Page"/>).</summary>
    public IReadOnlyList<PlanItem> Items { get; init; } = Array.Empty<PlanItem>();
    public string Page { get; init; } = "";
}

/// <summary>Выводы по результатам сканирования. Чистые функции: Windows не трогают, поэтому легко проверяются тестами.</summary>
public static class Advisor
{
    private static string Size(long b) => FileOperations.FormatSize(b);

    public static string CountStartup(int n) => FileOperations.Plural(n, L.T("программа"), L.T("программы"), L.T("программ"));
    public static string CountApps(int n) => FileOperations.Plural(n, L.T("приложение"), L.T("приложения"), L.T("приложений"));

    // ---------- Состояние ----------

    public static List<HealthCheck> Health(Snapshot s)
    {
        var i = s.Info;
        var list = new List<HealthCheck>();
        if (i.DiskTotal > 0)
        {
            double free = (double)i.DiskFree / i.DiskTotal;
            list.Add(new(L.F("Свободно на диске {0}", i.DiskName), L.F("{0} из {1}", Size(i.DiskFree), Size(i.DiskTotal)),
                free < 0.08 ? HealthState.Bad : free < 0.15 ? HealthState.Attention : HealthState.Good,
                free < 0.15 ? L.T("Windows нужен запас места для обновлений и файла подкачки. Загляните в «Очистку»") : ""));
        }
        if (i.RamTotal > 0)
        {
            double used = (double)i.RamUsed / i.RamTotal;
            list.Add(new(L.T("Память сейчас"), L.F("занято {0:0}%", used * 100),
                used >= 0.92 ? HealthState.Bad : used >= 0.8 ? HealthState.Attention : HealthState.Good,
                used >= 0.8 ? L.T("Закройте лишние программы или уменьшите автозагрузку") : ""));
        }
        int startup = s.Startup.Count(x => x.Enabled);
        list.Add(new(L.T("Автозагрузка"), startup == 0 ? L.T("пусто") : CountStartup(startup),
            startup > 15 ? HealthState.Bad : startup > 8 ? HealthState.Attention : HealthState.Good,
            startup > 8 ? L.T("Каждая программа удлиняет включение компьютера и занимает память") : ""));
        if (i.RestartPending)
            list.Add(new(L.T("Перезагрузка"), L.T("нужна"), HealthState.Attention, L.T("Windows ждёт перезагрузки, чтобы закончить обновление")));
        else if (i.Uptime.TotalDays >= 14)
            list.Add(new(L.T("Без перезагрузки"), FileOperations.Plural((int)i.Uptime.TotalDays, L.T("день"), L.T("дня"), L.T("дней")), HealthState.Attention, L.T("Перезагрузка освободит память, которую не вернули программы")));
        return list;
    }

    public static HealthState Overall(IEnumerable<HealthCheck> checks) => checks.Select(c => c.State).DefaultIfEmpty(HealthState.Good).Max();

    /// <summary>Сколько нашлось необязательного: приложения, службы, фоновые функции.</summary>
    public static (int Apps, int Services, int Tweaks) Opportunities(Snapshot s) => (
        s.Apps.Count(a => a.Optional), s.Services.Count(IsIdleGreen), s.Tweaks.Count(t => !t.Applied && t.Risk == RiskLevel.Green));

    /// <summary>«Зелёная» служба, которая работает или стартует с Windows. Остановленная «вручную» ничего не тратит — её не предлагаем.</summary>
    private static bool IsIdleGreen(ServiceItem s) => s.Risk == RiskLevel.Green && s.IsActive;

    // ---------- Предложения ----------

    private static PlanItem FromStartup(StartupItem i, bool on) => new(i.SetOp(false), L.T("Автозагрузка"), i.Name,
        i.Publisher.Length > 0 ? i.Publisher + " · " + i.Source : i.Source, L.T("Программа не запустится сама — откройте её, когда понадобится"), on, i.NeedsAdmin, true);

    private static PlanItem FromService(ServiceItem i, bool on) => new(i.SetOp(ServiceStart.Disabled), L.T("Службы"), i.Name, i.Effect, "", on, true, true);

    private static PlanItem FromTweak(TweakItem i, bool on) => new(i.ApplyOp, L.T("Фоновые функции"), i.Name, i.Description, i.Effect, on, i.NeedsAdmin, true);

    private static PlanItem FromApp(AppItem i, bool on) => new(i.RemoveOp, L.T("Приложения"), i.Name, i.Description, i.Caution, on, false, i.IsStore);

    private static PlanItem? FromJunk(Snapshot s, bool on)
    {
        // Корзину сюда не берём: там могут лежать файлы, которые ещё передумают удалять.
        long temp = s.Junk.FirstOrDefault(j => j.Id == "temp")?.Bytes ?? 0;
        if (temp < 50_000_000 || JunkCatalog.Find("temp") is not { } c) return null;
        return new(new OptimizerOp(OpKind.Clean, c.Id, c.Title), L.T("Очистка"), c.Title, L.F("Можно освободить {0}", Size(temp)), L.T("Удалённые временные файлы вернуть нельзя"), on, false, false);
    }

    private static readonly string[] Effects = { "window-animations", "control-animations", "transparency" };

    /// <summary>
    /// Что предлагает профиль. Отмечено заранее только то, что легко вернуть; удаление приложений всегда оставляем на выбор пользователя.
    /// </summary>
    public static List<PlanItem> Plan(Snapshot s, LightProfile profile)
    {
        var list = new List<PlanItem>();
        bool perf = profile >= LightProfile.Performance, min = profile == LightProfile.Minimal;

        foreach (var i in s.Startup.Where(x => x.Enabled && x.Locked.Length == 0))
        {
            bool easy = AppRules.IsEasyStartup(i);
            if (easy || perf) list.Add(FromStartup(i, easy));
        }
        foreach (var t in s.Tweaks.Where(t => !t.Applied))
        {
            bool effect = Effects.Contains(t.Id);
            if (effect ? min : t.Id is "game-dvr" or "suggestions" || perf) list.Add(FromTweak(t, t.Risk == RiskLevel.Green));
        }
        if (perf)
            foreach (var v in s.Services.Where(v => v.IsActive && (v.Risk == RiskLevel.Green || min && v.Risk == RiskLevel.Yellow && Suits(v, s.Info))))
                list.Add(FromService(v, v.Risk == RiskLevel.Green));
        if (perf)
            foreach (var a in s.Apps.Where(a => a.Optional)) list.Add(FromApp(a, false));
        if (FromJunk(s, true) is { } junk) list.Add(junk);
        return list;
    }

    /// <summary>Не предлагать то, что этому компьютеру точно нужно.</summary>
    private static bool Suits(ServiceItem v, SystemInfo info) => v.Id switch
    {
        "Spooler" => !info.HasPrinters,
        "SysMain" => info.Disk == DiskKind.Ssd,
        "WSearch" => false, // на ней держится поиск файлов в самом WinStyler
        _ => true,
    };

    /// <summary>Какой профиль подходит этому компьютеру.</summary>
    public static LightProfile Suggest(SystemInfo i) =>
        i.RamTotal > 0 && i.RamTotal < 5L << 30 || i.Cores is > 0 and <= 2 ? LightProfile.Minimal : i.IsWeak ? LightProfile.Performance : LightProfile.Balanced;

    public static List<Recommendation> Recommend(Snapshot s, IReadOnlyCollection<string> dismissed)
    {
        var list = new List<Recommendation>();

        var enabled = s.Startup.Where(x => x.Enabled && x.Locked.Length == 0).ToList();
        if (enabled.Count >= 5 || enabled.Any(AppRules.IsEasyStartup))
            list.Add(new("startup", "\uE7E8", "#34C759", L.F("В автозагрузке: {0}", CountStartup(enabled.Count)),
                L.T("Они запускаются вместе с Windows и остаются работать в фоне"),
                L.T("Оставьте только то, что нужно постоянно: мессенджер, облако, драйверы"),
                L.T("Меньше программ грузится при включении и занимает память"),
                L.T("Выключенные программы не пришлют уведомлений, пока вы их не откроете. Включить обратно можно в любой момент"))
            {
                Items = enabled.OrderByDescending(AppRules.IsEasyStartup).Select(i => FromStartup(i, AppRules.IsEasyStartup(i))).ToList(), Page = "optimizer-startup",
            });

        var broken = s.Startup.Where(x => x.Enabled && x.FileMissing && x.Locked.Length == 0).ToList();
        if (broken.Count > 0)
            list.Add(new("startup-missing", "\uE7BA", "#FF9F0A", L.F("Записей автозагрузки без файла: {0}", broken.Count),
                L.T("Программу удалили, а запись о её запуске осталась"), L.T("Выключить такие записи"), L.T("Windows не будет искать несуществующие файлы"), L.T("Ничем: этих файлов на диске нет"))
            { Items = broken.Select(i => FromStartup(i, true)).ToList(), Page = "optimizer-startup" });

        var apps = s.Apps.Where(a => a.Optional).ToList();
        if (apps.Count > 0)
            list.Add(new("apps", "\uE71D", "#0A84FF", L.F("Необязательные приложения: {0}", apps.Count),
                string.Join(", ", apps.Take(6).Select(a => a.Name)) + (apps.Count > 6 ? "…" : ""),
                L.T("Посмотрите список и удалите то, чем не пользуетесь"), L.T("Освободится место, а часть приложений перестанет работать в фоне"),
                L.T("Данные удалённых приложений пропадут. Сами приложения можно поставить снова из Microsoft Store")) { Page = "optimizer-apps" });

        var unused = s.Apps.Where(a => a is { IsStore: true, LastUsed: { } d } && (s.Taken - d).TotalDays >= 90).ToList();
        if (unused.Count > 0)
            list.Add(new("unused", "\uE823", "#BF5AF2", L.F("Не открывали больше трёх месяцев: {0}", CountApps(unused.Count)),
                string.Join(", ", unused.Take(6).Select(a => a.Name)) + (unused.Count > 6 ? "…" : ""),
                L.T("Решите, нужны ли они вам"), L.T("Освободится место"), L.T("Windows помнит только запуски из «Пуска» и Проводника — проверьте сами, прежде чем удалять")) { Page = "optimizer-apps" });

        long junk = s.Junk.Where(j => JunkCatalog.Find(j.Id) is { Default: true, Admin: false } && j.Id != "recycle").Sum(j => j.Bytes ?? 0);
        if (junk >= 500_000_000)
            list.Add(new("junk", "\uE74D", "#FF9F0A", L.F("Временные файлы: {0}", Size(junk)), L.T("Программы создали их на время и не убрали"),
                L.T("Удалить временные файлы и кэш"), L.F("Освободится до {0}", Size(junk)), L.T("Браузер и программы один раз загрузят кэш заново. Вернуть удалённое нельзя"))
            {
                Items = s.Junk.Where(j => j.Bytes > 0 && JunkCatalog.Find(j.Id) is { Default: true, Admin: false } && j.Id != "recycle").Select(j =>
                {
                    var c = JunkCatalog.Find(j.Id)!;
                    return new PlanItem(new OptimizerOp(OpKind.Clean, c.Id, c.Title), L.T("Очистка"), c.Title, c.Hint + " · " + Size(j.Bytes ?? 0), "", true, false, false);
                }).ToList(),
                Page = "optimizer-junk",
            });

        var background = s.Tweaks.Where(t => !t.Applied && t.Risk == RiskLevel.Green && !Effects.Contains(t.Id)).Select(t => FromTweak(t, true))
            .Concat(s.Services.Where(IsIdleGreen).Select(v => FromService(v, true))).ToList();
        if (background.Count > 0)
            list.Add(new("background", "\uE9F5", "#5E5CE6", L.F("Необязательные фоновые функции: {0}", background.Count),
                L.T("Windows держит их включёнными для всех, даже если ими никто не пользуется"), L.T("Выключите то, что не нужно"),
                L.T("Меньше процессов в фоне и меньше рекламы в Windows"), L.T("Что перестанет работать, написано у каждого пункта. Всё можно вернуть в «Истории»"))
            { Items = background, Page = "optimizer-services" });

        if (s.Info.IsWeak && s.Tweaks.Any(t => !t.Applied && Effects.Contains(t.Id)))
            list.Add(new("effects", "\uE790", "#FF375F", L.T("Визуальные эффекты"), L.T("Памяти, ядер или скорости диска у этого компьютера немного"),
                L.T("Выключите анимации, если хотите, чтобы окна открывались сразу"), L.T("Окна и меню появляются без задержки на анимацию"), L.T("Windows станет выглядеть проще"))
            { Items = s.Tweaks.Where(t => !t.Applied && Effects.Contains(t.Id)).Select(t => FromTweak(t, t.Risk == RiskLevel.Green)).ToList(), Page = "optimizer-light" });

        return list.Where(r => !dismissed.Contains(r.Id)).ToList();
    }
}
