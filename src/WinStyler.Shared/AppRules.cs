using WinStyler.Core.Localization;

namespace WinStyler.Core.Optimizer;

/// <summary>
/// Что мы знаем о приложениях: описания, какие часто не нужны и какие удалять нельзя.
/// Сам список ничего не «обнаруживает» — установлено приложение или нет, решает сканер.
/// </summary>
public static class AppRules
{
    public sealed record Known(string Package, AppGroup Group, bool Optional, string Description, string Caution = "", string Name = "");

    private static readonly Lazy<Dictionary<string, Known>> Store = new(() => Build().ToDictionary(k => k.Package, StringComparer.OrdinalIgnoreCase));

    private static IEnumerable<Known> Build()
    {
        const AppGroup ms = AppGroup.Microsoft, games = AppGroup.Games;
        Known Opt(string id, string about, string caution = "", string name = "") => new(id, ms, true, about, caution, name);
        Known Useful(string id, string about, string caution = "") => new(id, ms, false, about, caution);

        // ----- Часто не нужны -----
        yield return Opt("Microsoft.Copilot", L.T("Помощник с искусственным интеллектом от Microsoft"));
        yield return Opt("Microsoft.Windows.Ai.Copilot.Provider", L.T("Помощник с искусственным интеллектом от Microsoft"), name: "Copilot Provider");
        yield return Opt("Microsoft.MicrosoftOfficeHub", L.T("Microsoft 365 Copilot — витрина Office и чат с ИИ. Сам Word и Excel не затрагивает"));
        yield return Opt("Microsoft.M365Companions", L.T("Маленькие окна «Люди», «Файлы» и «Календарь» для Microsoft 365"), L.T("Нужны, если вы пользуетесь ими на работе"));
        yield return Opt("Microsoft.SkypeApp", L.T("Skype. Сервис закрыт Microsoft в 2025 году"));
        yield return Opt("Microsoft.BingNews", L.T("Лента новостей Microsoft"));
        yield return Opt("Microsoft.News", L.T("Лента новостей Microsoft"));
        yield return Opt("Microsoft.BingSearch", L.T("Поиск Bing в «Пуске» Windows"), L.T("«Пуск» Windows перестанет показывать результаты из интернета"));
        yield return Opt("Microsoft.BingWeather", L.T("Погода от Microsoft"));
        yield return Opt("Microsoft.BingFinance", L.T("Курсы и новости финансов"));
        yield return Opt("Microsoft.BingSports", L.T("Новости спорта"));
        yield return Opt("Microsoft.MicrosoftSolitaireCollection", L.T("Пасьянсы с рекламой"), L.T("Прогресс без входа в учётную запись пропадёт"));
        yield return Opt("Clipchamp.Clipchamp", L.T("Видеоредактор Microsoft"), L.T("Проекты, не сохранённые в облако, могут пропасть"));
        yield return Opt("MicrosoftTeams", L.T("Teams для личного общения"));
        yield return Opt("MSTeams", L.T("Microsoft Teams — звонки и чаты"), L.T("Нужен, если вы созваниваетесь в Teams по работе или учёбе"));
        yield return Opt("Microsoft.Todos", L.T("Списки дел"), L.T("Списки остаются в учётной записи Microsoft"));
        yield return Opt("Microsoft.Office.OneNote", L.T("Заметки OneNote для Windows 10 (старая версия)"), L.T("Несинхронизированные заметки пропадут — сначала дождитесь синхронизации"));
        yield return Opt("MicrosoftCorporationII.MicrosoftFamily", L.T("Семейная безопасность — родительский контроль"), L.T("Не удаляйте, если на компьютере настроен родительский контроль"));
        yield return Opt("Microsoft.People", L.T("Контакты. На новых Windows не используется"));
        yield return Opt("Microsoft.WindowsMaps", L.T("Карты Microsoft"), L.T("Скачанные офлайн-карты удалятся"));
        yield return Opt("Microsoft.WindowsFeedbackHub", L.T("Отправка отзывов в Microsoft"), L.T("Нужен участникам программы предварительной оценки Windows"));
        yield return Opt("Microsoft.Getstarted", L.T("Советы по работе с Windows"));
        yield return Opt("Microsoft.GetHelp", L.T("Справка и поддержка Microsoft"), L.T("Часть средств устранения неполадок в «Параметрах» открывается через это приложение"));
        yield return Opt("Microsoft.MicrosoftStickyNotes", L.T("Заметки-стикеры на рабочем столе"), L.T("Заметки без входа в учётную запись удалятся вместе с приложением"));
        yield return Opt("Microsoft.MSPaint", L.T("Paint 3D. Больше не поддерживается"), name: "Paint 3D");
        yield return Opt("Microsoft.Microsoft3DViewer", L.T("Просмотр 3D-моделей"));
        yield return Opt("Microsoft.Print3D", L.T("Печать 3D-моделей"));
        yield return Opt("Microsoft.MixedReality.Portal", L.T("Портал смешанной реальности — для шлемов Windows Mixed Reality"), L.T("Нужен, только если у вас есть такой шлем"));
        yield return Opt("Microsoft.549981C3F5F10", L.T("Голосовой помощник Cortana. Закрыт Microsoft в 2023 году"), name: "Cortana");
        yield return Opt("Microsoft.PowerAutomateDesktop", L.T("Автоматизация действий на компьютере"), L.T("Созданные сценарии перестанут запускаться"));
        yield return Opt("Microsoft.Windows.DevHome", L.T("Панель для разработчиков. Больше не поддерживается"));
        yield return Opt("Microsoft.OutlookForWindows", L.T("Новый Outlook — почта и календарь"), L.T("Почта останется на сервере, но читать её здесь будет нечем, если нет другой программы"));
        yield return Opt("microsoft.windowscommunicationsapps", L.T("Старые «Почта» и «Календарь». Больше не работают"));
        yield return Opt("Microsoft.ZuneVideo", L.T("Фильмы и ТВ"), L.T("Купленные в Microsoft Store фильмы смотреть будет негде"));
        yield return Opt("Microsoft.OneConnect", L.T("Платный Wi-Fi и сотовая связь"));
        yield return Opt("Microsoft.Messaging", L.T("SMS-сообщения для телефонов на Windows"));
        yield return Opt("Microsoft.Wallet", L.T("Кошелёк Microsoft. Больше не работает"));
        yield return Opt("Microsoft.YourPhone", L.T("Связь с телефоном: уведомления, звонки, фото"), L.T("Нужна, если вы связали телефон с компьютером"));
        yield return Opt("MicrosoftWindows.CrossDevice", L.T("Служебная часть «Связи с телефоном»: телефон как камера, файлы телефона в Проводнике"), L.T("Нужна, если вы связали телефон с компьютером"));
        yield return Opt("MicrosoftCorporationII.QuickAssist", L.T("Быстрая помощь — доступ к компьютеру по коду"), L.T("Вам не смогут помочь через неё удалённо"));
        yield return Opt("MicrosoftWindows.Client.WebExperience", L.T("Виджеты Windows: погода, новости, акции"), L.T("Кнопка виджетов на панели задач Windows перестанет работать"));
        yield return Opt("Microsoft.StartExperiencesApp", L.T("Лента новостей для виджетов Windows"), L.T("Виджеты останутся без новостей"));
        yield return Opt("MicrosoftCorporationII.WindowsSubsystemForAndroid", L.T("Запуск программ Android. Microsoft прекратила поддержку в 2025 году"), L.T("Установленные программы Android удалятся вместе с данными"));

        // ----- Игры и Xbox -----
        yield return new("Microsoft.GamingApp", games, true, L.T("Приложение Xbox — магазин и библиотека Game Pass"), L.T("Игры из Game Pass без него не запускаются и не обновляются"));
        yield return new("Microsoft.XboxApp", games, true, L.T("Старое приложение Xbox (Console Companion)"));
        yield return new("Microsoft.XboxGamingOverlay", games, true, L.T("Xbox Game Bar — панель по Win+G: запись экрана, счётчик кадров"), L.T("Пропадёт запись по Win+Alt+R. Если игры начнут показывать окно «ms-gamingoverlay» — верните приложение"));
        yield return new("Microsoft.XboxGameOverlay", games, true, L.T("Часть старой игровой панели Xbox"));
        yield return new("Microsoft.XboxSpeechToTextOverlay", games, true, L.T("Субтитры к голосовому чату Xbox"), "", "Xbox Speech to Text");
        yield return new("Microsoft.Xbox.TCUI", games, false, L.T("Окна Xbox Live внутри игр: друзья, приглашения"), L.T("Игры из Microsoft Store могут не открыть список друзей"), "Xbox TCUI");
        yield return new("Microsoft.XboxIdentityProvider", games, false, L.T("Вход в учётную запись Xbox в играх"), L.T("Minecraft, Forza, Sea of Thieves и другие игры Microsoft не смогут войти в учётную запись"), "Xbox Identity Provider");

        // ----- Полезные: показываем, но не советуем удалять -----
        yield return Useful("Microsoft.WindowsCalculator", L.T("Калькулятор"));
        yield return Useful("Microsoft.WindowsNotepad", L.T("Блокнот"), L.T("Текстовые файлы будет нечем открыть, если нет другого редактора"));
        yield return Useful("Microsoft.Paint", L.T("Рисование и простая правка картинок"));
        yield return Useful("Microsoft.Windows.Photos", L.T("Просмотр фотографий"), L.T("Картинки будет нечем открыть, если нет другой программы"));
        yield return Useful("Microsoft.WindowsCamera", L.T("Камера"));
        yield return Useful("Microsoft.ScreenSketch", L.T("Ножницы — снимки экрана по Win+Shift+S"), L.T("Win+Shift+S перестанет работать"));
        yield return Useful("Microsoft.WindowsAlarms", L.T("Часы, будильник и таймер"));
        yield return Useful("Microsoft.WindowsSoundRecorder", L.T("Запись звука с микрофона"));
        yield return Useful("Microsoft.WindowsTerminal", L.T("Терминал — окно для командной строки"), L.T("Командная строка и PowerShell откроются в старом окне"));
        yield return Useful("Microsoft.ZuneMusic", L.T("Медиаплеер Windows"), L.T("Музыку и видео будет нечем открыть, если нет другого плеера"));
    }

