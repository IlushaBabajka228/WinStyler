using WinStyler.Core.Localization;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;

namespace WinStyler.Modules.Launcher;

/// <summary>Группа, готовая к показу: программы уже найдены в списке.</summary>
public sealed record GroupView(StartGroup Group, List<AppEntry> Apps);

/// <summary>
/// Группы программ в «Пуске». Пока пользователь ничего не менял — раскладываем сами по типу:
/// игры, браузеры, общение, офис, творчество, разработка, система. Первое же изменение
/// (переименовать, добавить, убрать) сохраняет группы, и дальше они только ручные.
/// </summary>
public static class StartGroups
{
    private static StartSettings S => SettingsStore.Current.Start;

    public static readonly string[] Colors =
    {
        "#FF375F", "#FF9F0A", "#FFD60A", "#30D158", "#64D2FF", "#0A84FF", "#5E5CE6", "#BF5AF2", "#8E8E93",
    };

    private sealed record Rule(string Key, string Name, string Color, string[] Words, string[] Ids);

    private static Rule[] Rules => new Rule[]
    {
        new("games", L.T("Игры"), "#FF375F",
            new[] { "steam", "epic games", "battle.net", "riot", "valorant", "league of legends", "minecraft", "roblox", "gog galaxy", "ea app",
                    "ubisoft", "uplay", "rockstar", "xbox", "playnite", "genshin", "dota", "counter-strike", "fortnite", "overwatch", "osu!",
                    "terraria", "beamng", "lesta", "wargaming", "world of tanks", "faceit", "heroic", "itch", "game", "игр" },
            new[] { "steam://", "com.epicgames.launcher://", "uplay://", "origin2://", "com.roblox", "microsoft.gaming", "microsoft.xbox" }),
        new("web", L.T("Интернет"), "#0A84FF",
            new[] { "chrome", "edge", "firefox", "yandex", "яндекс браузер", "opera", "brave", "vivaldi", "tor browser", "qbittorrent", "utorrent", "torrent" },
            Array.Empty<string>()),
        new("chat", L.T("Общение"), "#30D158",
            new[] { "telegram", "ayugram", "discord", "whatsapp", "viber", "zoom", "teams", "skype", "slack", "vk messenger", "element", "signal" },
            Array.Empty<string>()),
        new("office", L.T("Офис и учёба"), "#FF9F0A",
            new[] { "word", "excel", "powerpoint", "outlook", "onenote", "access", "publisher", "acrobat", "pdf", "libreoffice", "notion", "obsidian",
                    "evernote", "блокнот", "notepad", "wps", "календарь", "calendar", "почта", "mail", "todo", "to do" },
            Array.Empty<string>()),
        new("media", L.T("Музыка и видео"), "#BF5AF2",
            new[] { "spotify", "яндекс музыка", "vlc", "media player", "проигрыватель", "кино", "movies", "obs", "capcut", "premiere", "davinci",
                    "after effects", "audacity", "fl studio", "ableton", "itunes", "aimp", "foobar", "potplayer", "kmplayer", "shotcut", "vegas", "handbrake" },
            Array.Empty<string>()),
        new("art", L.T("Графика"), "#FFD60A",
            new[] { "photoshop", "illustrator", "figma", "paint", "gimp", "krita", "blender", "lightroom", "inkscape", "affinity", "фотографии", "photos",
                    "clip studio", "aseprite", "canva", "snipping", "ножницы", "camera", "камера" },
            Array.Empty<string>()),
        new("dev", L.T("Разработка"), "#64D2FF",
            new[] { "visual studio", "code", "rider", "intellij", "pycharm", "phpstorm", "webstorm", "clion", "goland", "android studio", "git",
                    "terminal", "терминал", "powershell", "командная строка", "command prompt", "python", "node", "docker", "postman", "unity", "unreal",
                    "sublime", "notepad++", "github", "wsl", "ubuntu", "dbeaver" },
            Array.Empty<string>()),
        new("system", L.T("Система"), "#8E8E93",
            new[] { "параметры", "settings", "панель управления", "control panel", "диспетчер", "manager", "редактор реестра", "registry", "калькулятор",
                    "calculator", "проводник", "explorer", "store", "магазин", "монитор ресурсов", "resource monitor", "очистка", "cleanup", "defrag",
                    "дефрагмент", "службы", "services", "просмотр событий", "event viewer", "сведения о системе", "system information", "winstyler" },
            Array.Empty<string>()),
    };

    /// <summary>Группы для показа (пустые автогруппы не показываем).</summary>
    public static List<GroupView> Current()
    {
        var apps = AppCatalog.Apps;
        if (S.Groups != null)
        {
            return S.Groups.Select(g => new GroupView(g, g.Apps.Select(AppCatalog.Resolve).Where(a => a != null).Select(a => a!).ToList())).ToList();
        }
        return Auto(apps).Where(g => g.Apps.Count > 0).ToList();
    }

