using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using WinStyler.Core.Localization;
using WinStyler.Core.Platform;
using WinStyler.Core.Settings;
using WinStyler.Modules.Finder;

namespace WinStyler.Modules.Launcher;

public enum ResultKind { Calc, App, Setting, Command, Folder, File, Web }

/// <summary>Одна строка результатов поиска.</summary>
public sealed class SearchResult
{
    public required string Title { get; init; }
    public string Subtitle { get; init; } = "";
    public ResultKind Kind { get; init; }
    public double Score { get; set; }

    /// <summary>Файл/папка/программа, у которых брать иконку (Shell).</summary>
    public string? IconPath { get; init; }

    /// <summary>Значок из шрифта Segoe Fluent Icons (если нет IconPath) и цвет плитки под ним.</summary>
    public string? Glyph { get; init; }
    public string GlyphColor { get; init; } = "#8E8E93";

    public required Action Open { get; init; }

    /// <summary>Открыть от имени администратора (Ctrl+Shift+Enter), если так можно.</summary>
    public Action? OpenAdmin { get; init; }

    /// <summary>Показать в папке (Ctrl+Enter).</summary>
    public string? RevealPath { get; init; }

    /// <summary>Что копировать по Ctrl+C.</summary>
    public string? CopyText { get; init; }

    public AppEntry? App { get; init; }
}

/// <summary>Поиск по программам, настройкам, командам, файлам (индекс Windows) и в интернете.</summary>
public static class SearchEngine
{
    private static StartSettings S => SettingsStore.Current.Start;

    public static string GroupName(ResultKind k) => k switch
    {
        ResultKind.Calc => L.T("Калькулятор"),
        ResultKind.App => L.T("Программы"),
        ResultKind.Setting => L.T("Настройки"),
        ResultKind.Command => L.T("Команды"),
        ResultKind.Folder => L.T("Папки"),
        ResultKind.File => L.T("Документы"),
        _ => L.T("Интернет"),
    };

    // ---------- Быстрые результаты (без диска) ----------

    /// <summary>Мгновенная часть: калькулятор, программы, настройки, команды, папки, интернет.</summary>
    public static List<SearchResult> Quick(string query)
    {
        var q = query.Trim();
        var list = new List<SearchResult>();
        if (q.Length == 0) return list;

        if (Calculator.TryEvaluate(q, out var value))
        {
            string text = Calculator.Format(value);
            // В буфер — без пробелов между разрядами, чтобы число можно было вставить куда угодно.
            string copy = Calculator.Plain(value);
            list.Add(new SearchResult
            {
                Title = "= " + text,
                Subtitle = L.T("Калькулятор · Enter — скопировать"),
                Kind = ResultKind.Calc,
                Glyph = "\uE8EF",
                GlyphColor = "#FF9F0A",
                Score = 1000,
                CopyText = copy,
                Open = () => Clipboard.SetText(copy),
            });
        }

        var alt = Layout.Swap(q);
        double Best(string text, IEnumerable<string>? keywords = null)
        {
            double s = Match.Score(text, q);
            if (alt != null) s = Math.Max(s, Match.Score(text, alt) * 0.9);
            if (keywords != null)
                foreach (var k in keywords)
                {
                    s = Math.Max(s, Match.Score(k, q) * 0.85);
                    if (alt != null) s = Math.Max(s, Match.Score(k, alt) * 0.8);
                }
            return s;
        }

        foreach (var app in AppCatalog.Apps)
        {
            double s = Best(app.Name, app.Alias?.Split(' '));
            // Набрали точное имя файла программы ("cmd", "regedit") — это она и есть.
            if (app.Alias != null && app.Alias.Split(' ').Any(a => a.Equals(q, StringComparison.OrdinalIgnoreCase))) s = Math.Max(s, 98);
            if (s <= 0) continue;
            S.Launches.TryGetValue(app.Id, out int n);
            list.Add(AppResult(app, s + Math.Min(20, n * 2)));
        }

        // Программы с диска, которых нет в «Пуске»: portable, игры, утилиты из System32.
        // Только уверенные совпадения (с начала слова) и ниже программ из «Пуска» — иначе System32 засыпает список.
        var targets = AppTargets();
        var appNames = AppNames();
        foreach (var exe in ExeIndex.Items)
        {
            if (targets.Contains(exe.Path) || appNames.Contains(exe.Name)) continue;
            bool exact = exe.FileName.Equals(q, StringComparison.OrdinalIgnoreCase);
            double s = Math.Max(Match.Score(exe.Name, q), Match.Score(exe.FileName, q));
            if (alt != null) s = Math.Max(s, Math.Max(Match.Score(exe.Name, alt), Match.Score(exe.FileName, alt)) * 0.9);
            if (!exact && s < 72) continue;
            S.Launches.TryGetValue(exe.Path, out int n);
            list.Add(ExeResult(exe, (exact ? 96 : s * 0.8) + Math.Min(20, n * 2)));
        }

        // Команда с параметрами, как в окне «Выполнить»: "cmd /k ipconfig", "ping ya.ru -t", "> notepad".
        if (CommandResult(q) is { } cmd) list.Add(cmd);

        foreach (var c in Catalog.Items)
        {
            double s = Best(c.Title, c.Keywords);
            if (s > 0) list.Add(c.Make(s));
        }

        foreach (var (name, path) in Folders())
        {
            double s = Best(name);
            if (s >= 50) list.Add(FolderResult(name, path, s - 5));
        }

        // Путь к папке/файлу или переменная окружения: %appdata%, C:\Windows
        string expanded = Environment.ExpandEnvironmentVariables(q);
        if ((expanded.Length >= 3 && expanded[1] == ':' && expanded[2] == '\\') || expanded.StartsWith(@"\\"))
        {
            if (Directory.Exists(expanded)) list.Add(FolderResult(expanded, expanded, 500));
            else if (File.Exists(expanded)) list.Add(FileResult(expanded, 500));
        }

        list.AddRange(Web(q));
        return list;
    }

