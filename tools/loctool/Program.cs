// Оборачивает русские строки C# в L.T(...)/L.F(...), XAML-атрибуты — в {loc:T '...'}.
// wrapcs wrap <src>      — переписать файлы
// wrapcs keys <src> <out.json> [existing.json] — собрать ключи (значения строк) в JSON {ru: en|""}
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Encodings.Web;

static class P
{
    static readonly Regex Cyr = new("[А-Яа-яЁё]");

    record Part(bool Hole, string Text, string Align, string Fmt);
    record Lit(int Start, int End, bool Interp, bool Verb, List<Part> Parts);

    static Lit ParseString(string s, int i)
    {
        int start = i; bool interp = false, verb = false;
        while (s[i] == '$' || s[i] == '@') { if (s[i] == '$') interp = true; else verb = true; i++; }
        if (s[i] != '"') throw new Exception("bad literal at " + start + ": " + s.Substring(start, Math.Min(30, s.Length - start)));
        i++;
        var parts = new List<Part>(); var buf = new StringBuilder();
        while (true)
        {
            char c = s[i];
            if (verb && c == '"') { if (s[i + 1] == '"') { buf.Append("\"\""); i += 2; continue; } i++; break; }
            if (!verb && c == '\\') { buf.Append(s, i, 2); i += 2; continue; }
            if (!verb && c == '"') { i++; break; }
            if (interp && c == '{')
            {
                if (s[i + 1] == '{') { buf.Append("{{"); i += 2; continue; }
                parts.Add(new Part(false, buf.ToString(), null, null)); buf.Clear();
                var (j, exprEnd, align, fmt) = ParseHole(s, i + 1);
                parts.Add(new Part(true, s.Substring(i + 1, exprEnd - i - 1), align, fmt));
                i = j; continue;
            }
            if (interp && c == '}' && s[i + 1] == '}') { buf.Append("}}"); i += 2; continue; }
            buf.Append(c); i++;
        }
        parts.Add(new Part(false, buf.ToString(), null, null));
        return new Lit(start, i, interp, verb, parts);
    }

    static bool StringStart(string s, int j) =>
        s[j] == '"' || (s[j] == '$' || s[j] == '@') && (j + 1 < s.Length && (s[j + 1] == '"' || (s[j + 1] == '$' || s[j + 1] == '@') && j + 2 < s.Length && s[j + 2] == '"'))
        && !(j > 0 && (char.IsLetterOrDigit(s[j - 1]) || s[j - 1] == '_'));