    private static List<GroupView> Auto(IReadOnlyList<AppEntry> apps)
    {
        var rules = Rules;
        var result = rules.Select(r => new GroupView(new StartGroup { Id = "auto:" + r.Key, Name = r.Name, Color = r.Color }, new List<AppEntry>())).ToList();
        foreach (var app in apps)
        {
            string name = app.Name.ToLowerInvariant();
            string id = app.Id.ToLowerInvariant();
            for (int i = 0; i < rules.Length; i++)
            {
                var r = rules[i];
                bool hit = r.Ids.Any(id.StartsWith) || r.Words.Any(w => Word(name, w))
                           || (r.Key == "games" && (id.Contains("steamapps") || id.Contains(@"\games\") || id.Contains(@"\игры\")));
                if (!hit) continue;
                result[i].Apps.Add(app);
                result[i].Group.Apps.Add(app.Id);
                break;
            }
        }
        return result;
    }

    /// <summary>Слово целиком или начало слова: "code" находит «Visual Studio Code», но не «Unicode».</summary>
    private static bool Word(string text, string word)
    {
        int i = text.IndexOf(word, StringComparison.Ordinal);
        while (i >= 0)
        {
            if (i == 0 || !char.IsLetterOrDigit(text[i - 1])) return true;
            i = text.IndexOf(word, i + 1, StringComparison.Ordinal);
        }
        return false;
    }

    /// <summary>Перед первым изменением автогруппы становятся обычными (сохраняются в настройки).</summary>
    private static List<StartGroup> Editable()
    {
        if (S.Groups == null)
        {
            S.Groups = Auto(AppCatalog.Apps).Where(g => g.Apps.Count > 0).Select(g => new StartGroup
            {
                Name = g.Group.Name, Color = g.Group.Color, Apps = g.Group.Apps.ToList(),
            }).ToList();
        }
        return S.Groups;
    }

    /// <summary>Найти группу по id (у автогрупп id меняется после сохранения — ищем по имени).</summary>
    private static StartGroup? Resolve(StartGroup g)
    {
        var list = Editable();
        return list.FirstOrDefault(x => x.Id == g.Id) ?? list.FirstOrDefault(x => x.Name == g.Name);
    }

    private static void Save()
    {
        SettingsStore.SaveSoon();
    }

    public static StartGroup Create(string name, AppEntry? first = null)
    {
        var list = Editable();
        // Цвет — первый, которого ещё нет у других групп.
        string color = Colors.FirstOrDefault(c => !list.Any(x => x.Color.Equals(c, StringComparison.OrdinalIgnoreCase))) ?? Colors[list.Count % Colors.Length];
        var g = new StartGroup { Name = name, Color = color };
        if (first != null) g.Apps.Add(first.Id);
        list.Add(g);
        Save();
        return g;
    }

    public static void Add(StartGroup group, AppEntry app)
    {
        if (Resolve(group) is not { } g) return;
        if (!g.Apps.Contains(app.Id, StringComparer.OrdinalIgnoreCase)) g.Apps.Add(app.Id);
        Save();
    }

    public static void Remove(StartGroup group, AppEntry app)
    {
        if (Resolve(group) is not { } g) return;
        g.Apps.RemoveAll(i => i.Equals(app.Id, StringComparison.OrdinalIgnoreCase));
        Save();
    }

    public static void Rename(StartGroup group, string name)
    {
        if (Resolve(group) is not { } g) return;
        g.Name = name;
        Save();
    }

    public static void SetColor(StartGroup group, string color)
    {
        if (Resolve(group) is not { } g) return;
        g.Color = color;
        Save();
    }

    public static void Delete(StartGroup group)
    {
        var list = Editable();
        if (Resolve(group) is { } g) list.Remove(g);
        Save();
    }

    public static void Move(StartGroup group, int index)
    {
        var list = Editable();
        if (Resolve(group) is not { } g) return;
        list.Remove(g);
        list.Insert(Math.Clamp(index, 0, list.Count), g);
        Save();
    }

    /// <summary>Вернуть автоматическую раскладку.</summary>
    public static void Reset()
    {
        S.Groups = null;
        Save();
    }

    /// <summary>Найти свежую версию группы (после того как автогруппы сохранились).</summary>
    public static StartGroup? Find(string id, string name)
    {
        if (S.Groups == null) return Current().FirstOrDefault(v => v.Group.Id == id)?.Group;
        return S.Groups.FirstOrDefault(g => g.Id == id) ?? S.Groups.FirstOrDefault(g => g.Name == name);
    }
}