    /// <summary>
    /// Пакеты, которые удалять нельзя: на них держатся Windows, Store, защита, кодеки, драйверы и другие программы.
    /// Сравнение по началу имени.
    /// </summary>
    private static readonly string[] ProtectedPrefixes =
    {
        "Microsoft.WindowsStore", "Microsoft.StorePurchaseApp", "Microsoft.DesktopAppInstaller", "Microsoft.Winget", "Microsoft.Services.Store",
        "Microsoft.SecHealthUI", "Microsoft.MicrosoftEdge", "Microsoft.Edge", "Microsoft.Win32WebViewHost", "Microsoft.WebView",
        "Microsoft.WindowsAppRuntime", "Microsoft.WinAppRuntime", "MicrosoftCorporationII.WinAppRuntime", "Microsoft.WinJS", "Microsoft.VCLibs", "Microsoft.NET", "Microsoft.UI.Xaml", "Microsoft.DirectX",
        "Microsoft.LanguageExperiencePack", "Microsoft.Ink.", "Microsoft.ApplicationCompatibilityEnhancements",
        "Microsoft.HEIF", "Microsoft.HEVC", "Microsoft.VP9", "Microsoft.AV1", "Microsoft.AVC", "Microsoft.Webp", "Microsoft.WebMedia", "Microsoft.RawImage", "Microsoft.MPEG2",
        "Microsoft.Office.ActionsServer", "Microsoft.OfficePushNotificationUtility", "Microsoft.WidgetsPlatformRuntime", "aimgr",
        "Microsoft.AAD.", "Microsoft.AccountsControl", "Microsoft.AsyncTextService", "Microsoft.BioEnrollment", "Microsoft.CredDialogHost", "Microsoft.ECApp", "Microsoft.LockApp", "Microsoft.XboxGameCallableUI",
        "Microsoft.Windows.ShellExperienceHost", "Microsoft.Windows.StartMenuExperienceHost", "Microsoft.Windows.CloudExperienceHost", "Microsoft.Windows.ContentDeliveryManager",
        "Microsoft.Windows.", "MicrosoftWindows.", "windows.", "NVIDIACorp.NVIDIAControlPanel", "AppUp.Intel", "RealtekSemiconductorCorp", "AdvancedMicroDevices",
    };

