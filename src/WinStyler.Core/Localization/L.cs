using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Markup;

namespace WinStyler.Core.Localization;

/// <summary>
/// Перевод интерфейса. Исходный текст пишется в коде по-русски — он же ключ.
/// Для английского берём перевод из встроенного en.json; чего нет в словаре — показываем как есть.
/// Язык: "auto" — как интерфейс Windows (русский — для русской Windows, иначе английский), "ru", "en".
/// </summary>
public static class L
{
    /// <summary>Язык интерфейса Windows, каким он был при запуске (до наших подмен культуры).</summary>
    public static readonly string SystemLanguage =
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? "ru" : "en";

    private static readonly CultureInfo SystemCulture = CultureInfo.CurrentCulture;

    private static Dictionary<string, string>? _en;

    // Словарь нужен ещё до Init: настройки по умолчанию (названия иконок Dock) создаются при чтении settings.json.
    static L() => _en = SystemLanguage == "ru" ? null : Load("en.json");

    /// <summary>Текущий язык: "ru" или "en".</summary>
    public static string Language { get; private set; } = SystemLanguage;

    public static bool IsRussian => Language == "ru";

    /// <summary>Культура для дат и чисел: системная, если язык совпадает с языком Windows.</summary>
    public static CultureInfo Culture { get; private set; } = SystemCulture;

    /// <summary>Языки на выбор: код и название на самом языке.</summary>
    public static readonly (string Code, string Name)[] Languages = { ("ru", "Русский"), ("en", "English") };

    public static string Resolve(string? setting) => setting is "ru" or "en" ? setting : SystemLanguage;

    /// <summary>Выбрать язык. Вызывается один раз при запуске, до создания окон.</summary>
    public static void Init(string? setting)
    {
        Language = Resolve(setting);
        _en = IsRussian ? null : Load("en.json");

        // Даты и числа — в культуре Windows, если язык тот же; иначе — в культуре выбранного языка.
        Culture = Language == SystemLanguage ? SystemCulture : CultureInfo.GetCultureInfo(IsRussian ? "ru-RU" : "en-US");
        CultureInfo.DefaultThreadCurrentCulture = Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
        CultureInfo.CurrentCulture = Culture;
        CultureInfo.CurrentUICulture = Culture;
    }

    /// <summary>Перевести строку.</summary>
    public static string T(string ru) => _en != null && _en.TryGetValue(ru, out var s) ? s : ru;

    /// <summary>Перевести строку с подстановками {0}, {1}…</summary>
    public static string F(string ru, params object?[] args) => string.Format(Culture, T(ru), args);

    private static Dictionary<string, string>? Load(string name)
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("WinStyler.Core.Localization." + name);
            if (stream == null) return null;
            return JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>Перевод прямо в XAML: Text="{loc:T 'Сохранить'}".</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }
    public TExtension(string text) => Text = text;

    [ConstructorArgument("text")]
    public string Text { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text);
}
