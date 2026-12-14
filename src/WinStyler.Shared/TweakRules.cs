using System.Globalization;
using Microsoft.Win32;
using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>
/// Фоновые функции и эффекты Windows: каждая — несколько известных значений реестра или системных параметров.
/// Прежние значения запоминаются целиком («raw:…»), поэтому возврат точный.
/// </summary>
public static class TweakRules
{
    public enum Root { User, UserPolicy, Machine }

    /// <param name="Light">Значение в «облегчённом» состоянии.</param>
    public sealed record Reg(Root Root, string Key, string Name, int Light);

    /// <summary>Системный параметр (SystemParametersInfo): анимации.</summary>
    public enum Spi { None, WindowAnimations, ControlAnimations }

    public sealed record Rule(string Id, RiskLevel Risk, string Name, string Description, string Effect, Reg[] Values, Spi Param = Spi.None, int MinBuild = 0, int MaxBuild = int.MaxValue)
    {
        public bool NeedsAdmin => Values.Any(v => v.Root != Root.User);
        public bool Fits(int build) => build >= MinBuild && build <= MaxBuild;
    }

    private static readonly Lazy<Rule[]> _all = new(() => Build().ToArray());
    public static IReadOnlyList<Rule> All => _all.Value;
    public static Rule? Find(string id) => All.FirstOrDefault(r => r.Id == id);

    private static IEnumerable<Rule> Build()
    {
        const RiskLevel g = RiskLevel.Green, y = RiskLevel.Yellow;
        const string cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";

        yield return new("game-dvr", g, L.T("Фоновая запись игр"), L.T("Windows держит наготове запись последних минут игры"), L.T("Запись по Win+Alt+R работать не будет"), new Reg[]
        {
            new(Root.User, @"System\GameConfigStore", "GameDVR_Enabled", 0),
            new(Root.User, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0),
        });
        yield return new("suggestions", g, L.T("Реклама и советы Windows"), L.T("Рекомендуемые приложения в «Пуске», их тихая установка и советы в уведомлениях"), L.T("Windows перестанет показывать советы"), new Reg[]
        {
            new(Root.User, cdm, "SilentInstalledAppsEnabled", 0),
            new(Root.User, cdm, "SystemPaneSuggestionsEnabled", 0),
            new(Root.User, cdm, "SoftLandingEnabled", 0),
            new(Root.User, cdm, "SubscribedContent-338388Enabled", 0),
            new(Root.User, cdm, "SubscribedContent-338389Enabled", 0),
        });
        yield return new("background-apps", y, L.T("Приложения Store в фоне"), L.T("Приложения из Store работают, даже когда закрыты"), L.T("Будильник, почта и мессенджеры из Store не пришлют уведомление, пока закрыты"), new Reg[]
        {
            new(Root.User, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 1),
        }, MaxBuild: 21999);
        yield return new("widgets", g, L.T("Виджеты Windows"), L.T("Панель с погодой и новостями держит в памяти несколько процессов"), L.T("Панель виджетов (Win+W) не откроется"), new Reg[]
        {
            new(Root.Machine, @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0),
        }, MinBuild: 22000);
        yield return new("web-search", g, L.T("Интернет-поиск Bing в «Пуске» Windows"), L.T("Запросы в «Пуске» Windows отправляются в Bing"), L.T("Поиск Windows будет искать только на компьютере. Подсказки в строке поиска Проводника Windows тоже пропадут"), new Reg[]
        {
            new(Root.UserPolicy, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1),
        });
        yield return new("edge-background", g, L.T("Edge в фоне"), L.T("Microsoft Edge запускается вместе с Windows и остаётся в памяти после закрытия"), L.T("Edge будет открываться чуть дольше, а в его настройках появится надпись «Управляется организацией»"), new Reg[]
        {
            new(Root.Machine, @"SOFTWARE\Policies\Microsoft\Edge", "StartupBoostEnabled", 0),
            new(Root.Machine, @"SOFTWARE\Policies\Microsoft\Edge", "BackgroundModeEnabled", 0),
        });
        yield return new("window-animations", g, L.T("Анимация окон"), L.T("Плавное сворачивание и разворачивание окон"), L.T("Окна будут появляться сразу"), Array.Empty<Reg>(), Spi.WindowAnimations);
        yield return new("control-animations", g, L.T("Анимация внутри окон"), L.T("Плавные переходы в «Параметрах» и других программах"), L.T("Переходы станут мгновенными"), Array.Empty<Reg>(), Spi.ControlAnimations);
        yield return new("transparency", y, L.T("Прозрачность Windows"), L.T("Размытие и прозрачность окон рисует видеокарта"), L.T("Стекло в WinStyler тоже станет плотным"), new Reg[]
        {
            new(Root.User, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0),
        });
    }