    static (int, int, string, string) ParseHole(string s, int i)
    {
        int depth = 0, j = i;
        while (true)
        {
            char c = s[j];
            if (StringStart(s, j)) { j = ParseString(s, j).End; continue; }
            if (c == '\'') { j = SkipChar(s, j); continue; }
            if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']') depth--;
            else if (c == '}') { if (depth == 0) return (j + 1, j, null, null); depth--; }
            else if (c == ',' && depth == 0)
            {
                int k = j + 1; while (s[k] != ':' && s[k] != '}') k++;
                string align = s.Substring(j + 1, k - j - 1);
                if (s[k] == ':') { int e = s.IndexOf('}', k); return (e + 1, j, align, s.Substring(k + 1, e - k - 1)); }
                return (k + 1, j, align, null);
            }
            else if (c == ':' && depth == 0 && s[j + 1] != ':' && s[j - 1] != ':')
            {
                int e = s.IndexOf('}', j); return (e + 1, j, null, s.Substring(j + 1, e - j - 1));
            }
            j++;
        }
    }

    static int SkipChar(string s, int j)
    {
        j++;
        if (s[j] == '\\') { j += 2; while (s[j] != '\'') j++; return j + 1; }
        return j + 2;
    }

    static bool CyrText(Lit l) => l.Parts.Any(p => !p.Hole && Cyr.IsMatch(p.Text));

    static string HoleSuffix(Part p) => (p.Align != null ? "," + p.Align : "") + (p.Fmt != null ? ":" + p.Fmt : "");

    static string Render(Lit l)
    {
        string v = l.Verb ? "@" : "";
        var holes = l.Parts.Where(p => p.Hole).ToList();
        if (!l.Interp) return $"L.T({v}\"{l.Parts[0].Text}\")";
        if (!CyrText(l))
        {
            var sb = new StringBuilder("$" + v + "\"");
            foreach (var p in l.Parts) sb.Append(p.Hole ? "{" + Transform(p.Text) + HoleSuffix(p) + "}" : p.Text);
            return sb.Append('"').ToString();
        }
        if (holes.Count == 0) return $"L.T({v}\"{l.Parts[0].Text.Replace("{{", "{").Replace("}}", "}")}\")";
        var fmt = new StringBuilder(); var args = new List<string>(); int n = 0;
        foreach (var p in l.Parts)
        {
            if (!p.Hole) { fmt.Append(p.Text); continue; }
            fmt.Append("{" + n++ + HoleSuffix(p) + "}");
            args.Add(Transform(p.Text).Trim());
        }
        return $"L.F({v}\"{fmt}\", {string.Join(", ", args)})";
    }

    public static List<string> Keys = new();

    static string Transform(string s)
    {
        var o = new StringBuilder(); int i = 0, last = 0, n = s.Length;
        while (i < n)
        {
            char c = s[i];
            if (c == '/' && i + 1 < n && s[i + 1] == '/') { int e = s.IndexOf('\n', i); i = e < 0 ? n : e; continue; }
            if (c == '/' && i + 1 < n && s[i + 1] == '*') { i = s.IndexOf("*/", i) + 2; continue; }
            if (c == '\'') { i = SkipChar(s, i); continue; }
            if (StringStart(s, i))
            {
                var lit = ParseString(s, i);
                string raw = s.Substring(lit.Start, lit.End - lit.Start);
                if (Cyr.IsMatch(raw))
                {
                    int ls = s.LastIndexOf('\n', Math.Max(0, lit.Start - 1)) + 1;
                    string pre = s.Substring(ls, lit.Start - ls);
                    string before = s.Substring(Math.Max(0, lit.Start - 4), lit.Start - Math.Max(0, lit.Start - 4));
                    bool skip = Regex.IsMatch(pre, @"\bcase\s*$") || Regex.IsMatch(pre, @"\bconst\b") || before.EndsWith("L.T(") || before.EndsWith("L.F(")
                                || Regex.IsMatch(pre, @"^\s*\[");
                    if (!skip) { o.Append(s, last, lit.Start - last); o.Append(Render(lit)); last = lit.End; }
                }
                i = lit.End; continue;
            }
            i++;
        }
        o.Append(s, last, n - last);
        return o.ToString();
    }

    static readonly Regex XamlAttr = new("(\\b(?:Text|Content|ToolTip|Header|Title)=)\"([^\"{]*[А-Яа-яЁё][^\"]*)\"");
    const string Xmlns = "xmlns:loc=\"clr-namespace:WinStyler.Core.Localization;assembly=WinStyler.Core\"";

    static string TransformXaml(string s)
    {
        string t = XamlAttr.Replace(s, m => $"{m.Groups[1].Value}\"{{loc:T '{m.Groups[2].Value}'}}\"");
        if (t != s && !t.Contains("xmlns:loc="))
            t = new Regex("(xmlns:x=\"[^\"]+\")").Replace(t, "$1\n        " + Xmlns, 1);
        return t;
    }

    static string EnsureUsing(string s)
    {
        if (s.Contains("using WinStyler.Core.Localization;") || s.Contains("namespace WinStyler.Core.Localization")) return s;
        var ms = Regex.Matches(s, @"^using [^\n]+;\r?\n", RegexOptions.Multiline);
        int pos = ms.Count > 0 ? ms[^1].Index + ms[^1].Length : 0;
        string nl = s.Contains("\r\n") ? "\r\n" : "\n";
        return s.Insert(pos, "using WinStyler.Core.Localization;" + nl);
    }

    static IEnumerable<string> Files(string root, string ext) =>
        Directory.EnumerateFiles(root, "*" + ext, SearchOption.AllDirectories)
            .Where(f => !f.Contains("\\obj\\") && !f.Contains("\\bin\\") && !f.Contains("/obj/") && !f.Contains("/bin/"));

    // ----- Ключи: значения строк в L.T("...") / L.F("...") и {loc:T '...'} -----

    static string Unescape(string body, bool verb)
    {
        if (verb) return body.Replace("\"\"", "\"");
        var sb = new StringBuilder();
        for (int i = 0; i < body.Length; i++)
        {
            if (body[i] != '\\') { sb.Append(body[i]); continue; }
            char e = body[++i];
            switch (e)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': sb.Append('\r'); break;
                case '0': sb.Append('\0'); break;
                case 'u': sb.Append((char)Convert.ToInt32(body.Substring(i + 1, 4), 16)); i += 4; break;
                default: sb.Append(e); break;
            }
        }
        return sb.ToString();
    }

    static void CollectKeys(string s, SortedSet<string> keys)
    {
        foreach (Match m in Regex.Matches(s, @"L\.[TF]\((@?)""((?:[^""\\]|\\.|"""")*)"""))
        {
            string k = Unescape(m.Groups[2].Value, m.Groups[1].Value == "@");
            if (Cyr.IsMatch(k)) keys.Add(k);
        }
        foreach (Match m in Regex.Matches(s, @"\{loc:T '([^']*)'\}")) keys.Add(m.Groups[1].Value);
    }

    static bool HasBom(string f) { var b = File.ReadAllBytes(f); return b.Length > 2 && b[0] == 0xEF && b[1] == 0xBB; }

    static int Main(string[] a)
    {
        if (a[0] == "wrap")
        {
            int changed = 0;
            foreach (var f in Files(a[1], ".cs"))
            {
                if (Path.GetFileName(f) == "L.cs") continue;
                string s = File.ReadAllText(f);
                string t = Transform(s);
                if (t != s) { File.WriteAllText(f, EnsureUsing(t), new UTF8Encoding(HasBom(f))); changed++; }
            }
            foreach (var f in Files(a[1], ".xaml"))
            {
                string s = File.ReadAllText(f);
                string t = TransformXaml(s);
                if (t != s) { File.WriteAllText(f, t, new UTF8Encoding(HasBom(f))); changed++; }
            }
            Console.WriteLine("changed files: " + changed);
        }
        else if (a[0] == "check")
        {
            var map = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(a[1]));
            int bad = 0;
            foreach (var (k, v) in map)
            {
                string P(string x) => string.Join(",", Regex.Matches(x, @"{d+[^}]*}").Select(m => m.Value).OrderBy(z => z));
                if (P(k) != P(v)) { bad++; Console.WriteLine("MISMATCH: " + k + " => " + v); }
                try { string.Format(v, new object[10]); } catch (Exception ex) { bad++; Console.WriteLine("FORMAT: " + v + " " + ex.Message); }
            }
            Console.WriteLine($"entries: {map.Count}, problems: {bad}");
        }
        else if (a[0] == "keys")
        {
            var keys = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var f in Files(a[1], ".cs").Concat(Files(a[1], ".xaml"))) CollectKeys(File.ReadAllText(f), keys);
            var existing = a.Length > 3 && File.Exists(a[3])
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(a[3])) : new();
            var outMap = new SortedDictionary<string, string>(StringComparer.Ordinal);
            int missing = 0;
            foreach (var k in keys) { outMap[k] = existing.TryGetValue(k, out var v) ? v : ""; if (outMap[k] == "") missing++; }
            var opts = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            File.WriteAllText(a[2], JsonSerializer.Serialize(outMap, opts));
            Console.WriteLine($"keys: {keys.Count}, missing translations: {missing}");
            var unused = existing.Keys.Where(k => !keys.Contains(k)).ToList();
            if (unused.Count > 0) Console.WriteLine("unused: " + unused.Count);
        }
        return 0;
    }
}
