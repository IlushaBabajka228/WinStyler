using System.Windows.Markup;

namespace WinStyler.Core.Localization;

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