    // ---------- Чтение и запись ----------

    private static RegistryKey Open(Root root, string? sid) => root switch
    {
        Root.Machine => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64),
        // Помощник с правами администратора может работать под другой учётной записью — раздел пользователя берём по его SID.
        _ when sid == null => RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64),
        _ => Registry.Users.OpenSubKey(sid!, writable: true) ?? throw new InvalidOperationException("user hive is not loaded"),
    };

    private static int? Get(Reg r, string? sid)
    {
        using var root = Open(r.Root, sid);
        using var key = root.OpenSubKey(r.Key);
        return key?.GetValue(r.Name) is int v ? v : null;
    }

    /// <summary>«raw:» и по значению на строку правила: число или «-», если значения не было.</summary>
    public static string ReadRaw(Rule rule, string? sid = null)
    {
        var parts = rule.Values.Select(v => Get(v, sid)?.ToString(CultureInfo.InvariantCulture) ?? "-").ToList();
        if (rule.Param != Spi.None) parts.Add(ReadSpi(rule.Param) ? "1" : "0");
        return "raw:" + string.Join(",", parts);
    }

    public static string LightRaw(Rule rule)
    {
        var parts = rule.Values.Select(v => v.Light.ToString(CultureInfo.InvariantCulture)).ToList();
        if (rule.Param != Spi.None) parts.Add("0");
        return "raw:" + string.Join(",", parts);
    }

    /// <summary>Разобрать «raw:…». null — строка не подходит к правилу (подправленный журнал).</summary>
    public static int?[]? ParseRaw(Rule rule, string value)
    {
        if (!value.StartsWith("raw:", StringComparison.Ordinal)) return null;
        var parts = value[4..].Split(',');
        if (parts.Length != rule.Values.Length + (rule.Param == Spi.None ? 0 : 1)) return null;
        var result = new int?[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] == "-" && i < rule.Values.Length) continue;
            if (!int.TryParse(parts[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n)) return null;
            // С правами администратора пишем только «выключено / включено», а не любое присланное число.
            if (i < rule.Values.Length && rule.Values[i].Root != Root.User && n is not (0 or 1)) return null;
            result[i] = n;
        }
        return result;
    }

    public static void Write(Rule rule, string value, string? sid = null)
    {
        var values = ParseRaw(rule, value == "on" ? LightRaw(rule) : value) ?? throw new ArgumentException("bad tweak value");
        for (int i = 0; i < rule.Values.Length; i++)
        {
            var r = rule.Values[i];
            using var root = Open(r.Root, sid);
            if (values[i] is { } v)
            {
                using var key = root.CreateSubKey(r.Key, writable: true);
                key.SetValue(r.Name, v, RegistryValueKind.DWord);
            }
            else
            {
                using var key = root.OpenSubKey(r.Key, writable: true);
                key?.DeleteValue(r.Name, throwOnMissingValue: false);
            }
        }
        if (rule.Param != Spi.None) WriteSpi(rule.Param, values[^1] == 1);
        if (rule.Values.Length > 0) SystemParams.Broadcast(rule.Id == "transparency" ? "ImmersiveColorSet" : "Policy");
    }

    private static bool ReadSpi(Spi p) => p == Spi.WindowAnimations ? SystemParams.WindowAnimations : SystemParams.ControlAnimations;

    private static void WriteSpi(Spi p, bool on)
    {
        if (p == Spi.WindowAnimations) SystemParams.WindowAnimations = on;
        else SystemParams.ControlAnimations = on;
    }
}