    public static SearchResult AppResult(AppEntry app, double score = 0) => new()
    {
        Title = app.Name,
        Subtitle = L.T("Программа"),
        Kind = ResultKind.App,
        IconPath = app.ShellPath,
        Score = score,
        App = app,
        RevealPath = AppCatalog.FilePath(app),
        Open = () => Launcher.Launch(app),
        OpenAdmin = () => Launcher.Launch(app, admin: true),
    };

    public static SearchResult ExeResult(ExeEntry exe, double score = 0) => new()
    {
        Title = exe.Name,
        Subtitle = exe.Path,
        Kind = ResultKind.App,
        IconPath = exe.Path,
        Score = score,
        RevealPath = exe.Path,
        CopyText = exe.Path,
        App = new AppEntry(exe.Name, exe.Path) { Alias = exe.FileName },
        Open = () => Launcher.Launch(new AppEntry(exe.Name, exe.Path) { Alias = exe.FileName }),
        OpenAdmin = () => Launcher.Launch(new AppEntry(exe.Name, exe.Path) { Alias = exe.FileName }, admin: true),
    };

    private static IReadOnlyList<AppEntry>? _targetsOf;
    private static HashSet<string> _targets = new(StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyList<AppEntry>? _namesOf;
    private static HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> AppNames()
    {
        var apps = AppCatalog.Apps;
        if (ReferenceEquals(apps, _namesOf)) return _names;
        _names = new HashSet<string>(apps.Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
        _namesOf = apps;
        return _names;
    }

    /// <summary>Файлы программ, которые уже есть в списке «Пуска», — чтобы не показывать их дважды.</summary>
    private static HashSet<string> AppTargets()
    {
        var apps = AppCatalog.Apps;
        if (ReferenceEquals(apps, _targetsOf)) return _targets;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in apps)
            if (AppCatalog.FilePath(a) is { } f) set.Add(f);
        _targets = set;
        _targetsOf = apps;
        return set;
    }

    /// <summary>Запуск команды: первое слово — программа из PATH/реестра или путь к exe, остальное — параметры.</summary>
    private static SearchResult? CommandResult(string q)
    {
        bool forced = q.StartsWith('>');
        string text = forced ? q[1..].Trim() : q;
        if (text.Length == 0) return null;
        string file, args;
        if (text.StartsWith('"'))
        {
            int close = text.IndexOf('"', 1);
            if (close < 0) return null;
            file = text[1..close];
            args = text[(close + 1)..].Trim();
        }
        else
        {
            int space = text.IndexOf(' ');
            file = space < 0 ? text : text[..space];
            args = space < 0 ? "" : text[(space + 1)..].Trim();
        }
        string? path = ExeIndex.Resolve(Environment.ExpandEnvironmentVariables(file));
        if (path == null && !forced) return null;
        // Просто имя программы без параметров уже нашлось среди программ — не дублируем.
        if (!forced && args.Length == 0) return null;
        string run = path ?? file;
        return new SearchResult
        {
            Title = L.F("Выполнить: {0}", text),
            Subtitle = path ?? L.T("Команда"),
            Kind = ResultKind.Command,
            IconPath = path,
            Glyph = "",
            GlyphColor = "#30B0C7",
            Score = forced ? 990 : 97,
            CopyText = text,
            Open = () => RunCommand(run, args),
            OpenAdmin = () => RunCommand(run, args, admin: true),
        };
    }

    public static void RunCommand(string file, string args, bool admin = false)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        if (admin) psi.Verb = "runas";
        try { Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { /* отменили запрос администратора */ }
    }

    public static SearchResult FolderResult(string name, string path, double score = 0) => new()
    {
        Title = name,
        Subtitle = path,
        Kind = ResultKind.Folder,
        IconPath = path,
        Score = score,
        RevealPath = path,
        CopyText = path,
        Open = () => Launcher.OpenFolder(path),
    };

    public static SearchResult FileResult(string path, double score = 0) => new()
    {
        Title = Path.GetFileName(path),
        Subtitle = Path.GetDirectoryName(path) ?? "",
        Kind = ResultKind.File,
        IconPath = path,
        Score = score,
        RevealPath = path,
        CopyText = path,
        Open = () => ShellActions.Open(path),
    };

    private static IEnumerable<(string, string)> Folders()
    {
        yield return (L.T("Загрузки"), Places.Downloads);
        yield return (L.T("Документы"), Places.Documents);
        yield return (L.T("Рабочий стол"), Places.Desktop);
        yield return (L.T("Изображения"), Places.Pictures);
        yield return (L.T("Музыка"), Places.Music);
        yield return (L.T("Видео"), Places.Videos);
        yield return (L.T("Домашняя папка"), Places.Home);
        if (Places.OneDrive is { } od) yield return ("OneDrive", od);
    }

    private static IEnumerable<SearchResult> Web(string q)
    {
        if (LooksLikeUrl(q))
        {
            string url = q.Contains("://") ? q : "https://" + q;
            yield return new SearchResult
            {
                Title = q,
                Subtitle = L.T("Открыть сайт"),
                Kind = ResultKind.Web,
                Glyph = "\uE774",
                GlyphColor = "#0A84FF",
                Score = 300,
                CopyText = url,
                Open = () => ShellActions.Open(url),
            };
        }

        var (engine, template) = S.WebEngine switch
        {
            "yandex" => (L.T("Яндекс"), "https://yandex.ru/search/?text={0}"),
            "bing" => ("Bing", "https://www.bing.com/search?q={0}"),
            "duckduckgo" => ("DuckDuckGo", "https://duckduckgo.com/?q={0}"),
            _ => ("Google", "https://www.google.com/search?q={0}"),
        };
        string search = string.Format(template, Uri.EscapeDataString(q));
        yield return new SearchResult
        {
            Title = L.F("Искать «{0}» в {1}", q, engine),
            Subtitle = L.T("Интернет"),
            Kind = ResultKind.Web,
            Glyph = "\uE721",
            GlyphColor = "#0A84FF",
            Score = 1,
            CopyText = search,
            Open = () => ShellActions.Open(search),
        };
    }

    private static bool LooksLikeUrl(string q)
    {
        if (q.Contains(' ') || q.Length < 4) return false;
        if (q.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || q.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return true;
        string host = q.Split('/', '?', '#')[0];
        if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && host.Length > 6) return true;
        int dot = host.LastIndexOf('.');
        if (dot <= 0 || dot >= host.Length - 2) return false;
        // Только известные доменные зоны — иначе «отчёт.docx» превращался в сайт.
        return Tlds.Contains(host[(dot + 1)..].ToLowerInvariant());
    }

    private static readonly HashSet<string> Tlds = new()
    {
        "com", "ru", "net", "org", "io", "dev", "app", "me", "tv", "gg", "рф", "su", "ua", "by", "kz", "uz", "info", "xyz",
        "ai", "co", "uk", "de", "fr", "it", "es", "pl", "us", "eu", "edu", "gov", "online", "site", "store", "tech", "pro",
        "biz", "cc", "fm", "so", "to", "ly", "gl", "sh", "tk", "jp", "cn", "kr", "in", "br", "ca", "au", "nl", "se", "ch", "cz",
        "wiki", "games", "blog", "shop", "news", "art", "lol",
    };

    // ---------- Файлы из индекса Windows ----------

    /// <summary>Файлы и папки из индекса поиска Windows (в фоновом потоке).</summary>
    public static List<SearchResult> Files(string query, CancellationToken ct)
    {
        var list = new List<SearchResult>();
        string q = new(query.Trim().Where(c => c != '\'' && c != '"' && c != '%' && c != '[' && c != ']').ToArray());
        if (q.Length < 2 || !S.SearchFiles) return list;

        object? conn = null, rs = null;
        try
        {
            var type = Type.GetTypeFromProgID("ADODB.Connection");
            if (type == null) return list;
            dynamic c = Activator.CreateInstance(type)!;
            conn = c;
            c.Open("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
            string sql =
                "SELECT TOP 40 System.ItemUrl, System.ItemType, System.FileName FROM SystemIndex " +
                $"WHERE scope='file:' AND (System.FileName LIKE '{q}%' OR CONTAINS(System.FileName, '\"{q}*\"')) " +
                "AND System.ItemPathDisplay NOT LIKE '%\\AppData\\%' AND System.ItemPathDisplay NOT LIKE '%\\node_modules\\%' " +
                "AND System.ItemPathDisplay NOT LIKE '%\\.git\\%' " +
                "ORDER BY System.Search.Rank DESC, System.DateModified DESC";
            dynamic r = c.Execute(sql);
            rs = r;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (!r.EOF)
            {
                ct.ThrowIfCancellationRequested();
                // ItemPathDisplay — «русифицированный» путь (C:Пользователи), открыть его нельзя; берём настоящий из ItemUrl.
                string? path = UrlToPath(r.Fields.Item(0).Value as string);
                string type2 = (r.Fields.Item(1).Value as string) ?? "";
                if (path != null && seen.Add(path))
                {
                    string name = Path.GetFileName(path);
                    double s = Math.Max(Match.Score(name, q), Match.Score(Path.GetFileNameWithoutExtension(path), q));
                    if (s <= 0) s = 20;
                    bool folder = type2.Equals("Directory", StringComparison.OrdinalIgnoreCase) || Directory.Exists(path);
                    // Ярлыки и программы уже есть среди «Программ»
                    if (!folder && (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".url", StringComparison.OrdinalIgnoreCase)))
                    {
                        r.MoveNext();
                        continue;
                    }
                    list.Add(folder ? FolderResult(name, path, s - 10) : FileResult(path, s - 12));
                }
                r.MoveNext();
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* индекс выключен или запрос не понравился — просто без файлов */ }
        finally
        {
            try { ((dynamic?)rs)?.Close(); } catch { /* ignore */ }
            try { ((dynamic?)conn)?.Close(); } catch { /* ignore */ }
        }
        return list;
    }

    private static string? UrlToPath(string? url)
    {
        if (url == null || !url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return null;
        string p = url[5..].TrimStart('/').Replace('/', '\\');
        return p.Length > 1 && p[1] == ':' ? p : null;
    }

    /// <summary>Собрать финальный список: лучшее совпадение наверх, дальше — по группам.</summary>
    public static List<SearchResult> Arrange(IEnumerable<SearchResult> all, out SearchResult? top)
    {
        var list = all.OrderByDescending(r => r.Score).ToList();
        // Есть нормальные совпадения — «буквы вразброс» (слабые) только мешают.
        if (list.Any(r => r.Kind != ResultKind.Web && r.Score >= 50))
            list.RemoveAll(r => r.Kind != ResultKind.Web && r.Score < 30);
        var best = list.FirstOrDefault(r => r.Kind is not ResultKind.Web && r.Score >= 45) ?? list.FirstOrDefault(r => r.Kind == ResultKind.Calc);
        top = best;
        var result = new List<SearchResult>();
        if (best != null) result.Add(best);
        int[] limits = { 1, 8, 5, 4, 5, 8, 2 };
        foreach (ResultKind kind in Enum.GetValues<ResultKind>())
        {
            var group = list.Where(r => r.Kind == kind && r != best).Take(limits[(int)kind]);
            result.AddRange(group);
        }
        return result;
    }
}

/// <summary>Насколько строка подходит под запрос: 0 — никак, 100 — точно.</summary>
public static class Match
{
    public static double Score(string text, string query)
    {
        if (query.Length == 0 || text.Length == 0) return 0;
        var t = text.ToLower(CultureInfo.CurrentCulture);
        var q = query.ToLower(CultureInfo.CurrentCulture).Trim();
        if (t == q) return 100;
        if (t.StartsWith(q)) return 90 - Math.Min(10, (t.Length - q.Length) * 0.2);

        var words = t.Split(new[] { ' ', '-', '_', '.', '(', ')', '—', '–', ':' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Any(w => w.StartsWith(q))) return 75;

        // Заглавные буквы слов: "vsc" → Visual Studio Code, "дз" → Диспетчер задач
        if (q.Length >= 2)
        {
            var initials = new string(words.Where(w => w.Length > 0).Select(w => w[0]).ToArray());
            if (initials.StartsWith(q)) return 68;
        }

        // Несколько слов запроса — каждое в начале какого-нибудь слова
        var qWords = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (qWords.Length > 1 && qWords.All(qw => words.Any(w => w.StartsWith(qw)))) return 72;

        if (q.Length >= 2 && t.Contains(q)) return 50;

        // Буквы запроса по порядку (с пропусками): "phtsp" → Photoshop
        // Только если первая буква — начало слова и буквы идут кучно, иначе «chr» находит «Attach Digital Signatures».
        if (q.Length >= 3)
        {
            for (int start = 0; start < t.Length; start++)
            {
                if (t[start] != q[0] || (start > 0 && char.IsLetterOrDigit(t[start - 1]))) continue;
                int i = 1, pos = start + 1;
                for (; pos < t.Length && i < q.Length && pos - start < q.Length * 3; pos++)
                    if (t[pos] == q[i]) i++;
                if (i == q.Length) return 25;
            }
        }
        return 0;
    }
}

/// <summary>Набрали в другой раскладке: "ntktuhfv" → "телеграм".</summary>
public static class Layout
{
    private const string En = "`qwertyuiop[]asdfghjkl;'zxcvbnm,./";
    private const string Ru = "ёйцукенгшщзхъфывапролджэячсмитьбю.";

    public static string? Swap(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool changed = false;
        foreach (char c0 in s)
        {
            char c = char.ToLowerInvariant(c0);
            int i = En.IndexOf(c);
            int j = Ru.IndexOf(c);
            char r = c0;
            if (i >= 0 && c is not '.' and not ',') { r = Ru[i]; changed = true; }
            else if (j >= 0 && c != '.') { r = En[j]; changed = true; }
            sb.Append(r);
        }
        return changed ? sb.ToString() : null;
    }
}

/// <summary>Простой калькулятор: + − × ÷ ^ %, скобки, дробные числа с точкой или запятой.</summary>
public static class Calculator
{
    public static bool TryEvaluate(string text, out double value)
    {
        value = 0;
        string s = text.Replace(" ", "").Replace('×', '*').Replace('÷', '/').Replace('−', '-').Replace(',', '.').TrimStart('=');
        if (s.Length < 2 || !s.Any(char.IsDigit)) return false;
        if (!s.All(c => char.IsDigit(c) || "+-*/^%().".Contains(c))) return false;
        if (!s.Skip(1).Any(c => "+-*/^%".Contains(c)) && !text.TrimStart().StartsWith('=')) return false;
        // Даты и телефоны (2026-09-29, 8-800-555) — это не вычитание.
        if (!text.TrimStart().StartsWith('=') && System.Text.RegularExpressions.Regex.IsMatch(s, @"^\d+(-\d+)+$")) return false;
        try
        {
            int pos = 0;
            value = Expr(s, ref pos);
            return pos == s.Length && !double.IsNaN(value) && !double.IsInfinity(value);
        }
        catch { return false; }
    }

    public static string Format(double v) =>
        Math.Abs(v - Math.Round(v)) < 1e-10 && Math.Abs(v) < 1e15
            ? Math.Round(v).ToString("#,0", L.Culture)
            : v.ToString("#,0.##########", L.Culture);

    public static string Plain(double v) =>
        Math.Abs(v - Math.Round(v)) < 1e-10 && Math.Abs(v) < 1e15
            ? Math.Round(v).ToString("0", L.Culture)
            : v.ToString("0.##########", L.Culture);

    private static double Expr(string s, ref int p)
    {
        double v = Term(s, ref p);
        while (p < s.Length && (s[p] == '+' || s[p] == '-'))
        {
            char op = s[p++];
            double r = Term(s, ref p);
            v = op == '+' ? v + r : v - r;
        }
        return v;
    }

    private static double Term(string s, ref int p)
    {
        double v = Power(s, ref p);
        while (p < s.Length && (s[p] == '*' || s[p] == '/'))
        {
            char op = s[p++];
            double r = Power(s, ref p);
            v = op == '*' ? v * r : v / r;
        }
        return v;
    }

    private static double Power(string s, ref int p)
    {
        double v = Unary(s, ref p);
        if (p < s.Length && s[p] == '^')
        {
            p++;
            v = Math.Pow(v, Power(s, ref p));
        }
        return v;
    }

    private static double Unary(string s, ref int p)
    {
        if (p < s.Length && s[p] == '-') { p++; return -Unary(s, ref p); }
        if (p < s.Length && s[p] == '+') { p++; return Unary(s, ref p); }
        double v;
        if (p < s.Length && s[p] == '(')
        {
            p++;
            v = Expr(s, ref p);
            if (p >= s.Length || s[p] != ')') throw new FormatException();
            p++;
        }
        else
        {
            int start = p;
            while (p < s.Length && (char.IsDigit(s[p]) || s[p] == '.')) p++;
            if (start == p) throw new FormatException();
            v = double.Parse(s[start..p], CultureInfo.InvariantCulture);
        }
        while (p < s.Length && s[p] == '%') { p++; v /= 100; }
        return v;
    }
}

/// <summary>Настройки и команды, которые можно найти поиском.</summary>
public static class Catalog
{
    public sealed record Item(string Title, string[] Keywords, string Glyph, string Color, ResultKind Kind, Action Run, string? Subtitle = null)
    {
        public SearchResult Make(double score) => new()
        {
            Title = Title,
            Subtitle = Subtitle ?? SearchEngine.GroupName(Kind),
            Kind = Kind,
            Glyph = Glyph,
            GlyphColor = Color,
            Score = score,
            Open = Run,
        };
    }

    private static List<Item>? _items;
    private static string? _lang;

    public static IReadOnlyList<Item> Items
    {
        get
        {
            if (_items == null || _lang != L.Language) { _items = Build(); _lang = L.Language; }
            return _items;
        }
    }

    private static Action Ms(string uri) => () => ShellActions.Open(uri);
    private static Action Run(string exe, string? args = null) => () =>
    {
        try { Process.Start(new ProcessStartInfo(exe, args ?? "") { UseShellExecute = true }); } catch { /* ignore */ }
    };
    private static Action Ws(string page) => () => Shell.OpenSettings(page);

    private static List<Item> Build()
    {
        const ResultKind S = ResultKind.Setting, C = ResultKind.Command;
        string ws = L.T("Настройки WinStyler"), win = L.T("Параметры Windows");
        return new List<Item>
        {
            // WinStyler
            new(L.T("Оформление"), new[] { "appearance", "тема", "theme", "тёмная", "dark", "акцент" }, "\uE790", "#8E8E93", S, Ws("appearance"), ws),
            new(L.T("Стиль"), new[] { "style", "стекло", "glass" }, "\uE771", "#FF2D55", S, Ws("style"), ws),
            new("Dock", new[] { "док", "панель" }, "\uE8A9", "#0A84FF", S, Ws("dock"), ws),
            new(L.T("Строка меню"), new[] { "menu bar", "часы", "clock" }, "\uE700", "#5E5CE6", S, Ws("menubar"), ws),
            new(L.T("Панель задач"), new[] { "taskbar" }, "\uE75B", "#30B0C7", S, Ws("taskbar"), ws),
            new(L.T("Проводник"), new[] { "finder", "explorer" }, "\uE8B7", "#FF9F0A", S, Ws("explorer"), ws),
            new(L.T("Пуск и поиск"), new[] { "start", "spotlight", "search", "поиск", "пуск" }, "\uE721", "#BF5AF2", S, Ws("start"), ws),
            new(L.T("Язык"), new[] { "language", "english", "русский" }, "\uE774", "#34C759", S, Ws("language"), ws),

            // Windows
            new("Wi-Fi", new[] { "вайфай", "интернет", "сеть", "wifi", "network" }, "\uE701", "#0A84FF", S, Ms("ms-settings:network-wifi"), win),
            new("Bluetooth", new[] { "блютуз", "наушники", "headphones" }, "\uE702", "#0A84FF", S, Ms("ms-settings:bluetooth"), win),
            new(L.T("Экран"), new[] { "display", "яркость", "brightness", "разрешение", "resolution", "монитор" }, "\uE7F4", "#0A84FF", S, Ms("ms-settings:display"), win),
            new(L.T("Звук"), new[] { "sound", "громкость", "volume", "микрофон", "microphone" }, "\uE767", "#FF375F", S, Ms("ms-settings:sound"), win),
            new(L.T("Центр обновления Windows"), new[] { "update", "обновления", "updates" }, "\uE895", "#0A84FF", S, Ms("ms-settings:windowsupdate"), win),
            new(L.T("Установленные приложения"), new[] { "apps", "программы", "удалить", "uninstall" }, "\uE71D", "#8E8E93", S, Ms("ms-settings:appsfeatures"), win),
            new(L.T("Питание и батарея"), new[] { "power", "battery", "батарея", "сон", "sleep" }, "\uE83F", "#34C759", S, Ms("ms-settings:powersleep"), win),
            new(L.T("Принтеры и сканеры"), new[] { "printer", "принтер", "scanner" }, "\uE749", "#8E8E93", S, Ms("ms-settings:printers"), win),
            new(L.T("Мышь"), new[] { "mouse", "touchpad", "тачпад" }, "\uE962", "#8E8E93", S, Ms("ms-settings:mousetouchpad"), win),
            new(L.T("Язык и регион"), new[] { "region", "раскладка", "keyboard", "клавиатура" }, "\uE775", "#34C759", S, Ms("ms-settings:regionlanguage"), win),
            new(L.T("Дата и время"), new[] { "date", "time", "время", "часовой пояс" }, "\uEC92", "#FF9F0A", S, Ms("ms-settings:dateandtime"), win),
            new(L.T("Обои"), new[] { "wallpaper", "фон", "background" }, "\uE91B", "#BF5AF2", S, Ms("ms-settings:personalization-background"), win),
            new(L.T("Уведомления"), new[] { "notifications" }, "\uEA8F", "#FF3B30", S, Ms("ms-settings:notifications"), win),
            new(L.T("Память"), new[] { "storage", "диск", "место", "disk" }, "\uEDA2", "#8E8E93", S, Ms("ms-settings:storagesense"), win),
            new(L.T("Конфиденциальность"), new[] { "privacy", "камера", "camera" }, "\uE72E", "#0A84FF", S, Ms("ms-settings:privacy"), win),
            new(L.T("Учётная запись"), new[] { "account", "пароль", "password", "пользователь" }, "\uE77B", "#8E8E93", S, Ms("ms-settings:yourinfo"), win),
            new("VPN", new[] { "впн" }, "\uE705", "#0A84FF", S, Ms("ms-settings:network-vpn"), win),
            new(L.T("Параметры Windows"), new[] { "settings", "настройки", "параметры" }, "\uE713", "#8E8E93", S, Ms("ms-settings:"), win),
            new(L.T("Диспетчер задач"), new[] { "task manager", "процессы", "taskmgr" }, "\uE9D9", "#30D158", S, Run("taskmgr.exe"), win),
            new(L.T("Панель управления"), new[] { "control panel" }, "\uE713", "#0A84FF", S, Run("control.exe"), win),
            new(L.T("Диспетчер устройств"), new[] { "device manager", "драйверы", "drivers" }, "\uE772", "#8E8E93", S, Run("devmgmt.msc"), win),

            // Команды
            new(L.T("Заблокировать"), new[] { "lock", "блокировка" }, "\uE72E", "#8E8E93", C, PowerActions.Lock),
            new(L.T("Сон"), new[] { "sleep", "спать" }, "\uE708", "#5E5CE6", C, PowerActions.Sleep),
            new(L.T("Перезагрузить"), new[] { "restart", "reboot", "перезагрузка" }, "\uE777", "#FF9F0A", C,
                () => Launcher.ConfirmPower(L.T("Перезагрузить компьютер?"), PowerActions.Restart)),
            new(L.T("Выключить"), new[] { "shutdown", "shut down", "выключение" }, "\uE7E8", "#FF3B30", C,
                () => Launcher.ConfirmPower(L.T("Выключить компьютер?"), PowerActions.ShutDown)),
            new(L.T("Выйти из системы"), new[] { "sign out", "log out", "выход" }, "\uF3B1", "#8E8E93", C,
                () => Launcher.ConfirmPower(L.T("Выйти из системы?"), PowerActions.SignOut)),
            new(L.T("Корзина"), new[] { "trash", "recycle bin" }, "\uE74D", "#8E8E93", C, () => Finder.Finder.OpenTrash()),
            new(L.T("Очистить корзину"), new[] { "empty trash" }, "\uE74D", "#FF3B30", C, () => ShellActions.EmptyRecycleBin(IntPtr.Zero)),
            new(L.T("Очистка диска"), new[] { "cleanup", "clean", "мусор", "очистить диск", "место", "temp", "кэш", "cache" }, "\uE81C", "#30B0C7", C, () => Cleaner.CleanerWindow.ShowSingle()),
            new(L.T("Новое окно Проводника"), new[] { "finder", "explorer", "new window" }, "\uE8B7", "#FF9F0A", C, () => Finder.Finder.Open()),
            new(L.T("Снимок экрана"), new[] { "screenshot", "скриншот", "ножницы", "snip" }, "\uE722", "#30B0C7", C, Ms("ms-screenclip:")),
            new(L.T("Эмодзи"), new[] { "emoji", "смайлики" }, "\uE76E", "#FFD60A", C, () => Actions.ActionRunner.Run(new CustomAction { Target = "winstyler:emoji" })),
            new(L.T("История буфера обмена"), new[] { "clipboard", "буфер", "вставить" }, "\uE77F", "#8E8E93", C, () => Actions.ActionRunner.Run(new CustomAction { Target = "winstyler:clipboard" })),
        };
    }
}