    public static Known? Find(string packageName) => Store.Value.GetValueOrDefault(packageName);

    /// <summary>Известное нам приложение не защищено, даже если начинается как системное (Microsoft.Windows.DevHome).</summary>
    public static bool IsProtected(string packageName) =>
        Find(packageName) == null && ProtectedPrefixes.Any(p => packageName.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>«Имя_хэш издателя»: только такие строки и принимаем за PackageFamilyName.</summary>
    public static bool IsFamilyName(string s) =>
        s.Length is > 14 and <= 255 && s[^14] == '_' && s[^13..].All(char.IsAsciiLetterOrDigit) && s[..^14].All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-');

    public static string PackageOf(string family) => family.Length > 14 ? family[..^14] : family;

    // ---------- Обычные программы ----------

    private static readonly string[] TrialAntivirus = { "McAfee", "Norton", "Avast", "AVG ", "WebAdvisor", "Avira" };
    private static readonly string[] VendorTools =
    {
        "HP ", "Lenovo", "Dell ", "SupportAssist", "Acer ", "ASUS", "MyASUS", "ROG ", "AURA ", "Armoury Crate", "MSI Center", "Dragon Center", "Samsung ", "Huawei", "Booking.com", "Amazon Alexa", "WildTangent",
    };
    private static readonly string[] Launchers =
    {
        "Epic Games Launcher", "EA app", "Ubisoft Connect", "Battle.net", "GOG GALAXY", "Riot Client", "Rockstar Games Launcher", "Roblox Player", "VK Play", "Wargaming.net Game Center", "Overwolf",
    };

    /// <summary>Без чего перестанут работать другие программы или сама Windows — такие в список не попадают.</summary>
    private static readonly string[] ProtectedPrograms =
    {
        "Microsoft Edge", "Microsoft Visual C++", "Microsoft .NET", "Microsoft Windows Desktop Runtime", "Microsoft ASP.NET", "Microsoft Update Health", "Microsoft GameInput",
        "Microsoft Windows Application Compatibility", "Microsoft XNA", "Update for Windows", "Vulkan Run Time", "OpenAL", "AMD Software", "AMD Chipset", "Intel(R) Chipset", "Realtek", "Windows PC Health", "WinStyler",
    };

    public static bool IsProtectedProgram(string name, string publisher) =>
        ProtectedPrograms.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase))
        || name.Contains("WebView2", StringComparison.OrdinalIgnoreCase)
        // Драйверы и библиотеки видеокарты; сама программа NVIDIA App — обычная, её удалить можно.
        || publisher.StartsWith("NVIDIA", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("NVIDIA App", StringComparison.OrdinalIgnoreCase);

    /// <summary>Группа и описание обычной программы по названию. Это подсказка, а не приговор: удаляет только пользователь.</summary>
    public static (AppGroup Group, bool Optional, string Description, string Caution) Classify(string name, string publisher)
    {
        bool Any(string[] list) => list.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
        if (Any(TrialAntivirus))
            return (AppGroup.Vendor, true, L.T("Часто ставится на новые компьютеры как пробная версия"), L.T("Если подписка оплачена и вы ею пользуетесь — не удаляйте. После удаления включится Защитник Windows"));
        if (name.Equals("Steam", StringComparison.OrdinalIgnoreCase) || Any(Launchers))
            return (AppGroup.Games, false, L.T("Игровой лаунчер"), L.T("Игры из него перестанут запускаться, а некоторые удалятся вместе с ним"));
        if (Any(VendorTools))
            return (AppGroup.Vendor, false, L.T("Программа производителя компьютера или комплектующих"), L.T("Через неё могут работать подсветка, вентиляторы, клавиши Fn и обновление драйверов"));
        if (name.StartsWith("Microsoft OneDrive", StringComparison.OrdinalIgnoreCase))
            return (AppGroup.Microsoft, false, L.T("Облачное хранилище Microsoft"), L.T("Файлы останутся в облаке, но «Документы» и «Рабочий стол» могут лежать в папке OneDrive — сначала проверьте"));
        return (publisher.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) ? AppGroup.Microsoft : AppGroup.Other, false, "", "");
    }

    /// <summary>Частые гости автозагрузки, которые спокойно запускаются вручную. Сравнение по имени записи или файла.</summary>
    private static readonly string[] EasyStartup =
    {
        "Steam", "Discord", "Spotify", "EpicGamesLauncher", "EADM", "EALauncher", "Ubisoft", "Battle.net", "GalaxyClient", "RiotClient", "Roblox", "Skype", "Teams", "MSTeams", "MicrosoftEdgeAutoLaunch", "GoogleChromeAutoLaunch",
        "Opera", "YandexBrowserAutoLaunch", "SunJavaUpdateSched", "jusched", "Adobe", "CCXProcess", "Autodesk", "Zoom", "Figma", "Overwolf", "uTorrent", "BitTorrent", "CCleaner", "iTunesHelper", "Microsoft.Copilot", "Microsoft.GamingApp",
    };

    public static bool IsEasyStartup(StartupItem s)
    {
        string file = System.IO.Path.GetFileNameWithoutExtension(s.FilePath);
        string key = s.Id[(s.Id.IndexOf('|') + 1)..];
        return EasyStartup.Any(p => key.StartsWith(p, StringComparison.OrdinalIgnoreCase) || file.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }
}
